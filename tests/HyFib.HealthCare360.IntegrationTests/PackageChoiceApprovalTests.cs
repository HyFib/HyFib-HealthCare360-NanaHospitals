using System.Net;
using System.Net.Http.Json;
using HyFib.HealthCare360.Modules.Billing;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Features.Inpatient;
using HyFib.HealthCare360.Modules.Billing.Features.Packages;
using HyFib.HealthCare360.Modules.Billing.Services;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A package bills the services it covers at its own price, not each at theirs: a concession. Its terms were approved by a
/// second person, but which patient's stay or out-patient bill is billed at it was the desk's choice alone. Choosing one now
/// waits for someone else who may approve discounts, who reads what the services come to at their own prices and at the
/// package; nothing changes until then, and the bill is not finalized meanwhile. Taking a package off, which bills every
/// service at its own price again, is made at once.
/// </summary>
public sealed class PackageChoiceApprovalTests(HospitalServer server)
{
    private const string Bills = "/api/v1/billing/bills";
    private const string Accounts = "/api/v1/billing/ip-accounts";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_out_patient_bill_is_billed_at_a_package_only_once_a_second_person_approves_it()
    {
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var dressing = await BillingStay.ServiceAsync(server, "Burn dressing (package choice test)", 600m);
        var package = await PackageAsync("Burn dressing course", PackageUse.OutPatient, 500m, dressing.Id);
        var patient = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Kavya", "Package" + BillingStay.Letters(8), isVip: false);
        var draft = await billing.PostAsync<BillDetail>(Bills, new CreateBillRequest(null, patient.Id, null));
        draft = await billing.PostAsync<BillDetail>($"{Bills}/{draft.Id}/lines", new AddBillLineRequest(dressing.Id, 1m, null, null, null, null, draft.Version));
        draft.PatientAmount.ShouldBe(600m);

        // Asked for, with what the bill comes to now and at the package; the draft is unchanged.
        ApprovalRequestDto asked;
        using (var answer = await billing.SendRawAsync(HttpMethod.Put, $"{Bills}/{draft.Id}/package", new SetBillPackageRequest(package.Id, draft.Version, "Burn dressing course agreed at the clinic")))
        {
            answer.StatusCode.ShouldBe(HttpStatusCode.Accepted, await answer.Content.ReadAsStringAsync(Ct));
            asked = (await answer.Content.ReadFromJsonAsync<ApprovalRequestDto>(ApiClient.Json, Ct)).ShouldNotBeNull();
        }

        (asked.Kind, asked.SubjectId, asked.PatientId).ShouldBe((PackageChoiceApprovals.BillKind, draft.Id, (Guid?)patient.Id));
        asked.Details.Single(d => d.Label == "The bill's services").Value.ShouldBe("1 service(s): ₹600.00 at their own prices");
        asked.Details.Single(d => d.Label == "At the package").Value.ShouldContain("−₹100.00");
        var waiting = await billing.GetAsync<BillDetail>($"{Bills}/{draft.Id}");
        (waiting.Package, waiting.PatientAmount).ShouldBe(((BillPackageSummary?)null, 600m));

        // Not finalized while it waits (at full price, or over a decision still to come); not decided by the desk that asked.
        using (var held = await billing.SendRawAsync(HttpMethod.Post, $"{Bills}/{draft.Id}/finalize", new BillVersionRequest(waiting.Version)))
        {
            held.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await held.Content.ReadAsStringAsync(Ct)).ShouldContain("billing.package_pending");
        }

