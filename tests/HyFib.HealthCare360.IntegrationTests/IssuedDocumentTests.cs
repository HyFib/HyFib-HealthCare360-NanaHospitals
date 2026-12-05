using System.Net;
using System.Text.RegularExpressions;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Features.Charges;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Documents;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The issued-document register (SRS TPL-03, TPL-04): staff print a bill with the template they choose; a finalized bill's
/// first print is its original, entered in the register with its template version and SHA-256; every later print keeps to
/// that version, whatever the template became since, and says on every page that it is a reprint, with its number and
/// time; and two first prints at the same moment leave exactly one original. These tests print only bills of patients
/// they register, and take out of use the template they add.
/// </summary>
public sealed partial class IssuedDocumentTests(HospitalServer server)
{
    private const string Templates = "/api/v1/admin/document-templates";
    private const string Bills = "/api/v1/billing/bills";

    [Fact]
    public async Task A_bill_prints_with_the_template_chosen_and_every_reprint_with_the_template_of_its_original()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        var tag = Guid.NewGuid().ToString("N")[..8];
        var variant = await admin.PostAsync<DocumentTemplateDetail>($"{Templates}/{PrintTemplateCatalog.OpBill}/variants", new CreateDocumentTemplateRequest(
            "Counter " + tag, ForThisFacility: true, PrintTemplate.Default with { FooterText = $"Counter copy {tag} v1" }));
        try
        {
            // A draft prints as an estimate: with the template chosen, and as no copy of a tax invoice.
            var draft = await DraftBillAsync(billing);
            var estimate = await HtmlAsync(billing, $"{Bills}/{draft.Id}/document?template={variant.Variant.Id}");
            estimate.ShouldContain($"Counter copy {tag} v1");
            estimate.ShouldNotContain("ORIGINAL", Case.Sensitive);
            (await HtmlAsync(billing, $"{Bills}/{draft.Id}/document")).ShouldNotContain($"Counter copy {tag}", Case.Sensitive, "not chosen, not printed");
            await RefusedAsync(billing, $"{Bills}/{draft.Id}/document?template={Guid.NewGuid()}", HttpStatusCode.NotFound);
            var labReports = (await billing.GetAsync<DocumentTemplateChoices>($"/api/v1/print/templates/{PrintTemplateCatalog.LabReport}")).Variants[0];
            await RefusedAsync(billing, $"{Bills}/{draft.Id}/document?template={labReports.Id}", HttpStatusCode.UnprocessableEntity);
            await RefusedAsync(billing, $"{Bills}/{draft.Id}/document?copy=transporter", HttpStatusCode.UnprocessableEntity);

            var bill = await billing.PostAsync<BillDetail>($"{Bills}/{draft.Id}/finalize", new FinalizeBillRequest(draft.Version));
            var original = await HtmlAsync(billing, $"{Bills}/{bill.Id}/document?template={variant.Variant.Id}");
            original.ShouldContain("ORIGINAL FOR RECIPIENT", Case.Sensitive, "rule 48: the first print of a tax invoice is the recipient's original");
            original.ShouldContain($"Counter copy {tag} v1");
            original.ShouldNotContain("REPRINT", Case.Sensitive);

            // The template changes after the original was printed: the reprint keeps to the version the original had.
            await admin.PutAsync<DocumentTemplateDetail>($"{Templates}/variants/{variant.Variant.Id}", new SaveDocumentTemplateRequest(
                null, PrintTemplate.Default with { FooterText = $"Counter copy {tag} v2" }, "Second version", variant.Variant.Version));
            var reprint = await HtmlAsync(billing, $"{Bills}/{bill.Id}/document");
            reprint.ShouldContain($"Counter copy {tag} v1");
            reprint.ShouldNotContain($"Counter copy {tag} v2", Case.Sensitive);
            reprint.ShouldContain("DUPLICATE FOR RECIPIENT", Case.Sensitive);
            reprint.ShouldContain("REPRINT 1 of a document first issued on", Case.Sensitive);
            reprint.ShouldContain("class=\"tpl-watermark\"", Case.Sensitive, "marked across every page");
            reprint.ShouldNotContain("ORIGINAL", Case.Sensitive, "a reprint never says it is the original");

            // A template chosen for a reprint is not used; every copy says what it is for, under the reprint word.
            var both = await HtmlAsync(billing, $"{Bills}/{bill.Id}/document?template={Guid.NewGuid()}&copy=all");
            both.ShouldContain($"Counter copy {tag} v1");
            both.ShouldContain("DUPLICATE FOR RECIPIENT", Case.Sensitive);
            both.ShouldContain("DUPLICATE FOR SUPPLIER", Case.Sensitive);
            both.ShouldContain("REPRINT 2 of", Case.Sensitive);

            using (var request = new HttpRequestMessage(HttpMethod.Get, $"{Bills}/{bill.Id}/pdf"))
            {
                request.Headers.Add(TestPdfRenderer.Header, TestPdfRenderer.Made);
                using var pdf = await billing.Http.SendAsync(request, TestContext.Current.CancellationToken);
                pdf.StatusCode.ShouldBe(HttpStatusCode.OK);
                var page = TestPdfRenderer.PageOf(await pdf.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
                page.ShouldContain("REPRINT 3 of", Case.Sensitive, "a download is a print too");
                page.ShouldContain($"Counter copy {tag} v1");
            }

            await using var scope = server.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var issued = await db.Set<IssuedDocument>().AsNoTracking().SingleAsync(d => d.RecordId == bill.Id, TestContext.Current.CancellationToken);
            issued.DocumentType.ShouldBe(PrintTemplateCatalog.OpBill);
            issued.DocumentNumber.ShouldBe(bill.BillNumber);
            issued.TemplateVersionId.ShouldBe(variant.Versions.Single().Id, "the version the original printed with");
            issued.ContentSha256.ShouldMatch("^[0-9a-f]{64}$");
            issued.FirstIssuedBy.ShouldNotBeNull();
            issued.ReprintCount.ShouldBe(3, "two prints and a PDF after the original");
            issued.LastReprintedAt.ShouldNotBeNull();
            (await db.Set<AuditEvent>().AsNoTracking().CountAsync(a => a.Action == DocumentPrinter.IssuedAction && a.EntityId == $"{PrintTemplateCatalog.OpBill}:{bill.Id}",
                TestContext.Current.CancellationToken)).ShouldBe(1);
            (await db.Set<AuditEvent>().AsNoTracking().CountAsync(a => a.Action == DocumentPrinter.ReprintedAction && a.EntityId == issued.Id.ToString(),
                TestContext.Current.CancellationToken)).ShouldBe(3, "each reprint is audited");

            // The database keeps the original as it was issued.
            await Should.ThrowAsync<Exception>(() => db.Database.ExecuteSqlAsync(
                $"UPDATE platform.issued_documents SET content_sha256 = repeat('0', 64) WHERE id = {issued.Id}", TestContext.Current.CancellationToken));
            await Should.ThrowAsync<Exception>(() => db.Database.ExecuteSqlAsync(
                $"DELETE FROM platform.issued_documents WHERE id = {issued.Id}", TestContext.Current.CancellationToken));
        }
        finally
        {
            var now = await admin.GetAsync<DocumentTemplateDetail>($"{Templates}/variants/{variant.Variant.Id}");
            await admin.PostAsync<DocumentTemplateDetail>($"{Templates}/variants/{variant.Variant.Id}/deactivate", new ChangeDocumentTemplateRequest(now.Variant.Version));
        }
    }

