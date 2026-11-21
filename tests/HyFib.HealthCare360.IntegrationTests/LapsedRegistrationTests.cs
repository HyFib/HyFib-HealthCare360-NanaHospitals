using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Domain.Safety;
using HyFib.HealthCare360.Modules.Clinical.Features.Prescriptions;
using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Features.Credentials;
using HyFib.HealthCare360.Modules.HR.Features.Employees;
using HyFib.HealthCare360.Modules.HR.Features.Rostering;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Features.Admissions;
using HyFib.HealthCare360.Modules.Inpatient.Features.Mar;
using HyFib.HealthCare360.Modules.Inpatient.Features.Masters;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Queue;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Refills;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A lapsed Tamil Nadu Medical Council (TNMC) or Tamil Nadu Nurses and Midwives Council (TNNMC) registration, as HR records
/// it, stops the clinician's work until someone gives the reason for going ahead, which is audited at Critical: the
/// doctor's e-prescription is not signed, no ward order is written in their name (a nurse's telephone order included), and
/// nobody is rostered on a day theirs has lapsed. A renewal recorded in HR lifts it, and no registration recorded blocks
/// nothing (HR goes live after the doctors).
/// </summary>
public sealed class LapsedRegistrationTests(HospitalServer server)
{
    private const string Prescriptions = "/api/v1/clinical/prescriptions";

