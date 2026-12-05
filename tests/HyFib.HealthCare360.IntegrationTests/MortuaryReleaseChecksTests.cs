using System.Net;
using HyFib.HealthCare360.Modules.Clinical.Features.VitalRegistration;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Features.Discharge;
using HyFib.HealthCare360.Modules.Inpatient.Services;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Mortuary;
using HyFib.HealthCare360.Modules.SupportServices.Features.Mortuary;
using HyFib.HealthCare360.Modules.SupportServices.Services;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Documents;
using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// What a body's release stands on, over the real API and PostgreSQL: a patient who died here goes to the relatives only once the
/// MCCD is issued and confirmed; the tag read at the release matches the record or the body stays; a medico-legal body's release
/// takes the police's clearance in parts, none a placeholder; and dues on the bill are shown and flagged to billing, never a reason
/// to hold the body.
/// </summary>
public sealed class MortuaryReleaseChecksTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_body_goes_to_the_relatives_once_the_mccd_is_confirmed_and_only_to_the_body_whose_tag_matches()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var nurse = await server.SignInAsync(Users.Nurse);
        var doctor = await server.SignInAsync(Users.Doctor);
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var slot = await SlotAsync(admin);
        var patient = await BirthsAndDeathsTests.RegisterAsync(frontOffice, Gender.Male, new DateOnly(1958, 2, 3));
        var death = await doctor.PostAsync<DeathRecordDto>("/api/v1/mrd/deaths", BirthsAndDeathsTests.Certificate(patient.Id, DateTimeOffset.UtcNow.AddHours(-2)));
        var body = await nurse.PostAsync<BodyDto>("/api/v1/mortuary/bodies", new ReceiveBodyRequest(
            BodySource.InHospitalDeath, patient.Id, null, true, null, null, null, "Ward 2 attender", false, null, null, null, "Gold ring", slot));
        var path = $"/api/v1/mortuary/bodies/{body.Id}/release";
        var release = new ReleaseBodyRequest(ReleaseTo.Relatives, "Suresh Kumar", "Son", "Aadhaar XXXX-4410", null, true, null, body.Version, null,
            new BodyTagReading(body.Number, patient.Uhid, null, null));

        // The release dialog shows the MCCD as it stands and the bill: issued, not yet confirmed; nothing due.
        var check = await nurse.GetAsync<ReleaseCheckDto>($"{path.Replace("/release", "/release-check")}");
        check.MccdRequiredFor.ShouldContain(ReleaseTo.Relatives);
        check.MccdRequiredFor.ShouldNotContain(ReleaseTo.PoliceForPostMortem);
        check.Mccd.ShouldNotBeNull().ShouldSatisfyAllConditions(m => m.SerialNumber.ShouldBe(death.SerialNumber), m => m.Settled.ShouldBeFalse());
        (check.BillStatus, check.DuesAmount).ShouldBe((BodyBillStatus.Settled, 0m));

        // The MCCD waits for a second doctor: the body does not go.
        (await BirthsAndDeathsTests.RefusalAsync(nurse, HttpMethod.Post, path, release)).ShouldBe("mortuary.mccd_unconfirmed");
        await DeathCertificateConfirmationTests.ConfirmAsync(server, death);
        (await nurse.GetAsync<ReleaseCheckDto>(path.Replace("/release", "/release-check"))).Mccd.ShouldNotBeNull().Settled.ShouldBeTrue();

        // The wrong body is never handed over: a tag of another body, or of another patient, or a tag not read.
        (await BirthsAndDeathsTests.RefusalAsync(nurse, HttpMethod.Post, path, release with { Tag = new BodyTagReading("NHMB26-99999", patient.Uhid, null, null) }))
            .ShouldBe("mortuary.tag_mismatch");
        (await BirthsAndDeathsTests.RefusalAsync(nurse, HttpMethod.Post, path, release with { Tag = new BodyTagReading(body.Number, "NH-OTHER-1", null, null) }))
            .ShouldBe("mortuary.tag_mismatch");
        using (var unread = await nurse.SendRawAsync(HttpMethod.Post, path, release with { Tag = null }))
        {
            unread.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await unread.Content.ReadAsStringAsync(Ct)).ShouldContain("tagNumber");
        }

        using (var noUhid = await nurse.SendRawAsync(HttpMethod.Post, path, release with { Tag = new BodyTagReading(body.Number, null, null, null) }))
        {
            noUhid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await noUhid.Content.ReadAsStringAsync(Ct)).ShouldContain("tagUhid");
        }

        (await nurse.GetAsync<BodyDto>($"/api/v1/mortuary/bodies/{body.Id}")).Status.ShouldBe(BodyStatus.InStorage);

        // Issued and confirmed, and the tag matches: the body goes, and the record keeps what it stood on.
        var released = await nurse.PostAsync<BodyDto>(path, release);
        (released.Status, released.MccdNumber, released.TagNumber, released.TagUhid, released.BillStatus)
            .ShouldBe((BodyStatus.Released, death.SerialNumber, body.Number, patient.Uhid.ToUpperInvariant(), BodyBillStatus.Settled));
        var slip = await nurse.GetAsync<PrintableDocumentDto>($"/api/v1/mortuary/bodies/{body.Id}/slip/document");
        slip.Html.ShouldContain(death.SerialNumber);
    }

    [Fact]
    public async Task A_medico_legal_bodys_release_takes_the_police_clearance_in_parts_and_shows_it_on_the_register()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var nurse = await server.SignInAsync(Users.Nurse);
        var slot = await SlotAsync(admin);
        var body = await nurse.PostAsync<BodyDto>("/api/v1/mortuary/bodies", new ReceiveBodyRequest(
            BodySource.Police, null, "Unknown male, about 40", false, "Male", 40, null, "HC 1123, B2 police station", true, "MLC 90/2026", "B2 Ashok Nagar",
            "Scar on left forearm", null, slot));
        var path = $"/api/v1/mortuary/bodies/{body.Id}/release";
        var today = IndiaClock.LocalDate(DateTimeOffset.UtcNow);
        var clearance = new PoliceClearanceDetails("B2 Ashok Nagar", "Inquest 93/2026", "SI Kannan", "4521", today);
        var release = new ReleaseBodyRequest(ReleaseTo.Municipality, "Corporation sanitary inspector", null, null, clearance, false, null, body.Version, null,
            new BodyTagReading(body.Number, null, "Unknown male, about 40", 40));
        var witness = await server.WitnessAsync(nurse, Users.SecondNurse, MortuaryService.ReleaseWitness.Key, null);

        // Free text, a placeholder, a missing part or a date in the future is not a clearance.
        foreach (var (bad, field) in new (PoliceClearanceDetails?, string)[]
                 {
                     (null, "policeClearance"),
                     (clearance with { Station = "N/A" }, "policeClearance.station"),
                     (clearance with { CaseNumber = "xxx" }, "policeClearance.caseNumber"),
                     (clearance with { OfficerName = "" }, "policeClearance.officerName"),
                     (clearance with { OfficerNumber = "pending" }, "policeClearance.officerNumber"),
                     (clearance with { Date = null }, "policeClearance.date"),
                     (clearance with { Date = today.AddDays(1) }, "policeClearance.date"),
                 })
        {
            using var refused = await nurse.SendRawAsync(HttpMethod.Post, path, release with { Clearance = bad, WitnessConfirmationId = witness.ConfirmationId });
            refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest, field);
            (await refused.Content.ReadAsStringAsync(Ct)).ShouldContain(field);
        }

        // A tag that reads another body's description is not this body.
        (await BirthsAndDeathsTests.RefusalAsync(nurse, HttpMethod.Post, path,
                release with { Tag = new BodyTagReading(body.Number, null, "Unknown male, about 40", 55), WitnessConfirmationId = witness.ConfirmationId }))
            .ShouldBe("mortuary.tag_mismatch");

        var released = await nurse.PostAsync<BodyDto>(path, release with { WitnessConfirmationId = witness.ConfirmationId });
        released.Clearance.ShouldBe(clearance);
        (released.TagName, released.TagAgeYears, released.MccdNumber, released.BillStatus).ShouldBe(("Unknown male, about 40", 40, null, null));

        // The release register shows the clearance, in parts and in a line; the slip prints it.
        var register = await nurse.GetAsync<List<BodyDto>>("/api/v1/mortuary/bodies?status=Released");
        register.Single(b => b.Id == body.Id).ShouldSatisfyAllConditions(
            b => b.Clearance.ShouldBe(clearance),
            b => b.PoliceClearance.ShouldBe(clearance.Summary));
        (await nurse.GetAsync<PrintableDocumentDto>($"/api/v1/mortuary/bodies/{body.Id}/slip/document")).Html.ShouldContain("Inquest 93/2026");
    }

    [Fact]
    public async Task Dues_on_the_bill_never_hold_the_body_and_are_audited_and_flagged_to_billing()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var nurse = await server.SignInAsync(Users.Nurse);
        var doctor = await server.SignInAsync(Users.Doctor);
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var billing = await server.SignInAsync(Users.Billing);
        var slot = await SlotAsync(admin);
        var patient = await BirthsAndDeathsTests.RegisterAsync(frontOffice, Gender.Female, new DateOnly(1966, 8, 9));
        var bill = await AbdmInvoiceExportTests.FinalizedBillAsync(frontOffice, billing, patient.Id, dressings: 3m);
        bill.DueAmount.ShouldBeGreaterThan(0m);
        var death = await doctor.PostAsync<DeathRecordDto>("/api/v1/mrd/deaths", BirthsAndDeathsTests.Certificate(patient.Id, DateTimeOffset.UtcNow.AddHours(-2)));
        await DeathCertificateConfirmationTests.ConfirmAsync(server, death);
        var body = await nurse.PostAsync<BodyDto>("/api/v1/mortuary/bodies", new ReceiveBodyRequest(
            BodySource.InHospitalDeath, patient.Id, null, true, null, null, null, "Ward 2 attender", false, null, null, null, null, slot));
        var path = $"/api/v1/mortuary/bodies/{body.Id}/release";

        // The dialog shows the dues, with no approval of management.
        var check = await nurse.GetAsync<ReleaseCheckDto>(path.Replace("/release", "/release-check"));
        (check.BillStatus, check.DuesAmount, check.DuesApproved).ShouldBe((BodyBillStatus.DuesOutstanding, bill.DueAmount, false));

        var since = DateTimeOffset.UtcNow;
        var released = await nurse.PostAsync<BodyDto>(path, new ReleaseBodyRequest(
            ReleaseTo.Relatives, "Ramesh Kumar", "Husband", "Aadhaar XXXX-7711", null, true, null, body.Version, null,
            new BodyTagReading(body.Number, patient.Uhid, null, null)));
        (released.Status, released.BillStatus, released.DuesAmount).ShouldBe((BodyStatus.Released, BodyBillStatus.DuesOutstanding, bill.DueAmount));

        // The release is audited as a warning, and billing is told, on the outbox in the release's own transaction.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var id = body.Id.ToString();
            var audit = await db.Set<AuditEvent>().AsNoTracking().SingleAsync(e => e.EntityId == id && e.Action == "mortuary.body_released", Ct);
            audit.Severity.ShouldBe(AuditSeverity.Warning);
            audit.Summary.ShouldNotBeNull().ShouldContain("flagged to billing");
            var queued = (await db.Set<OutboxMessage>().AsNoTracking().Where(m => m.Type == SupportAlertOutboxHandler.MessageType).ToListAsync(Ct))
                .Select(m => m.Read<SupportAlert>()).Where(a => a.Title.Contains(body.Number, StringComparison.Ordinal)).ToList();
            queued.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
                a => a.Permission.ShouldBe(MortuaryService.BillingDuesPermission),
                a => a.Severity.ShouldBe("warning"));
        }

        var alerts = await AlertsAsync(n => n.CreatedAt >= since && n.Title == $"Body {body.Number} released with dues outstanding");
        alerts.ShouldNotBeEmpty();
        alerts.ShouldAllBe(a => a.Severity == "warning" && a.Category == "billing");
    }

    [Fact]
    public async Task A_body_with_no_certificate_does_not_go_to_the_relatives_until_one_is_issued_and_confirmed()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var nurse = await server.SignInAsync(Users.Nurse);
        var doctor = await server.SignInAsync(Users.Doctor);
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var slot = await SlotAsync(admin);
        var patient = await BirthsAndDeathsTests.RegisterAsync(frontOffice, Gender.Male, new DateOnly(1949, 5, 6));

        // Certified in error and withdrawn after the body came in: the patient has no certificate any more.
        var wrong = await doctor.PostAsync<DeathRecordDto>("/api/v1/mrd/deaths", BirthsAndDeathsTests.Certificate(patient.Id, DateTimeOffset.UtcNow.AddHours(-2)));
        var body = await nurse.PostAsync<BodyDto>("/api/v1/mortuary/bodies", new ReceiveBodyRequest(
            BodySource.InHospitalDeath, patient.Id, null, true, null, null, null, "Ward 2 attender", false, null, null, null, null, slot));
        var asked = await DeathCertificateConfirmationTests.WaitingRequestAsync(doctor, wrong.Id);
        await doctor.PostAsync<ApprovalRequestDto>($"/api/v1/approvals/{asked.Id}/withdraw", new WithdrawApprovalRequest(asked.Version));
        await doctor.PostAsync<DeathRecordDto>($"/api/v1/mrd/deaths/{wrong.Id}/entered-in-error", new VitalEntryErrorRequest("Certified on the wrong patient", wrong.Version));

        var path = $"/api/v1/mortuary/bodies/{body.Id}/release";
        var release = new ReleaseBodyRequest(ReleaseTo.Relatives, "Suresh Kumar", "Son", "Aadhaar XXXX-4410", null, true, null, body.Version, null,
            new BodyTagReading(body.Number, patient.Uhid, null, null));
        (await nurse.GetAsync<ReleaseCheckDto>(path.Replace("/release", "/release-check"))).Mccd.ShouldBeNull();
        (await BirthsAndDeathsTests.RefusalAsync(nurse, HttpMethod.Post, path, release)).ShouldBe("mortuary.mccd_missing");
        (await nurse.GetAsync<BodyDto>($"/api/v1/mortuary/bodies/{body.Id}")).Status.ShouldBe(BodyStatus.InStorage);

        // Certified again and confirmed by a second doctor: the body goes.
        var death = await doctor.PostAsync<DeathRecordDto>("/api/v1/mrd/deaths", BirthsAndDeathsTests.Certificate(patient.Id, DateTimeOffset.UtcNow.AddHours(-2)));
        await DeathCertificateConfirmationTests.ConfirmAsync(server, death);
        var released = await nurse.PostAsync<BodyDto>(path, release);
        (released.Status, released.MccdNumber).ShouldBe((BodyStatus.Released, death.SerialNumber));
    }

    [Fact]
    public async Task A_death_the_certificate_calls_medico_legal_goes_to_the_relatives_only_on_the_police_clearance_with_a_witness_and_is_never_donated()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var nurse = await server.SignInAsync(Users.Nurse);
        var doctor = await server.SignInAsync(Users.Doctor);
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var slot = await SlotAsync(admin);
        var patient = await BirthsAndDeathsTests.RegisterAsync(frontOffice, Gender.Male, new DateOnly(1980, 9, 1));
        var death = await doctor.PostAsync<DeathRecordDto>("/api/v1/mrd/deaths",
            BirthsAndDeathsTests.Certificate(patient.Id, DateTimeOffset.UtcNow.AddHours(-2)) with { MedicoLegal = true });
        await DeathCertificateConfirmationTests.ConfirmAsync(server, death);

        // The body is received as a non-medico-legal one (the visit was not marked), but the hospital's own certificate says otherwise.
        var body = await nurse.PostAsync<BodyDto>("/api/v1/mortuary/bodies", new ReceiveBodyRequest(
            BodySource.InHospitalDeath, patient.Id, null, true, null, null, null, "Ward 2 attender", false, null, null, null, null, slot));
        body.IsMlc.ShouldBeTrue("the register shows it medico-legal, as the MCCD says and the release treats it");
        var path = $"/api/v1/mortuary/bodies/{body.Id}/release";
        var check = await nurse.GetAsync<ReleaseCheckDto>(path.Replace("/release", "/release-check"));
        check.MedicoLegal.ShouldBeTrue();
        check.MccdRequiredFor.ShouldBeEmpty();
        check.ClearanceRequiredFor.ShouldNotBeNull().ShouldContain(ReleaseTo.Relatives);

        var clearance = new PoliceClearanceDetails("B2 Ashok Nagar", "Inquest 71/2026", "SI Kannan", "4521", IndiaClock.LocalDate(DateTimeOffset.UtcNow));
        var release = new ReleaseBodyRequest(ReleaseTo.Relatives, "Suresh Kumar", "Son", "Aadhaar XXXX-4410", null, true, null, body.Version, null,
            new BodyTagReading(body.Number, patient.Uhid, null, null));
        using (var noClearance = await nurse.SendRawAsync(HttpMethod.Post, path, release))
        {
            noClearance.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await noClearance.Content.ReadAsStringAsync(Ct)).ShouldContain("policeClearance");
        }

        (await BirthsAndDeathsTests.RefusalAsync(nurse, HttpMethod.Post, path, release with { Clearance = clearance })).ShouldBe("mortuary.witness_required");
        (await BirthsAndDeathsTests.RefusalAsync(nurse, HttpMethod.Post, path,
            release with { To = ReleaseTo.BodyDonation, ReceivedBy = "Anatomy department", Relationship = null, IdProof = null })).ShouldBe("mortuary.mlc_donation");

        var witness = await server.WitnessAsync(nurse, Users.SecondNurse, MortuaryService.ReleaseWitness.Key, patient.Id);
        var released = await nurse.PostAsync<BodyDto>(path, release with { Clearance = clearance, WitnessConfirmationId = witness.ConfirmationId });
        (released.Status, released.Clearance, released.MccdNumber, released.ReleaseWitnessName).ShouldBe((BodyStatus.Released, clearance, null, witness.Name));

        // Released as medico-legal: the register and the slip say so, and keep saying so.
        released.IsMlc.ShouldBeTrue();
        (await nurse.GetAsync<PrintableDocumentDto>($"/api/v1/mortuary/bodies/{body.Id}/slip/document")).Html
            .ShouldContain("""Medico-legal</span><span class="value">Yes""", Case.Sensitive);
        await using (var scope = server.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<BodyRecord>().IgnoreQueryFilters()
                .Where(b => b.Id == body.Id).Select(b => b.IsMlc).SingleAsync(Ct)).ShouldBeTrue("kept on the record at release");
        }
    }

    [Fact]
    public async Task A_body_brought_dead_goes_to_the_relatives_only_on_the_police_clearance_and_is_not_received_for_a_patient_of_the_hospital()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var nurse = await server.SignInAsync(Users.Nurse);
        var doctor = await server.SignInAsync(Users.Doctor);
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var slot = await SlotAsync(admin);

        // A patient in a bed, or one whose death the hospital recorded, does not come in as brought dead: that would skip the MCCD.
        var (inBed, stay) = await DischargeStays.AdmitAsync(server, frontOffice, doctor);
        var broughtDead = new ReceiveBodyRequest(BodySource.BroughtDead, inBed.Id, null, true, null, null, null, "Ambulance 108", false, null, null, null, null, slot);
        (await BirthsAndDeathsTests.RefusalAsync(nurse, HttpMethod.Post, "/api/v1/mortuary/bodies", broughtDead)).ShouldBe("mortuary.died_in_hospital");
        await DischargeStays.CancelAsync(frontOffice, nurse, stay.Id);
        var certified = await BirthsAndDeathsTests.RegisterAsync(frontOffice, Gender.Male, new DateOnly(1962, 4, 4));
        await doctor.PostAsync<DeathRecordDto>("/api/v1/mrd/deaths", BirthsAndDeathsTests.Certificate(certified.Id, DateTimeOffset.UtcNow.AddHours(-2)));
        (await BirthsAndDeathsTests.RefusalAsync(nurse, HttpMethod.Post, "/api/v1/mortuary/bodies", broughtDead with { PatientId = certified.Id }))
            .ShouldBe("mortuary.died_in_hospital");

        // A body with no patient record, brought dead: the police's case.
        var body = await nurse.PostAsync<BodyDto>("/api/v1/mortuary/bodies", new ReceiveBodyRequest(
            BodySource.BroughtDead, null, "Ravi Kumar, brought dead", true, "Male", 45, null, "Ambulance 108", false, null, null, "Mole on the neck", null, slot));
        body.IsMlc.ShouldBeTrue("the register shows a body brought dead as medico-legal, as the release treats it");
        var path = $"/api/v1/mortuary/bodies/{body.Id}/release";
        var check = await nurse.GetAsync<ReleaseCheckDto>(path.Replace("/release", "/release-check"));
        (check.MedicoLegal, check.MccdRequiredFor.Count).ShouldBe((true, 0));
        check.ClearanceRequiredFor.ShouldNotBeNull().ShouldContain(ReleaseTo.Relatives);

        var clearance = new PoliceClearanceDetails("B2 Ashok Nagar", "Inquest 81/2026", "SI Kannan", "4521", IndiaClock.LocalDate(DateTimeOffset.UtcNow));
        var release = new ReleaseBodyRequest(ReleaseTo.Relatives, "Suresh Kumar", "Son", "Aadhaar XXXX-4410", null, true, null, body.Version, null,
            new BodyTagReading(body.Number, null, "Ravi Kumar, brought dead", 45));
        using (var noClearance = await nurse.SendRawAsync(HttpMethod.Post, path, release))
        {
            noClearance.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await noClearance.Content.ReadAsStringAsync(Ct)).ShouldContain("policeClearance");
        }

        (await BirthsAndDeathsTests.RefusalAsync(nurse, HttpMethod.Post, path, release with { Clearance = clearance })).ShouldBe("mortuary.witness_required");
        var witness = await server.WitnessAsync(nurse, Users.SecondNurse, MortuaryService.ReleaseWitness.Key, null);
        var released = await nurse.PostAsync<BodyDto>(path, release with { Clearance = clearance, WitnessConfirmationId = witness.ConfirmationId });
        (released.Status, released.Clearance).ShouldBe((BodyStatus.Released, clearance));
        var slip = (await nurse.GetAsync<PrintableDocumentDto>($"/api/v1/mortuary/bodies/{body.Id}/slip/document")).Html;
        slip.ShouldContain("""Medico-legal</span><span class="value">Yes""", Case.Sensitive,
            "the slip agrees with the release: a body brought dead is medico-legal");
    }

    [Fact]
    public async Task Unbilled_services_of_an_open_stay_count_as_dues_outstanding_flagged_to_billing_and_never_hold_the_body()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var nurse = await server.SignInAsync(Users.Nurse);
        var doctor = await server.SignInAsync(Users.Doctor);
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var slot = await SlotAsync(admin);

        // Admitted yesterday: the night's bed and nursing day are charged, and no bill has been finalized (a final bill is not drafted for a death on the ward).
        var (patient, stay) = await DischargeStays.AdmitAsync(server, frontOffice, doctor, admittedAt: IndiaClock.AtLocal(server.Today.AddDays(-1), new TimeOnly(10, 0)));
        await PostDueBedDaysAsync(stay.Id);
        var death = await doctor.PostAsync<DeathRecordDto>("/api/v1/mrd/deaths",
            BirthsAndDeathsTests.Certificate(patient.Id, DateTimeOffset.UtcNow.AddHours(-2)) with { AdmissionId = stay.Id });
        await DeathCertificateConfirmationTests.ConfirmAsync(server, death);
        var body = await nurse.PostAsync<BodyDto>("/api/v1/mortuary/bodies", new ReceiveBodyRequest(
            BodySource.InHospitalDeath, patient.Id, null, true, null, null, null, "Ward 2 attender", false, null, null, null, null, slot));
        var path = $"/api/v1/mortuary/bodies/{body.Id}/release";

        var check = await nurse.GetAsync<ReleaseCheckDto>(path.Replace("/release", "/release-check"));
        (check.BillStatus, check.DuesApproved).ShouldBe((BodyBillStatus.DuesOutstanding, false));
        check.DuesAmount.ShouldNotBeNull().ShouldBeGreaterThan(0m);

        var released = await nurse.PostAsync<BodyDto>(path, new ReleaseBodyRequest(
            ReleaseTo.Relatives, "Ramesh Kumar", "Brother", "Aadhaar XXXX-7712", null, true, null, body.Version, null,
            new BodyTagReading(body.Number, patient.Uhid, null, null)));
        (released.Status, released.BillStatus, released.DuesAmount).ShouldBe((BodyStatus.Released, BodyBillStatus.DuesOutstanding, check.DuesAmount));

        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var id = body.Id.ToString();
            (await db.Set<AuditEvent>().AsNoTracking().SingleAsync(e => e.EntityId == id && e.Action == "mortuary.body_released", Ct)).Severity
                .ShouldBe(AuditSeverity.Warning);
            var alert = (await QueuedDuesAlertsAsync(db, body.Number)).ShouldHaveSingleItem();
            alert.Permission.ShouldBe(MortuaryService.BillingDuesPermission);

            // It opens the patient's bills with a balance due, a screen whoever manages inpatient billing can open (the mortuary
            // needs a mortuary permission the billing role does not have).
            alert.Link.ShouldBe($"/billing/bills?q={patient.Uhid}&due=true");
            alert.Body.ShouldContain($"UHID {patient.Uhid}");
        }

        // The ward closes the stay as expired; the bed is cleaned.
        await nurse.PostAsync<DischargeResult>(DischargeStays.Complete(stay.Id),
            new CompleteDischargeRequest(DischargeType.Expired, null, "Declared dead at 06:10 by the duty doctor", NotifyPatient: false));
        await DischargeStays.CleanBedAsync(nurse, stay.Id);
    }

    [Fact]
    public async Task Dues_management_approved_are_recorded_as_approved_and_not_flagged_to_billing()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var nurse = await server.SignInAsync(Users.Nurse);
        var doctor = await server.SignInAsync(Users.Doctor);
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var slot = await SlotAsync(admin);

        // The stay owes its unbilled days, and management approves leaving with them.
        var (patient, stay) = await DischargeStays.AdmitAsync(server, frontOffice, doctor, admittedAt: IndiaClock.AtLocal(server.Today.AddDays(-1), new TimeOnly(10, 0)));
        await PostDueBedDaysAsync(stay.Id);
        await DischargeStays.InitiateAndClearAsync(server, nurse, stay.Id);
        var death = await doctor.PostAsync<DeathRecordDto>("/api/v1/mrd/deaths",
            BirthsAndDeathsTests.Certificate(patient.Id, DateTimeOffset.UtcNow.AddHours(-2)) with { AdmissionId = stay.Id });
        await DeathCertificateConfirmationTests.ConfirmAsync(server, death);
        var body = await nurse.PostAsync<BodyDto>("/api/v1/mortuary/bodies", new ReceiveBodyRequest(
            BodySource.InHospitalDeath, patient.Id, null, true, null, null, null, "Ward 2 attender", false, null, null, null, null, slot));
        var path = $"/api/v1/mortuary/bodies/{body.Id}/release";

        var check = await nurse.GetAsync<ReleaseCheckDto>(path.Replace("/release", "/release-check"));
        (check.BillStatus, check.DuesApproved).ShouldBe((BodyBillStatus.DuesApproved, true));
        check.DuesAmount.ShouldNotBeNull().ShouldBeGreaterThan(0m);

        var released = await nurse.PostAsync<BodyDto>(path, new ReleaseBodyRequest(
            ReleaseTo.Relatives, "Ramesh Kumar", "Brother", "Aadhaar XXXX-7713", null, true, null, body.Version, null,
            new BodyTagReading(body.Number, patient.Uhid, null, null)));
        (released.Status, released.BillStatus, released.DuesAmount).ShouldBe((BodyStatus.Released, BodyBillStatus.DuesApproved, check.DuesAmount));

        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var id = body.Id.ToString();
        (await db.Set<AuditEvent>().AsNoTracking().SingleAsync(e => e.EntityId == id && e.Action == "mortuary.body_released", Ct)).Severity
            .ShouldBe(AuditSeverity.Info);
        (await QueuedDuesAlertsAsync(db, body.Number)).ShouldBeEmpty();
    }

    private async Task PostDueBedDaysAsync(Guid admissionId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<InpatientChargeService>().PostDueBedDaysAsync(admissionId, null, Ct);
    }

    private static async Task<List<SupportAlert>> QueuedDuesAlertsAsync(HospitalDbContext db, string bodyNumber) =>
        (await db.Set<OutboxMessage>().AsNoTracking().Where(m => m.Type == SupportAlertOutboxHandler.MessageType).ToListAsync(Ct))
            .Select(m => m.Read<SupportAlert>()).Where(a => a.Title.Contains(bodyNumber, StringComparison.Ordinal)).ToList();

    private static async Task<Guid> SlotAsync(ApiClient admin)
    {
        var code = "K" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        return (await admin.PutAsync<List<MortuarySlotDto>>("/api/v1/mortuary/slots", new SaveSlotsRequest([new SlotInput(null, code, "Chamber K", true, null)])))
            .Single(s => s.Code == code).Id;
    }

    private async Task<List<UserNotification>> AlertsAsync(System.Linq.Expressions.Expression<Func<UserNotification, bool>> which)
    {
        for (var waited = TimeSpan.Zero; ; waited += TimeSpan.FromSeconds(1))
        {
            await using (var scope = server.Services.CreateAsyncScope())
            {
                var alerts = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<UserNotification>().AsNoTracking().Where(which).ToListAsync(Ct);
                if (alerts.Count > 0 || waited >= TimeSpan.FromMinutes(1))
                {
                    return alerts;
                }
            }

            await Task.Delay(TimeSpan.FromSeconds(1), Ct);
        }
    }
}