    [Fact]
    public async Task Two_first_prints_at_the_same_moment_leave_exactly_one_original()
    {
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        var draft = await DraftBillAsync(billing);
        var bill = await billing.PostAsync<BillDetail>($"{Bills}/{draft.Id}/finalize", new FinalizeBillRequest(draft.Version));

        const int prints = 8;
        var printed = await Task.WhenAll(Enumerable.Range(0, prints).Select(_ => HtmlAsync(billing, $"{Bills}/{bill.Id}/document")));

        printed.Count(html => html.Contains("ORIGINAL FOR RECIPIENT", StringComparison.Ordinal)).ShouldBe(1);
        var reprints = printed.Where(html => !html.Contains("ORIGINAL", StringComparison.Ordinal)).ToList();
        reprints.Count.ShouldBe(prints - 1);
        reprints.ShouldAllBe(html => html.Contains("DUPLICATE FOR RECIPIENT"));
        reprints.Select(html => int.Parse(ReprintNumber().Match(html).Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture))
            .Order().ShouldBe(Enumerable.Range(1, prints - 1), "each reprint is counted once");

        await using var scope = server.Services.CreateAsyncScope();
        var issued = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<IssuedDocument>().AsNoTracking()
            .SingleAsync(d => d.RecordId == bill.Id, TestContext.Current.CancellationToken);
        issued.ReprintCount.ShouldBe(prints - 1);
    }

    private static async Task<string> HtmlAsync(ApiClient client, string path) => (await client.GetAsync<PrintableDocumentDto>(path)).Html;

    private static async Task RefusedAsync(ApiClient client, string path, HttpStatusCode status)
    {
        using var response = await client.SendRawAsync(HttpMethod.Get, path);
        response.StatusCode.ShouldBe(status, path);
    }

    /// <summary>A new patient's draft OP bill for a registration fee.</summary>
    private async Task<BillDetail> DraftBillAsync(ApiClient billing)
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var surname = "Issued" + new string(Enumerable.Range(0, 8).Select(_ => (char)('a' + Random.Shared.Next(26))).ToArray());
        var registered = await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: "Mr.", FirstName: TestPatients.FirstName("Ravi"), MiddleName: null, LastName: surname, Gender: Gender.Male,
            DateOfBirth: new DateOnly(1980, 1, 1).AddDays(Random.Shared.Next(365 * 20)), AgeYears: null, AgeMonths: null,
            Phone: "7" + string.Concat(Enumerable.Range(0, 9).Select(_ => Random.Shared.Next(10))), AlternatePhone: null, Email: null, Address: null,
            BloodGroup: null, MaritalStatus: null, GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null, Category: null,
            AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null, ConfirmedNotDuplicate: false));
        var service = (await billing.GetAsync<List<ServiceItemDto>>("/api/v1/masters/lookups/services?search=REG-NEW")).Single(s => s.Code == "REG-NEW");
        await billing.PostAsync<ChargeDto>("/api/v1/billing/charges", new PostChargeRequest(registered.Id, null, null, service.Id, 1m, null, null, null, null, null));
        return await billing.PostAsync<BillDetail>(Bills, new CreateBillRequest(null, registered.Id, null));
    }

    [GeneratedRegex(@"REPRINT (\d+) of a document", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ReprintNumber();
}