    private static readonly TimeSpan India = TimeSpan.FromHours(5.5);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateOnly Today => DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(India).DateTime);

    [Fact]
    public async Task A_doctor_whose_registration_has_lapsed_signs_a_prescription_only_with_a_clinical_reason_audited_at_critical()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var hr = await server.SignInAsync(HospitalServer.Users.HrManager);
        var practitionerId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var patient = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var employeeId = await EmployeeOfAsync(hr, practitionerId);

        // HR records no registration of the doctor's yet: nothing is blocked for want of one.
        var first = await DraftAsync(doctor, patient.Id);
        (await doctor.PostAsync<SafetyCheckResponse>($"{Prescriptions}/{first.Id}/check")).Alerts.ShouldNotContain(a => a.Kind == SafetyAlertKind.Registration);

        // HR records the doctor's TNMC registration, which expired 37 days ago, and no renewal.
        var expired = Today.AddDays(-37);
        var number = Number("TNMC");
        List<Guid> recorded = [await CredentialAsync(hr, employeeId, Registration(CredentialType.MedicalCouncilRegistration, number, expired))];
        try
        {
            // The check names the registration and when it expired, in a blocking alert over every line, first.
            var check = await doctor.PostAsync<SafetyCheckResponse>($"{Prescriptions}/{first.Id}/check");
            check.IsBlocked.ShouldBeTrue();
            var alert = check.Alerts.First();
            (alert.Kind, alert.Severity, alert.IsBlocking).ShouldBe((SafetyAlertKind.Registration, SafetyAlertSeverity.Major, true));
            alert.Message.ShouldContain($"Tamil Nadu Medical Council registration no. {number} expired on {Words(expired)}");
            alert.ItemIds.ShouldBe(first.Items.Select(i => i.Id), ignoreOrder: true);

            // Signed without a reason it is refused with the alert; too short a reason is refused too.
            using (var refused = await doctor.SendRawAsync(HttpMethod.Post, $"{Prescriptions}/{first.Id}/sign",
                       new SignPrescriptionRequest(OverrideReason: null, AcknowledgeWarnings: true, ConfirmControlledDrugs: false, first.Version)))
            {
                refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await refused.Content.ReadAsStringAsync(Ct));
                var problem = await refused.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct);
                problem.GetProperty("code").GetString().ShouldBe("prescription.safety_block");
                problem.GetProperty("data").EnumerateArray()
                    .ShouldContain(a => a.GetProperty("kind").GetString() == "Registration" && a.GetProperty("isBlocking").GetBoolean());
            }

            using (var tooShort = await doctor.SendRawAsync(HttpMethod.Post, $"{Prescriptions}/{first.Id}/sign",
                       new SignPrescriptionRequest(OverrideReason: "Renewed?", AcknowledgeWarnings: true, ConfirmControlledDrugs: false, first.Version)))
            {
                tooShort.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            }

            // Spaces are no reason: nine spaces and an x do not take it past the block.
            using (var padded = await doctor.SendRawAsync(HttpMethod.Post, $"{Prescriptions}/{first.Id}/sign",
                       new SignPrescriptionRequest(OverrideReason: "         x", AcknowledgeWarnings: true, ConfirmControlledDrugs: false, first.Version)))
            {
                padded.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            }

            // With the clinical reason it is signed, and the override is in the audit trail at Critical, with the alert.
            const string reason = "Renewal receipt from the council seen today; the patient's fever cannot wait";
            var signed = await doctor.PostAsync<SignPrescriptionResult>($"{Prescriptions}/{first.Id}/sign",
                new SignPrescriptionRequest(reason, AcknowledgeWarnings: true, ConfirmControlledDrugs: false, first.Version));
            signed.Prescription.Status.ShouldBe(PrescriptionStatus.Signed);
            signed.Prescription.SafetyOverrideReason.ShouldBe(reason);
            var audit = await AuditAsync("prescription.safety_override", first.Id);
            (audit.Severity, audit.PatientId).ShouldBe((AuditSeverity.Critical, (Guid?)patient.Id));
            audit.Summary.ShouldNotBeNull().ShouldContain(reason);
            audit.Details.ShouldNotBeNull().ShouldContain(number);

            // HR records the renewal as a new credential: the doctor's next prescription is signed with no reason.
            recorded.Add(await CredentialAsync(hr, employeeId, Registration(CredentialType.MedicalCouncilRegistration, number + "-R", Today.AddYears(5))));
            var next = await DraftAsync(doctor, (await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice)).Id);
            (await doctor.PostAsync<SafetyCheckResponse>($"{Prescriptions}/{next.Id}/check")).Alerts.ShouldNotContain(a => a.Kind == SafetyAlertKind.Registration);
            (await doctor.PostAsync<SignPrescriptionResult>($"{Prescriptions}/{next.Id}/sign",
                    new SignPrescriptionRequest(OverrideReason: null, AcknowledgeWarnings: true, ConfirmControlledDrugs: false, next.Version)))
                .Prescription.SafetyOverrideReason.ShouldBeNull();
        }
        finally
        {
            // The doctor prescribes in the other tests: none of these registrations stays on record.
            await RemoveAsync(recorded);
        }
    }

    [Fact]
    public async Task A_telephone_order_a_nurse_writes_for_a_doctor_whose_registration_has_lapsed_needs_a_reason_audited_at_critical()
    {
        var (doctorId, nurse, patientId, admission) = await WardAsync();
        var hr = await server.SignInAsync(HospitalServer.Users.HrManager);
        var employeeId = await EmployeeOfAsync(hr, doctorId);
        var expired = Today.AddDays(-3);
        var number = Number("TNMC");
        List<Guid> recorded = [await CredentialAsync(hr, employeeId, Registration(CredentialType.MedicalCouncilRegistration, number, expired))];
        try
        {
            var orders = $"/api/v1/nursing/admissions/{admission.Id}/medication-orders";
            var paracetamol = new AddMedicationOrderRequest(
                DrugItemId: null, DrugName: "Tab. Paracetamol 500 mg", GenericName: "Paracetamol", Strength: "500 mg", Dose: "1 tablet", Route: "Oral",
                Frequency: "TDS", DurationDays: 3, StartAt: null, Instructions: null, IsControlledDrug: false, OrderedByPractitionerId: doctorId,
                Mode: MedicationOrderMode.Telephone, ReadBack: true);

            // The order form's check finds the ordering doctor's lapsed registration, as the order would.
            var check = await nurse.PostAsync<MedicationSafetyResult>($"{orders}/check", paracetamol);
            check.IsBlocked.ShouldBeTrue();
            var alert = check.Alerts.Single(a => a.Kind == "Registration");
            (alert.Severity, alert.IsBlocking).ShouldBe(("Major", true));
            alert.Message.ShouldContain($"registration no. {number} expired on {Words(expired)}");

            // Written without a reason, it is refused with the alert, and nothing goes on the chart.
            using (var refused = await nurse.SendRawAsync(HttpMethod.Post, orders, paracetamol))
            {
                refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await refused.Content.ReadAsStringAsync(Ct));
                var problem = await refused.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct);
                problem.GetProperty("code").GetString().ShouldBe("medication.safety_block");
                problem.GetProperty("data").EnumerateArray()
                    .ShouldContain(a => a.GetProperty("kind").GetString() == "Registration" && a.GetProperty("isBlocking").GetBoolean());
            }

            (await nurse.GetAsync<List<MedicationOrderDto>>(orders)).ShouldBeEmpty();

            // With the clinical reason it is written for the doctor to countersign, and the override is audited at Critical.
            const string reason = "Fever of 39.4 C at night; the doctor says the renewal is filed, receipt to follow";
            var order = await nurse.PostAsync<MedicationOrderDto>(orders, paracetamol with { OverrideReason = reason });
            (order.Mode, order.OrderedByPractitionerId).ShouldBe((MedicationOrderMode.Telephone, (Guid?)doctorId));
            var audit = await AuditAsync("medication.safety_override", order.Id);
            (audit.Severity, audit.PatientId).ShouldBe((AuditSeverity.Critical, (Guid?)patientId));
            audit.Summary.ShouldNotBeNull().ShouldContain(reason);
            audit.Details.ShouldNotBeNull().ShouldContain(number);
        }
        finally
        {
            await RemoveAsync(recorded);
        }
    }

    [Fact]
    public async Task A_refill_is_in_the_name_of_the_doctor_who_wrote_it_so_a_lapsed_registration_stops_it_in_the_clinic_and_in_the_pharmacy()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var secondDoctor = await server.SignInAsync(HospitalServer.Users.SecondDoctor);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var hr = await server.SignInAsync(HospitalServer.Users.HrManager);
        var practitionerId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var patient = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var employeeId = await EmployeeOfAsync(hr, practitionerId);
        var number = Number("TNMC");
        List<Guid> recorded = [await CredentialAsync(hr, employeeId, Registration(CredentialType.MedicalCouncilRegistration, number, Today.AddDays(-12)))];
        try
        {
            const string reason = "Renewal receipt seen today; the patient's therapy cannot lapse";
            var draft = await DraftAsync(doctor, patient.Id, refills: 1);
            var source = (await doctor.PostAsync<SignPrescriptionResult>($"{Prescriptions}/{draft.Id}/sign",
                new SignPrescriptionRequest(reason, AcknowledgeWarnings: true, ConfirmControlledDrugs: false, draft.Version))).Prescription;

            // Clinical: another doctor cannot override it in the prescriber's name; the prescriber needs a reason, trimmed.
            using (var other = await secondDoctor.SendRawAsync(HttpMethod.Post, $"{Prescriptions}/{source.Id}/refill",
                       new RefillPrescriptionRequest(reason, AcknowledgeWarnings: true, ConfirmControlledDrugs: false)))
            {
                other.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await other.Content.ReadAsStringAsync(Ct));
                (await other.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct)).GetProperty("code").GetString().ShouldBe("prescription.refill_needs_prescriber");
            }

            using (var bare = await doctor.SendRawAsync(HttpMethod.Post, $"{Prescriptions}/{source.Id}/refill",
                       new RefillPrescriptionRequest(OverrideReason: null, AcknowledgeWarnings: true, ConfirmControlledDrugs: false)))
            {
                bare.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
                (await bare.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct)).GetProperty("code").GetString().ShouldBe("prescription.safety_block");
            }

            using (var padded = await doctor.SendRawAsync(HttpMethod.Post, $"{Prescriptions}/{source.Id}/refill",
                       new RefillPrescriptionRequest("         x", AcknowledgeWarnings: true, ConfirmControlledDrugs: false)))
            {
                padded.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            }

            (await doctor.PostAsync<SignPrescriptionResult>($"{Prescriptions}/{source.Id}/refill",
                new RefillPrescriptionRequest(reason, AcknowledgeWarnings: true, ConfirmControlledDrugs: false))).Prescription.SafetyOverrideReason.ShouldBe(reason);

            // Pharmacy: recording the doctor's refill authorisation, and approving the patient's request, are stopped the same way.
            var queue = await pharmacist.GetAsync<PagedResult<QueueListItem>>($"/api/v1/pharmacy/queue?search={source.PrescriptionNumber}");
            var entryId = queue.Items.Single(e => e.PrescriptionNumber == source.PrescriptionNumber).Id;
            var authorise = new AuthorizeRefillsRequest(2, Today.AddDays(60), "Dr. Arun, phone");

            await RefusedAsync(pharmacist, HttpMethod.Post, $"/api/v1/pharmacy/queue/{entryId}/refills", authorise, HttpStatusCode.UnprocessableEntity, "refill.prescriber_registration_lapsed");
            await RefusedAsync(pharmacist, HttpMethod.Post, $"/api/v1/pharmacy/queue/{entryId}/refills", authorise with { OverrideReason = "         x" }, HttpStatusCode.BadRequest);
            using (var authorised = await pharmacist.SendRawAsync(HttpMethod.Post, $"/api/v1/pharmacy/queue/{entryId}/refills", authorise with { OverrideReason = reason }))
            {
                authorised.StatusCode.ShouldBe(HttpStatusCode.NoContent, await authorised.Content.ReadAsStringAsync(Ct));
            }

            var authorisedAudit = await AuditAsync("pharmacy.refill_authorised_lapsed_registration", entryId);
            (authorisedAudit.Severity, authorisedAudit.PatientId).ShouldBe((AuditSeverity.Critical, (Guid?)patient.Id));
            authorisedAudit.Summary.ShouldNotBeNull().ShouldContain(reason);
            authorisedAudit.Details.ShouldNotBeNull().ShouldContain(number);

            await using (var scope = server.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<PharmacyQueueEntry>()
                    .IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                    .Where(e => e.Id == entryId)
                    .ExecuteUpdateAsync(set => set.SetProperty(e => e.Status, QueueEntryStatus.Dispensed), Ct);
            }

            var requested = await pharmacist.PostAsync<RefillRequestCreated>("/api/v1/pharmacy/refills", new CreateRefillRequest(entryId, null, null));
            await RefusedAsync(pharmacist, HttpMethod.Post, $"/api/v1/pharmacy/refills/{requested.Id}/approve", null, HttpStatusCode.UnprocessableEntity, "refill.prescriber_registration_lapsed");
            await RefusedAsync(pharmacist, HttpMethod.Post, $"/api/v1/pharmacy/refills/{requested.Id}/approve", new ApproveRefillRequest("         x"), HttpStatusCode.BadRequest);
            var approvedEntry = (await pharmacist.PostAsync<JsonElement>($"/api/v1/pharmacy/refills/{requested.Id}/approve", new ApproveRefillRequest(reason)))
                .GetProperty("queueEntryId").GetGuid();

            // The refill reaches the dispensing pharmacist marked on the entry and on every line, to acknowledge before dispensing it.
            var refillEntry = await pharmacist.GetAsync<JsonElement>($"/api/v1/pharmacy/queue/{approvedEntry}");
            refillEntry.GetProperty("safetyOverrideReason").GetString().ShouldNotBeNull().ShouldContain("registration lapsed");
            refillEntry.GetProperty("lines").EnumerateArray()
                .ShouldAllBe(l => l.GetProperty("safetyOverride").GetString()!.Contains(reason, StringComparison.Ordinal));
            var approvedAudit = await AuditAsync("pharmacy.refill_approved_lapsed_registration", entryId);
            approvedAudit.Severity.ShouldBe(AuditSeverity.Critical);
            approvedAudit.Summary.ShouldNotBeNull().ShouldContain(reason);

            // Lowering the refills, or ending them, is what a pharmacist does on hearing of a lapse: it needs no reason.
            using (var lowered = await pharmacist.SendRawAsync(HttpMethod.Post, $"/api/v1/pharmacy/queue/{entryId}/refills",
                       new AuthorizeRefillsRequest(2, Today.AddDays(30), "Dr. Arun, phone: shorten the refills")))
            {
                lowered.StatusCode.ShouldBe(HttpStatusCode.NoContent, await lowered.Content.ReadAsStringAsync(Ct));
            }

            // HR records the renewal: the next refill request is approved with no reason.
            recorded.Add(await CredentialAsync(hr, employeeId, Registration(CredentialType.MedicalCouncilRegistration, number + "-R", Today.AddYears(5))));
            var again = await pharmacist.PostAsync<RefillRequestCreated>("/api/v1/pharmacy/refills", new CreateRefillRequest(entryId, null, null));
            await pharmacist.PostAsync<JsonElement>($"/api/v1/pharmacy/refills/{again.Id}/approve");
        }
        finally
        {
            await RemoveAsync(recorded);
        }
    }

    [Fact]
    public async Task A_nurse_whose_registration_has_lapsed_is_rostered_only_with_the_planners_reason_audited_at_critical()
    {
        var hr = await server.SignInAsync(HospitalServer.Users.HrManager);
        var nurse = await hr.PostAsync<EmployeeCreated>("/api/v1/hr/employees/", NewEmployee("Revathi") with { Title = "Ms." });
        var shift = (await hr.GetAsync<List<ShiftDto>>("/api/v1/hr/shifts")).First(s => s.IsActive);

        // Her TNNMC registration expires the day before the duty: still valid that day, lapsed on the day of the duty.
        var date = Today.AddDays(400 + Random.Shared.Next(300));
        var number = Number("TNNMC");
        List<Guid> recorded = [await CredentialAsync(hr, nurse.Id, Registration(CredentialType.NursingCouncil, number, date.AddDays(-1)))];
        RosterAssignmentInput Duty(DateOnly day) => new(nurse.Id, day, shift.Id, false, null);
        var roster = new SaveRosterRequest([Duty(date.AddDays(-1)), Duty(date)], ReplaceExisting: true, AcknowledgeWarnings: true);
        var rosterPath = $"/api/v1/hr/roster?from={date.AddDays(-1):yyyy-MM-dd}&to={date:yyyy-MM-dd}&employeeId={nurse.Id}";
        var copiedPath = $"/api/v1/hr/roster?from={date.AddDays(27):yyyy-MM-dd}&to={date.AddDays(28):yyyy-MM-dd}&employeeId={nurse.Id}";
        try
        {
            // The check finds the day it has lapsed, not the day before, and says the save needs the planner's reason.
            var check = await hr.PostAsync<RosterCheckResult>("/api/v1/hr/roster/check", roster);
            (check.CanSave, check.NeedsOverrideReason).ShouldBe((true, true));
            var lapsed = check.Conflicts.ShouldHaveSingleItem();
            (lapsed.Date, lapsed.Kind, lapsed.Severity).ShouldBe((date, RosterConflictKind.RegistrationLapsed, ConflictSeverity.Override));
            lapsed.Message.ShouldContain($"Tamil Nadu Nurses and Midwives Council registration no. {number} expired on {Words(date.AddDays(-1))}");

            // Saved without a reason it is refused, and nothing is rostered; too short a reason is refused too.
            using (var refused = await hr.SendRawAsync(HttpMethod.Put, "/api/v1/hr/roster", roster))
            {
                refused.StatusCode.ShouldBe(HttpStatusCode.Conflict, await refused.Content.ReadAsStringAsync(Ct));
                var problem = await refused.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct);
                problem.GetProperty("code").GetString().ShouldBe("roster.registration_lapsed");
                problem.GetProperty("data").EnumerateArray().ShouldContain(c => c.GetProperty("kind").GetString() == "RegistrationLapsed");
            }

            (await hr.GetAsync<List<RosterEntryDto>>(rosterPath)).ShouldBeEmpty();
            using (var tooShort = await hr.SendRawAsync(HttpMethod.Put, "/api/v1/hr/roster", roster with { OverrideReason = "Renewed?" }))
            {
                tooShort.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            }

            // With the planner's reason both duties are saved, and the override is in the audit trail at Critical.
            const string reason = "Only ICU-trained nurse for the night; renewal receipt seen by the nursing superintendent";
            (await hr.PutAsync<RosterSaveResult>("/api/v1/hr/roster", roster with { OverrideReason = reason })).Saved.ShouldBe(2);
            (await hr.GetAsync<List<RosterEntryDto>>(rosterPath)).Count.ShouldBe(2);
            var audit = await AuditAsync("roster.registration_override", nurse.Id);
            audit.Severity.ShouldBe(AuditSeverity.Critical);
            audit.Summary.ShouldNotBeNull().ShouldContain(reason);
            audit.Details.ShouldNotBeNull().ShouldContain(number);

            // A week copied is checked as a save is: the copy to the week four weeks on is refused without a reason, and made with one.
            var copy = new CopyRosterWeekRequest(date.AddDays(-1), date.AddDays(27), DepartmentId: null, AcknowledgeWarnings: true);
            using (var copyRefused = await hr.SendRawAsync(HttpMethod.Post, "/api/v1/hr/roster/copy-week", copy))
            {
                copyRefused.StatusCode.ShouldBe(HttpStatusCode.Conflict, await copyRefused.Content.ReadAsStringAsync(Ct));
                (await copyRefused.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct)).GetProperty("code").GetString().ShouldBe("roster.registration_lapsed");
            }

            (await hr.GetAsync<List<RosterEntryDto>>(copiedPath)).ShouldBeEmpty();
            (await hr.PostAsync<RosterSaveResult>("/api/v1/hr/roster/copy-week", copy with { OverrideReason = reason })).Saved.ShouldBeGreaterThanOrEqualTo(2);
            (await hr.GetAsync<List<RosterEntryDto>>(copiedPath)).Count.ShouldBe(2);
        }
        finally
        {
            // Other tests roster the first active employee on a far-off day: she is left with no registration and no duty.
            await RemoveAsync(recorded);
            foreach (var left in (await hr.GetAsync<List<RosterEntryDto>>(rosterPath)).Concat(await hr.GetAsync<List<RosterEntryDto>>(copiedPath)))
            {
                using var removed = await hr.SendRawAsync(HttpMethod.Delete, $"/api/v1/hr/roster/{left.Id}");
            }
        }
    }

    // ------------------------------------------------------------------ steps

    /// <summary>A draft e-prescription of paracetamol from the drug master, by the signed-in doctor, for the patient.</summary>
    [Fact]
    public async Task Every_way_HR_lifts_a_lapse_is_audited_at_warning_and_a_renewal_after_a_gap_is_not_an_edit()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var hr = await server.SignInAsync(HospitalServer.Users.HrManager);
        var practitionerId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var employeeId = await EmployeeOfAsync(hr, practitionerId);
        var number = Number("TNMC");
        List<Guid> recorded = [];
        try
        {
            // Edited: an expired registration's expiry corrected to a later date (its issue date kept: moving that past the old
            // expiry would be a renewal, recorded as a new credential) lifts the lapse, audited at Warning, naming the action.
            var expired = Registration(CredentialType.MedicalCouncilRegistration, number, Today.AddDays(-37));
            var edited = await CredentialAsync(hr, employeeId, expired);
            recorded.Add(edited);
            var version = await VersionAsync(hr, employeeId, edited);
            var corrected = Registration(CredentialType.MedicalCouncilRegistration, number, Today.AddYears(5)) with { IssuedOn = expired.IssuedOn, Version = version };
            await hr.PutAsync($"/api/v1/hr/credentials/{edited}", corrected);
            var editedAudit = await AuditAsync("credential.registration_lapse_lifted", edited);
            editedAudit.Severity.ShouldBe(AuditSeverity.Warning);
            editedAudit.Summary.ShouldNotBeNull().ShouldContain("was edited");
            editedAudit.Summary.ShouldContain(number);

            // Removed: the only registration on record, expired, is deleted.
            await RemoveAsync(recorded);
            recorded.Clear();
            var removed = await CredentialAsync(hr, employeeId, Registration(CredentialType.MedicalCouncilRegistration, number + "-B", Today.AddDays(-20)));
            using (var deleted = await hr.SendRawAsync(HttpMethod.Delete, $"/api/v1/hr/credentials/{removed}"))
            {
                deleted.StatusCode.ShouldBe(HttpStatusCode.NoContent, await deleted.Content.ReadAsStringAsync(Ct));
            }

            var removedAudit = await AuditAsync("credential.registration_removed", removed);
            removedAudit.Severity.ShouldBe(AuditSeverity.Warning);
            removedAudit.Summary.ShouldNotBeNull().ShouldContain("was removed");

            // Added: a valid registration recorded beside an expired one lifts the lapse.
            var lapsed = await CredentialAsync(hr, employeeId, Registration(CredentialType.MedicalCouncilRegistration, number + "-C", Today.AddDays(-10)));
            recorded.Add(lapsed);

            // A renewal after the gap is a new credential: editing the expired one to start after its old expiry is refused.
            await RefusedAsync(hr, HttpMethod.Put, $"/api/v1/hr/credentials/{lapsed}",
                Registration(CredentialType.MedicalCouncilRegistration, number + "-C", Today.AddYears(5)) with
                {
                    IssuedOn = Today.AddDays(-5),
                    Version = await VersionAsync(hr, employeeId, lapsed),
                },
                HttpStatusCode.UnprocessableEntity, "credential.renewal_as_new");

            var added = await CredentialAsync(hr, employeeId, Registration(CredentialType.MedicalCouncilRegistration, number + "-D", Today.AddYears(5)));
            recorded.Add(added);
            var addedAudit = await AuditAsync("credential.registration_lapse_lifted", added);
            addedAudit.Severity.ShouldBe(AuditSeverity.Warning);
            addedAudit.Summary.ShouldNotBeNull().ShouldContain("was added");
        }
        finally
        {
            await RemoveAsync(recorded);
        }
    }

    private static async Task<uint> VersionAsync(ApiClient hr, Guid employeeId, Guid credentialId) =>
        (await hr.GetAsync<JsonElement>($"/api/v1/hr/employees/{employeeId}/credentials")).EnumerateArray()
        .Single(c => c.GetProperty("id").GetGuid() == credentialId).GetProperty("version").GetUInt32();

    private static async Task<PrescriptionDto> DraftAsync(ApiClient doctor, Guid patientId, int refills = 0)
    {
        var paracetamol = (await doctor.GetAsync<List<PrescribableDrug>>("/api/v1/emr/drugs?search=Paracetamol")).First(d => !d.IsControlled);
        return await doctor.PostAsync<PrescriptionDto>(Prescriptions, new CreatePrescriptionRequest(
            patientId, EncounterId: null, VisitId: null, AdmissionId: null, IsInpatient: false, PractitionerId: null, Notes: null, Advice: null,
            RefillsAllowed: refills,
            [
                new PrescriptionItemRequest(
                    paracetamol.Id, paracetamol.Name, paracetamol.GenericName, paracetamol.Strength, paracetamol.DosageForm, Route: "Oral", Dose: "1 tablet",
                    DoseFrequency.TDS, CustomFrequency: null, DosesPerDay: null, 3, Quantity: null, Instructions: "After food", false, null),
            ]));
    }

    /// <summary>A new patient admitted under the doctor to a bed of the semi-private ward, with the ward's nurse.</summary>
    private async Task<(Guid DoctorId, ApiClient Nurse, Guid PatientId, AdmissionCreated Admission)> WardAsync()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var patient = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var ward = (await frontOffice.GetAsync<List<WardDto>>("/api/v1/inpatient/wards")).Single(w => w.Code == "SPW");
        var doctorId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var bed = await TestBeds.AddAsync(server, ward.Id);
        var admission = await frontOffice.PostAsync<AdmissionCreated>("/api/v1/inpatient/admissions", new AdmitPatientRequest(
            PatientId: patient.Id, BedId: bed.BedId, Type: AdmissionType.Emergency, Source: AdmissionSource.Direct, SourceVisitId: null,
            DepartmentId: null, AdmittingPractitionerId: doctorId, ConsultantPractitionerId: doctorId,
            ProvisionalDiagnosis: "Enteric fever", ReferredBy: null, PayerType: PayerType.Self, PayerId: null, PolicyNumber: null,
            IsMlc: false, MlcNumber: null, ExpectedDischargeDate: null, AttendantName: null, AttendantRelation: null, AttendantPhone: null,
            AdmittedAt: null, Notes: null));
        return (doctorId, nurse, patient.Id, admission);
    }

    /// <summary>The employee record that links the practitioner: the one HR has, or one HR adds for them now.</summary>
    private async Task<Guid> EmployeeOfAsync(ApiClient hr, Guid practitionerId)
    {
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var linked = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Employee>()
                .IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                .Where(e => e.PractitionerId == practitionerId)
                .Select(e => (Guid?)e.Id)
                .FirstOrDefaultAsync(Ct);
            if (linked is { } employeeId)
            {
                return employeeId;
            }
        }

        return (await hr.PostAsync<EmployeeCreated>("/api/v1/hr/employees/", NewEmployee("Arun") with { Title = "Dr.", PractitionerId = practitionerId })).Id;
    }

    private static async Task<Guid> CredentialAsync(ApiClient hr, Guid employeeId, SaveCredentialRequest credential) =>
        (await hr.PostAsync<JsonElement>($"/api/v1/hr/employees/{employeeId}/credentials", credential)).GetProperty("id").GetGuid();

    /// <summary>A council registration, issued five years before it expires on <paramref name="expiresOn"/>.</summary>
    private static SaveCredentialRequest Registration(CredentialType type, string number, DateOnly expiresOn) => new(
        type, type == CredentialType.NursingCouncil ? "Tamil Nadu Nurses and Midwives Council" : "Tamil Nadu Medical Council", number,
        IssuingAuthority: null, IssuedOn: expiresOn.AddYears(-5), ExpiresOn: expiresOn, FileId: null, Notes: null, Version: null);

    /// <summary>The request is refused with the status (and the error code, when one is named).</summary>
    private static async Task RefusedAsync(ApiClient client, HttpMethod method, string path, object? body, HttpStatusCode status, string? code = null)
    {
        using var response = await client.SendRawAsync(method, path, body);
        response.StatusCode.ShouldBe(status, await response.Content.ReadAsStringAsync(Ct));
        if (code is not null)
        {
            (await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct)).GetProperty("code").GetString().ShouldBe(code);
        }
    }

    /// <summary>Takes the credentials off the record, as HR's delete does.</summary>
    private async Task RemoveAsync(IReadOnlyCollection<Guid> credentialIds)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        db.RemoveRange(await db.Set<Credential>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(c => credentialIds.Contains(c.Id))
            .ToListAsync(CancellationToken.None));
        await db.SaveChangesAsync(CancellationToken.None);
    }

    private async Task<AuditEvent> AuditAsync(string action, Guid entityId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .SingleAsync(a => a.Action == action && a.EntityId == entityId.ToString(), Ct);
    }

    private static SaveEmployeeRequest NewEmployee(string firstName) => new(
        null, firstName, null, "Reg" + Letters(6), Gender.Female, new DateOnly(1990, 5, 14), null, null, null, null, null, null, null,
        EmploymentType.Permanent, EmployeeStatus.Active, new DateOnly(2025, 12, 1), null, null, null, null, null, null, null,
        IsAttendanceExempt: true, SalaryPaymentMode.Cash, null, null, null, null, null, null, null, null);

    private static string Number(string council) => $"{council}-{Random.Shared.Next(100_000, 1_000_000).ToString(CultureInfo.InvariantCulture)}";

    private static string Words(DateOnly day) => day.ToString("dd MMM yyyy", CultureInfo.InvariantCulture);

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));
}