        (await billing.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{asked.Id}")).CanDecide.ShouldBeFalse();

        // Approved by the accountant: billed at the package.
        await server.ApproveAsAccountantAsync(asked.Id);
        var priced = await billing.GetAsync<BillDetail>($"{Bills}/{draft.Id}");
        priced.Package.ShouldNotBeNull().PackageId.ShouldBe(package.Id);
        priced.PatientAmount.ShouldBe(500m);

        // Taken off at once: every service at its own price again.
        var unpriced = await billing.PutAsync<BillDetail>($"{Bills}/{draft.Id}/package", new SetBillPackageRequest(null, priced.Version));
        (unpriced.Package, unpriced.PatientAmount).ShouldBe(((BillPackageSummary?)null, 600m));
        using var discarded = await billing.SendRawAsync(HttpMethod.Delete, $"{Bills}/{draft.Id}?version={unpriced.Version}");
        discarded.IsSuccessStatusCode.ShouldBeTrue(await discarded.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task A_stay_is_billed_at_a_package_only_once_a_second_person_approves_it()
    {
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        var surgery = await BillingStay.ServiceAsync(server, "Hernia repair (package choice test)", 30_000m);
        var package = await PackageAsync("Hernia repair package", PackageUse.InPatient, 22_000m, surgery.Id);
        await using var stay = await BillingStay.AdmitAsync(server);
        await stay.ChargeAsync(billing, surgery.Id);
        var account = await stay.AccountAsync(billing);

        // Asked for (202, with the request): the stay keeps billing each service at its own price until it is approved, its
        // account names the package waiting, and the request says what the stay's services come to now and at the package.
        // Without a reason (the approver reads it) nothing is asked.
        using (var unexplained = await billing.SendRawAsync(HttpMethod.Put, $"{Accounts}/{account.Id}/package", new AssignPackageRequest(package.Id, account.Version, "ok")))
        {
            unexplained.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await unexplained.Content.ReadAsStringAsync(Ct)).ShouldContain("billing.package_reason");
        }

        (await billing.GetAsync<IpAccountDetail>($"{Accounts}/{account.Id}")).PendingPackage.ShouldBeNull();

        ApprovalRequestDto asked;
        using (var answer = await billing.SendRawAsync(HttpMethod.Put, $"{Accounts}/{account.Id}/package", new AssignPackageRequest(package.Id, account.Version, "Hernia repair at the package price")))
        {
            answer.StatusCode.ShouldBe(HttpStatusCode.Accepted, await answer.Content.ReadAsStringAsync(Ct));
            asked = (await answer.Content.ReadFromJsonAsync<ApprovalRequestDto>(ApiClient.Json, Ct)).ShouldNotBeNull();
        }

        var waiting = await billing.GetAsync<IpAccountDetail>($"{Accounts}/{account.Id}");
        waiting.PackageId.ShouldBeNull();
        var pending = waiting.PendingPackage.ShouldNotBeNull();
        (pending.ApprovalId, pending.PackageId, pending.PackageName, pending.PackagePrice).ShouldBe((asked.Id, package.Id, package.Name, (decimal?)22_000m));
        (await server.WaitingStayPackageAsync(billing, account.Id)).Id.ShouldBe(asked.Id);
        asked.Summary.ShouldStartWith($"Admission {account.AdmissionNumber} billed at package");
        asked.Details.Single(d => d.Label == "Why it waits").Value.ShouldContain("concession");
        asked.Details.Single(d => d.Label == "At the package").Value.ShouldContain("−₹8,000.00");

        // The final bill is not finalized while it waits.
        var draft = await billing.PostAsync<BillDetail>($"{Accounts}/{account.Id}/final-bill");
        using (var held = await billing.SendRawAsync(HttpMethod.Post, $"{Bills}/{draft.Id}/finalize", new BillVersionRequest(draft.Version)))
        {
            held.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await held.Content.ReadAsStringAsync(Ct)).ShouldContain("billing.package_pending");
        }

        // Approved by the accountant: the stay is at the package, and its draft final bill prepared again with it.
        await server.ApproveAsAccountantAsync(asked.Id);
        (await billing.GetAsync<IpAccountDetail>($"{Accounts}/{account.Id}")).PackageId.ShouldBe(package.Id);
        (await billing.GetAsync<PackageStatus>($"{Accounts}/{account.Id}/package-status")).PackagePrice.ShouldBe(22_000m);
        (await billing.GetAsync<BillDetail>($"{Bills}/{draft.Id}")).Package.ShouldNotBeNull().PackageId.ShouldBe(package.Id);

        // Taken off at once.
        var current = await billing.GetAsync<IpAccountDetail>($"{Accounts}/{account.Id}");
        using (var removed = await billing.SendRawAsync(HttpMethod.Put, $"{Accounts}/{account.Id}/package", new AssignPackageRequest(null, current.Version)))
        {
            removed.StatusCode.ShouldBe(HttpStatusCode.NoContent, await removed.Content.ReadAsStringAsync(Ct));
        }

        (await billing.GetAsync<IpAccountDetail>($"{Accounts}/{account.Id}")).PackageId.ShouldBeNull();
        var final = await billing.GetAsync<BillDetail>($"{Bills}/{draft.Id}");
        using var discarded = await billing.SendRawAsync(HttpMethod.Delete, $"{Bills}/{final.Id}?version={final.Version}");
        discarded.IsSuccessStatusCode.ShouldBeTrue(await discarded.Content.ReadAsStringAsync(Ct));
    }

