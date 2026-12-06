using System.Net;
using System.Text.Json.Nodes;
using HyFib.HealthCare360.Platform.Documents;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Document templates (SRS TPL-01, TPL-02, TPL-04, TPL-07, TPL-08): an administrator keeps named variants of how each type
/// of document prints, each save a version kept with who saved it and when; one variant of a type is the default where it
/// applies; a variant is taken out of use, never deleted; and every member of staff is told which variants and copies they
/// may print with. The server is shared by the whole run, so these tests add variants under names of their own, and take
/// out of use any default they make, so every document prints afterwards as it did before.
/// </summary>
public sealed class DocumentTemplateTests(HospitalServer server)
{
    private const string Base = "/api/v1/admin/document-templates";

    [Fact]
    public async Task Only_administrators_keep_document_templates_and_every_member_of_staff_sees_what_they_may_print_with()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var standard = (await admin.GetAsync<DocumentTemplateCatalogDto>(Base)).Types.Single(t => t.Key == PrintTemplateCatalog.Bill)
            .Variants.First(v => v.IsDefault && v.IsActive && !v.ForThisFacility);

        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        foreach (var (method, path, body) in new (HttpMethod, string, object?)[]
        {
            (HttpMethod.Get, Base, null),
            (HttpMethod.Get, $"{Base}/variants/{standard.Id}", null),
            (HttpMethod.Post, $"{Base}/{PrintTemplateCatalog.OpBill}/variants", new CreateDocumentTemplateRequest("Counter", ForThisFacility: false, PrintTemplate.Default)),
            (HttpMethod.Put, $"{Base}/variants/{standard.Id}", new SaveDocumentTemplateRequest(null, PrintTemplate.Default with { ShowLogo = false }, null, standard.Version)),
            (HttpMethod.Post, $"{Base}/variants/{standard.Id}/deactivate", new ChangeDocumentTemplateRequest(standard.Version)),
            (HttpMethod.Post, $"{Base}/preview", new PreviewDocumentTemplateRequest(PrintTemplateCatalog.OpBill, PrintTemplate.Default)),
        })
        {
            using var refused = await billing.SendRawAsync(method, path, body);
            refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden, $"{method} {path}");
        }

        var choices = await billing.GetAsync<DocumentTemplateChoices>($"/api/v1/print/templates/{PrintTemplateCatalog.OpBill}");
        choices.Registered.ShouldBeTrue("a bill is a financial document: its first print is the original");
        choices.Variants.ShouldNotBeEmpty();
        choices.Variants[0].IsDefault.ShouldBeTrue("the default is offered first");
        choices.Variants.ShouldAllBe(v => v.DocumentType == PrintTemplateCatalog.OpBill || v.DocumentType == PrintTemplateCatalog.Bill);
        choices.Copies.Select(c => c.Label).ShouldBe(["ORIGINAL FOR RECIPIENT", "DUPLICATE FOR SUPPLIER"], "rule 48 of the CGST Rules names them");
        (await billing.GetAsync<DocumentTemplateChoices>($"/api/v1/print/templates/{PrintTemplateCatalog.LabReport}")).Registered.ShouldBeFalse();
        using (var unknown = await billing.SendRawAsync(HttpMethod.Get, "/api/v1/print/templates/letters"))
        {
            unknown.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }

        // The staff app prints receipts and pharmacy invoices itself, with their own types' templates.
        var letterhead = await billing.GetAsync<PrintLetterheadDto>("/api/v1/print/letterhead");
        letterhead.Types.ShouldNotBeNull().Keys.ShouldBe(
            PrintTemplateCatalog.Types.Where(t => t.PrintedByStaffApp).Select(t => t.Key), ignoreOrder: true);

        // A template is no longer kept as a setting, where a change would leave no version behind.
        using var setting = await admin.SendRawAsync(HttpMethod.Put, $"/api/v1/admin/settings/{PrintTemplateCatalog.SettingKey(PrintTemplateCatalog.Bill)}",
            new SaveSettingRequest(JsonNode.Parse("""{"letterhead":"Preprinted","topSpaceMm":40}"""), null, false, null));
        setting.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await setting.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldContain("Print templates");
    }

    [Fact]
    public async Task Each_save_of_a_template_is_a_version_kept_with_who_saved_it_and_a_template_outside_the_rules_is_refused()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var catalogue = await admin.GetAsync<DocumentTemplateCatalogDto>(Base);
        catalogue.Types.Select(t => t.Key).ShouldBe(PrintTemplateCatalog.Everything.Select(d => d.Key));
        catalogue.Types.Where(t => t.Kind is null).ShouldAllBe(
            t => t.Variants.Any(v => v.Name == "Standard" && v.IsDefault && v.IsActive && !v.ForThisFacility),
            "every kind starts with the template it printed with before templates had versions");
        var opBills = catalogue.Types.Single(t => t.Key == PrintTemplateCatalog.OpBill);
        opBills.Kind.ShouldBe(PrintTemplateCatalog.Bill);
        opBills.PrintsWith.ShouldNotBeNull().DocumentType.ShouldBe(PrintTemplateCatalog.Bill, "a type with no template of its own prints with its kind's");
        opBills.Sections.Where(s => s.Statutory).Select(s => s.Key).ShouldBe(
            [PrintTemplateCatalog.SectionTaxIds, PrintTemplateCatalog.SectionRecipient, PrintTemplateCatalog.SectionHsnSac, PrintTemplateCatalog.SectionTaxBreakup,
             PrintTemplateCatalog.SectionDeviceDetails]);

        // A tax invoice's GST breakup cannot be left out, nor can a template carry what is not plain text or a margin past its limit.
        await RefusedAsync(admin, PrintTemplateCatalog.OpBill, PrintTemplate.Default with { HiddenSections = [PrintTemplateCatalog.SectionTaxBreakup] }, "hiddenSections");
        await RefusedAsync(admin, PrintTemplateCatalog.Prescription, PrintTemplate.Default with { HiddenSections = [PrintTemplateCatalog.SectionScheduleWarnings] }, "hiddenSections");
        await RefusedAsync(admin, PrintTemplateCatalog.OpBill, PrintTemplate.Default with { HeaderLines = ["One", "Two\u0007"] }, "headerLines");
        await RefusedAsync(admin, PrintTemplateCatalog.OpBill, PrintTemplate.Default with { MarginTopMm = 60 }, "marginTopMm");
        await RefusedAsync(admin, PrintTemplateCatalog.OpBill, PrintTemplate.Default with { Copies = 3 }, "copies");
        await RefusedAsync(admin, PrintTemplateCatalog.OpBill, PrintTemplate.Default with { ReprintWatermark = "Original copy" }, "reprintWatermark");
        await RefusedAsync(admin, PrintTemplateCatalog.PharmacyInvoice, PrintTemplate.Default with { CopyLabels = ["Customer copy"] }, "copyLabels");

        var name = "OPD counter " + Guid.NewGuid().ToString("N")[..8];
        var first = PrintTemplate.Default with
        {
            HeaderLines = ["24-hour emergency: 020 2345 6789"],
            FooterText = "Regd. office: 12 MG Road, Pune",
            HiddenSections = [PrintTemplateCatalog.SectionAmountInWords],
            Signatories = [new TemplateSignatory("Authorised signatory")],
        };
        var created = await admin.PostAsync<DocumentTemplateDetail>($"{Base}/{PrintTemplateCatalog.OpBill}/variants",
            new CreateDocumentTemplateRequest("  " + name + " ", ForThisFacility: true, first, Note: "For the OPD counter"));
        created.Variant.Name.ShouldBe(name, "kept trimmed");
        created.Variant.ForThisFacility.ShouldBeTrue();
        created.Variant.IsDefault.ShouldBeFalse("staff choose it until it is made the default");
        created.Variant.CurrentVersion.ShouldBe(1);
        created.Template.ShouldBe(first);
        created.Versions.ShouldHaveSingleItem().CreatedBy.ShouldNotBeNullOrEmpty();
        created.Versions[0].Note.ShouldBe("For the OPD counter");

        using (var taken = await admin.SendRawAsync(HttpMethod.Post, $"{Base}/{PrintTemplateCatalog.OpBill}/variants",
                   new CreateDocumentTemplateRequest(name, ForThisFacility: true, PrintTemplate.Default)))
        {
            taken.StatusCode.ShouldBe(HttpStatusCode.Conflict, "two templates of a type here never share a name");
        }

        var second = first with { ClosingNote = "Subject to Pune jurisdiction.", BaseFontSizePt = 11 };
        var saved = await admin.PutAsync<DocumentTemplateDetail>($"{Base}/variants/{created.Variant.Id}",
            new SaveDocumentTemplateRequest(null, second, "Added the jurisdiction line", created.Variant.Version));
        saved.Variant.CurrentVersion.ShouldBe(2);
        saved.Template.ShouldBe(second);
        saved.Versions.Select(v => v.Number).ShouldBe([2, 1], "newest first, and the first one stays");
        saved.Versions[0].Note.ShouldBe("Added the jurisdiction line");

        using (var stale = await admin.SendRawAsync(HttpMethod.Put, $"{Base}/variants/{created.Variant.Id}",
                   new SaveDocumentTemplateRequest(null, PrintTemplate.Default, null, created.Variant.Version)))
        {
            stale.StatusCode.ShouldBe(HttpStatusCode.Conflict, "a save over a newer version is refused (REL-04)");
        }

        (await admin.GetAsync<DocumentTemplateVersionDetail>($"{Base}/variants/{created.Variant.Id}/versions/1")).Template.ShouldBe(first,
            "a saved version never changes");
        (await admin.GetAsync<DocumentTemplateDetail>($"{Base}/variants/{created.Variant.Id}")).Template.ShouldBe(second);

        // Staff may choose it for OP bills at this facility, after the default.
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        var choices = await billing.GetAsync<DocumentTemplateChoices>($"/api/v1/print/templates/{PrintTemplateCatalog.OpBill}");
        choices.Variants.ShouldContain(v => v.Id == created.Variant.Id && !v.IsDefault && v.ForThisFacility);
        (await billing.GetAsync<DocumentTemplateChoices>($"/api/v1/print/templates/{PrintTemplateCatalog.IpBill}")).Variants
            .ShouldNotContain(v => v.Id == created.Variant.Id, "an OP bill template is not an IP bill's");

        // Taken out of use, it is no longer offered; its versions stay.
        var deactivated = await admin.PostAsync<DocumentTemplateDetail>($"{Base}/variants/{created.Variant.Id}/deactivate", new ChangeDocumentTemplateRequest(saved.Variant.Version));
        deactivated.Variant.IsActive.ShouldBeFalse();
        deactivated.Versions.Count.ShouldBe(2);
        (await billing.GetAsync<DocumentTemplateChoices>($"/api/v1/print/templates/{PrintTemplateCatalog.OpBill}")).Variants
            .ShouldNotContain(v => v.Id == created.Variant.Id);
        (await admin.GetAsync<DocumentTemplateCatalogDto>(Base)).Types.Single(t => t.Key == PrintTemplateCatalog.OpBill).Variants
            .ShouldContain(v => v.Id == created.Variant.Id && !v.IsActive, "never deleted");
    }

    [Fact]
    public async Task The_default_variant_is_what_staff_print_with_until_it_is_taken_out_of_use_and_the_kind_s_takes_over()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        const string type = PrintTemplateCatalog.WoundCertificate;
        var before = await billing.GetAsync<DocumentTemplateChoices>($"/api/v1/print/templates/{type}");
        var kindDefault = before.Variants.Where(v => v.IsDefault).ShouldHaveSingleItem();
        kindDefault.DocumentType.ShouldBe(PrintTemplateCatalog.ClinicalNote, "wound certificates have no template of their own yet");

        var name = "Police copy " + Guid.NewGuid().ToString("N")[..8];
        var created = await admin.PostAsync<DocumentTemplateDetail>($"{Base}/{type}/variants", new CreateDocumentTemplateRequest(
            name, ForThisFacility: true, PrintTemplate.Default with { Letterhead = PrintLetterhead.None, Copies = 2, CopyLabels = ["Police copy", "Hospital copy"] },
            MakeDefault: true));
        created.Variant.IsDefault.ShouldBeTrue();

        var now = await billing.GetAsync<DocumentTemplateChoices>($"/api/v1/print/templates/{type}");
        now.Variants[0].Id.ShouldBe(created.Variant.Id, "the type's own default at the facility comes before its kind's");
        now.Variants[0].IsDefault.ShouldBeTrue();
        now.Variants.Count(v => v.IsDefault).ShouldBe(1);
        now.Copies.Select(c => c.Label).ShouldBe(["Police copy", "Hospital copy"]);
        (await admin.GetAsync<DocumentTemplateCatalogDto>(Base)).Types.Single(t => t.Key == type).PrintsWith.ShouldNotBeNull().Id.ShouldBe(created.Variant.Id);

        // A second default for the same place takes over from the first; there is only ever one.
        var other = await admin.PostAsync<DocumentTemplateDetail>($"{Base}/{type}/variants", new CreateDocumentTemplateRequest(
            name + " (2)", ForThisFacility: true, PrintTemplate.Default, MakeDefault: true));
        var first = await admin.GetAsync<DocumentTemplateDetail>($"{Base}/variants/{created.Variant.Id}");
        first.Variant.IsDefault.ShouldBeFalse();
        first = await admin.PostAsync<DocumentTemplateDetail>($"{Base}/variants/{created.Variant.Id}/default", new ChangeDocumentTemplateRequest(first.Variant.Version));
        first.Variant.IsDefault.ShouldBeTrue();
        (await admin.GetAsync<DocumentTemplateDetail>($"{Base}/variants/{other.Variant.Id}")).Variant.IsDefault.ShouldBeFalse();

        // Taken out of use, the default gives way to the kind's; one out of use is put back before it is the default again.
        var otherNow = await admin.GetAsync<DocumentTemplateDetail>($"{Base}/variants/{other.Variant.Id}");
        otherNow = await admin.PostAsync<DocumentTemplateDetail>($"{Base}/variants/{other.Variant.Id}/deactivate", new ChangeDocumentTemplateRequest(otherNow.Variant.Version));
        using (var inactive = await admin.SendRawAsync(HttpMethod.Post, $"{Base}/variants/{other.Variant.Id}/default", new ChangeDocumentTemplateRequest(otherNow.Variant.Version)))
        {
            inactive.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        }

        var deactivated = await admin.PostAsync<DocumentTemplateDetail>($"{Base}/variants/{created.Variant.Id}/deactivate", new ChangeDocumentTemplateRequest(first.Variant.Version));
        deactivated.Variant.IsDefault.ShouldBeFalse();
        var after = await billing.GetAsync<DocumentTemplateChoices>($"/api/v1/print/templates/{type}");
        after.Variants.Where(v => v.IsDefault).ShouldHaveSingleItem().Id.ShouldBe(kindDefault.Id, "back to the clinical notes template");
        after.Variants.ShouldNotContain(v => v.Id == created.Variant.Id || v.Id == other.Variant.Id);

        var activated = await admin.PostAsync<DocumentTemplateDetail>($"{Base}/variants/{other.Variant.Id}/activate", new ChangeDocumentTemplateRequest(otherNow.Variant.Version));
        activated.Variant.IsActive.ShouldBeTrue();
        activated.Variant.IsDefault.ShouldBeFalse("put back in use, it is offered, not made the default");
        await admin.PostAsync<DocumentTemplateDetail>($"{Base}/variants/{other.Variant.Id}/deactivate", new ChangeDocumentTemplateRequest(activated.Variant.Version));
    }

    [Fact]
    public async Task The_preview_prints_sample_data_as_the_template_would_with_the_copies_and_the_reprint_mark()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var template = PrintTemplate.Default with
        {
            HeaderLines = ["24-hour emergency: 020 2345 6789"],
            FooterText = "Regd. office: 12 MG Road, Pune",
            HiddenSections = [PrintTemplateCatalog.SectionPayments],
            MarginSideMm = 20,
            BaseFontSizePt = 12,
            Signatories = [new TemplateSignatory("Authorised signatory", "R. Kulkarni", "Billing manager")],
        };

        var original = (await admin.PostAsync<PrintableDocumentDto>($"{Base}/preview",
            new PreviewDocumentTemplateRequest(PrintTemplateCatalog.OpBill, template, Copy: DocumentCopies.All))).Html;
        original.ShouldContain("24-hour emergency: 020 2345 6789");
        original.ShouldContain("Regd. office: 12 MG Road, Pune");
        original.ShouldContain("Sample Patient");
        original.ShouldContain("ORIGINAL FOR RECIPIENT", Case.Sensitive);
        original.ShouldContain("DUPLICATE FOR SUPPLIER", Case.Sensitive);
        original.ShouldContain("GST breakup (CGST, SGST, IGST)");
        original.ShouldNotContain("Payments received", Case.Sensitive, "left out by the template");
        original.ShouldContain("R. Kulkarni");

        var reprint = (await admin.PostAsync<PrintableDocumentDto>($"{Base}/preview",
            new PreviewDocumentTemplateRequest(PrintTemplateCatalog.OpBill, template with { ReprintWatermark = "COPY" }, Reprint: true))).Html;
        reprint.ShouldContain("COPY FOR RECIPIENT", Case.Sensitive);
        reprint.ShouldContain("REPRINT", Case.Sensitive);
        reprint.ShouldNotContain("ORIGINAL", Case.Sensitive, "a reprint never says it is the original");

        await RefusedPreviewAsync(admin, new PreviewDocumentTemplateRequest(PrintTemplateCatalog.OpBill, template, Copy: "transporter"), HttpStatusCode.UnprocessableEntity);
        await RefusedPreviewAsync(admin, new PreviewDocumentTemplateRequest("letters", template), HttpStatusCode.NotFound);
        await RefusedPreviewAsync(admin, new PreviewDocumentTemplateRequest(PrintTemplateCatalog.OpBill,
            template with { HiddenSections = [PrintTemplateCatalog.SectionHsnSac] }), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_document_no_register_keeps_prints_with_the_variant_and_copy_chosen_and_its_own_types_default_before_its_kinds()
    {
        // The rate list: one of the documents that printed with no template before (TPL-06), now with a type of its own.
        const string path = "/api/v1/billing/rate-list/document";
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        var tag = Guid.NewGuid().ToString("N")[..8];
        var choices = await billing.GetAsync<DocumentTemplateChoices>($"/api/v1/print/templates/{PrintTemplateCatalog.RateList}");
        choices.Registered.ShouldBeFalse();
        choices.Variants.Where(v => v.IsDefault).ShouldHaveSingleItem().DocumentType.ShouldBe(
            PrintTemplateCatalog.Other, "the rate list prints with the other documents template until it has one of its own");

        var created = await admin.PostAsync<DocumentTemplateDetail>($"{Base}/{PrintTemplateCatalog.RateList}/variants", new CreateDocumentTemplateRequest(
            "Notice board " + tag, ForThisFacility: true,
            PrintTemplate.Default with { FooterText = $"Displayed as the law asks {tag}", Copies = 2, CopyLabels = ["Notice board", "File"] }));
        var version = created.Variant.Version;
        try
        {
            var chosen = (await billing.GetAsync<PrintableDocumentDto>($"{path}?template={created.Variant.Id}")).Html;
            chosen.ShouldContain($"Displayed as the law asks {tag}");
            chosen.ShouldContain("<div class=\"tpl-copy-label\">Notice board</div>", Case.Sensitive);
            chosen.ShouldContain("<div class=\"tpl-copy-label\">File</div>", Case.Sensitive);
            var one = (await billing.GetAsync<PrintableDocumentDto>($"{path}?template={created.Variant.Id}&copy=2")).Html;
            one.ShouldContain("<div class=\"tpl-copy-label\">File</div>", Case.Sensitive);
            one.ShouldNotContain("<div class=\"tpl-copy-label\">Notice board</div>", Case.Sensitive);
            (await billing.GetAsync<PrintableDocumentDto>(path)).Html.ShouldNotContain(tag, Case.Sensitive, "not chosen, not the default");

            // A variant of other documents, one that does not exist, or a copy the template does not have cannot be chosen.
            var labReports = (await billing.GetAsync<DocumentTemplateChoices>($"/api/v1/print/templates/{PrintTemplateCatalog.LabReport}")).Variants[0].Id;
            foreach (var (query, status) in new[]
            {
                ($"template={labReports}", HttpStatusCode.UnprocessableEntity),
                ($"template={Guid.NewGuid()}", HttpStatusCode.NotFound),
                ($"template={created.Variant.Id}&copy=3", HttpStatusCode.UnprocessableEntity),
            })
            {
                using var refused = await billing.SendRawAsync(HttpMethod.Get, $"{path}?{query}");
                refused.StatusCode.ShouldBe(status, query);
            }

            // Its own type's default comes before its kind's: on the printed list and on the PDF.
            version = (await admin.PostAsync<DocumentTemplateDetail>($"{Base}/variants/{created.Variant.Id}/default",
                new ChangeDocumentTemplateRequest(version))).Variant.Version;
            (await billing.GetAsync<PrintableDocumentDto>(path)).Html.ShouldContain($"Displayed as the law asks {tag}");
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/billing/rate-list/pdf?copy=1");
            request.Headers.Add(TestPdfRenderer.Header, TestPdfRenderer.Made);
            using var pdf = await billing.Http.SendAsync(request, TestContext.Current.CancellationToken);
            pdf.StatusCode.ShouldBe(HttpStatusCode.OK);
            var page = TestPdfRenderer.PageOf(await pdf.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
            page.ShouldContain($"Displayed as the law asks {tag}");
            page.ShouldContain("<div class=\"tpl-copy-label\">Notice board</div>", Case.Sensitive);
            page.ShouldNotContain("<div class=\"tpl-copy-label\">File</div>", Case.Sensitive);
        }
        finally
        {
            await admin.PostAsync<DocumentTemplateDetail>($"{Base}/variants/{created.Variant.Id}/deactivate", new ChangeDocumentTemplateRequest(version));
        }
    }

    [Fact]
    public async Task On_upgrade_each_template_kept_as_a_setting_is_the_first_version_of_its_default_so_documents_print_as_before()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();

        // A facility of the test's own, with its receipts template kept as a setting, as the version before kept it.
        var facility = Guid.NewGuid();
        db.Add(new SystemSetting
        {
            Key = PrintTemplateCatalog.SettingKey(PrintTemplateCatalog.Receipt),
            FacilityId = facility,
            Value = """{"letterhead":"Preprinted","topSpaceMm":38,"bottomSpaceMm":12,"showLogo":false,"closingNote":"Thank you.","paper":null}""",
        });
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();

        // The upgrade's start, twice: the second finds the variant the first made.
        var seeder = scope.ServiceProvider.GetServices<ISeeder>().OfType<DocumentTemplateSeeder>().Single();
        await seeder.SeedAsync(db, ct);
        await seeder.SeedAsync(db, ct);

        var variant = await db.Set<DocumentTemplate>().AsNoTracking()
            .SingleAsync(t => t.DocumentType == PrintTemplateCatalog.Receipt && t.FacilityId == facility, ct);
        variant.Name.ShouldBe(DocumentTemplateSeeder.StandardName);
        variant.IsDefault.ShouldBeTrue();
        variant.IsActive.ShouldBeTrue();
        variant.CurrentVersion.ShouldBe(1);
        var version = await db.Set<DocumentTemplateVersion>().AsNoTracking().SingleAsync(v => v.TemplateId == variant.Id, ct);
        version.Id.ShouldBe(variant.CurrentVersionId!.Value);
        var kept = PrintTemplateRules.Read(PrintTemplateCatalog.Find(PrintTemplateCatalog.Receipt)!, version.Options);
        kept.ShouldBe(PrintTemplate.Default with
        {
            Letterhead = PrintLetterhead.Preprinted,
            TopSpaceMm = 38,
            BottomSpaceMm = 12,
            ShowLogo = false,
            ClosingNote = "Thank you.",
        });

        // Receipts at that facility print with it, payment receipts included, until they have a template of their own.
        var templates = scope.ServiceProvider.GetRequiredService<IPrintTemplates>();
        (await templates.GetAsync(PrintTemplateCatalog.PaymentReceipt, facility, ct)).ShouldBe(kept);
        (await templates.GetAsync(PrintTemplateCatalog.Receipt, Guid.NewGuid(), ct)).TopSpaceMm.ShouldBe(0, "another facility's receipts print as they did");
    }

    private static async Task RefusedAsync(ApiClient admin, string type, PrintTemplate template, string field)
    {
        using var response = await admin.SendRawAsync(HttpMethod.Post, $"{Base}/{type}/variants",
            new CreateDocumentTemplateRequest("Refused " + Guid.NewGuid().ToString("N")[..8], ForThisFacility: true, template));
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, field);
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldContain($"\"{field}\"");
    }

    private static async Task RefusedPreviewAsync(ApiClient admin, PreviewDocumentTemplateRequest request, HttpStatusCode status)
    {
        using var response = await admin.SendRawAsync(HttpMethod.Post, $"{Base}/preview", request);
        response.StatusCode.ShouldBe(status);
    }
}