    /// <summary>
    /// EHR-07: a package asked for on an out-patient bill before the patient's record was restricted (VIP) is approved only
    /// by someone who may open the record. One who may not is refused, and the bill keeps its own prices; once they break the
    /// glass, their approval bills it at the package.
    /// </summary>
    [Fact]
    public async Task On_a_restricted_record_a_bills_package_is_approved_only_by_one_who_may_open_it()
    {
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var dressing = await BillingStay.ServiceAsync(server, "Burn dressing (restricted package test)", 600m);
        var package = await PackageAsync("Burn dressing course", PackageUse.OutPatient, 500m, dressing.Id);
        var patient = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Kavya", "Package" + BillingStay.Letters(8), isVip: false);
        var draft = await billing.PostAsync<BillDetail>(Bills, new CreateBillRequest(null, patient.Id, null));
        draft = await billing.PostAsync<BillDetail>($"{Bills}/{draft.Id}/lines", new AddBillLineRequest(dressing.Id, 1m, null, null, null, null, draft.Version));
        var asked = await DischargeStays.AcceptedAsync(billing, HttpMethod.Put, $"{Bills}/{draft.Id}/package",
            new SetBillPackageRequest(package.Id, draft.Version, "Burn dressing course agreed at the clinic"));
        await RestrictedRecords.MakeVipAsync(server, patient.Id);
        var approver = await RestrictedRecordActors.WhoMayNotOpenAsync(server, "packages", BillingPermissions.DiscountsApprove);

        await RestrictedRecordActors.ApprovedOnceTheGlassIsBrokenAsync(server, approver, asked, patient.Id);
        await RestrictedRecords.MakeVipAsync(server, patient.Id, vip: false);
        (await billing.GetAsync<BillDetail>($"{Bills}/{draft.Id}")).Package.ShouldNotBeNull().PackageId.ShouldBe(package.Id);
    }

    /// <summary>
    /// EHR-07: a package asked for on a stay before the patient's record was restricted (VIP) is approved only by someone who
    /// may open the record. One who may not is refused, and the stay keeps billing each service at its price; once they break
    /// the glass, their approval puts the stay at the package.
    /// </summary>
    [Fact]
    public async Task On_a_restricted_record_a_stays_package_is_approved_only_by_one_who_may_open_it()
    {
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        var surgery = await BillingStay.ServiceAsync(server, "Hernia repair (restricted package test)", 30_000m);
        var package = await PackageAsync("Hernia repair package", PackageUse.InPatient, 22_000m, surgery.Id);
        await using var stay = await BillingStay.AdmitAsync(server);
        await stay.ChargeAsync(billing, surgery.Id);
        var account = await stay.AccountAsync(billing);
        var asked = await DischargeStays.AcceptedAsync(billing, HttpMethod.Put, $"{Accounts}/{account.Id}/package",
            new AssignPackageRequest(package.Id, account.Version, "Hernia repair at the package price"));
        await RestrictedRecords.MakeVipAsync(server, stay.PatientId);
        var approver = await RestrictedRecordActors.WhoMayNotOpenAsync(server, "packages", BillingPermissions.DiscountsApprove);

        await RestrictedRecordActors.ApprovedOnceTheGlassIsBrokenAsync(server, approver, asked, stay.PatientId);
        await RestrictedRecords.MakeVipAsync(server, stay.PatientId, vip: false);
        (await billing.GetAsync<IpAccountDetail>($"{Accounts}/{account.Id}")).PackageId.ShouldBe(package.Id);
    }

    /// <summary>A package in use (its terms approved by the other administrator) that covers the service in full.</summary>
    private async Task<PackageDetail> PackageAsync(string name, PackageUse usedFor, decimal price, Guid coveredService)
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var item = await BillingStay.ServiceAsync(server, name, price, ServiceCategory.Package);
        return await server.SavePackageAsync(admin, new SavePackageRequest(
            "PKG-" + BillingStay.Letters(8).ToUpperInvariant(), name, item.Id, price, null, null, usedFor, null, true,
            [new PackageInclusionInput(coveredService, null, null, null, "The procedure")], null));
    }
}
