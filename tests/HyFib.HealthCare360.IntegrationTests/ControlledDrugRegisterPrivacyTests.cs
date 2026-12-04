using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.Encounters;
using HyFib.HealthCare360.Modules.Clinical.Features.Prescriptions;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.SharedKernel;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The controlled-drug register names a patient only to a user who may open their chart (C-4, review of 2 December 2026): a
/// restricted (VIP) record, or one in a sensitive category the reader does not hold, is listed by initials and without its
/// UHID, with the medicine, prescriber and quantity the register is kept for. Who read the register, and whose lines it
/// listed, is audited.
/// </summary>
public sealed class ControlledDrugRegisterPrivacyTests(HospitalServer server)
{
    private const string Register = "/api/v1/clinical/controlled-drug-register";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_restricted_or_confidential_patients_line_shows_initials_and_no_uhid_and_the_read_is_audited()
    {
        var doctor = await server.SignInAsync(Users.Doctor);
        var mrd = await server.SignInAsync(Users.MrdOfficer);
        var tramadol = (await doctor.GetAsync<List<PrescribableDrug>>("/api/v1/emr/drugs?search=Tramadol")).Single(d => d.Code == "DRG-TRAM50");

        // Tramadol (Schedule H1) signed for three patients; then one record is made restricted and one put in the MTP category.
        var ordinary = await SignAsync(doctor, tramadol);
        var vip = await SignAsync(doctor, tramadol);
        var mtp = await SignAsync(doctor, tramadol);
        await RestrictedRecords.MakeVipAsync(server, vip.PatientId);
        await RestrictedRecords.PutInCategoryAsync(server, mtp.PatientId, SensitiveCategory.Mtp);
        var since = DateTimeOffset.UtcNow.AddSeconds(-5);

        // The doctor (no restricted-record permission, nor the MTP category's) sees the two by initials only.
        var lines = await LinesAsync(doctor);
        Line(lines, ordinary).PatientName.ShouldBe(ordinary.FullName);
        Line(lines, ordinary).Uhid.ShouldBe(ordinary.Uhid);
        foreach (var hidden in new[] { vip, mtp })
        {
            var line = Line(lines, hidden);
            (line.Uhid, line.PatientName).ShouldBe((null, PatientNames.Restricted(hidden.FullName)));
            (line.DrugName, line.Schedule, line.Quantity).ShouldBe((tramadol.Name, "H1", 6m), "the register keeps the medicine");
        }

        // The MRD officer holds every sensitive category but may not open restricted records: only the VIP's line is hidden.
        var mrdLines = await LinesAsync(mrd);
        Line(mrdLines, mtp).Uhid.ShouldBe(mtp.Uhid);
        Line(mrdLines, vip).Uhid.ShouldBeNull();

        // Each read is PHI access, naming whom it listed.
        var audits = await RestrictedRecords.AuditAsync(server, "clinical.controlled_register.viewed", since);
        audits.Count.ShouldBeGreaterThanOrEqualTo(2);
        audits.ShouldContain(a => a.UserName == Users.Doctor && a.Details!.Contains(ordinary.PatientId.ToString()) && a.Details.Contains(vip.PatientId.ToString()));
    }

    // ------------------------------------------------------------------ steps

    private sealed record Signed(Guid PatientId, string Uhid, string FullName, string PrescriptionNumber);

    /// <summary>A new patient seen in the OP: six capsules of tramadol, Schedule H1, signed (the register's line).</summary>
    private async Task<Signed> SignAsync(ApiClient doctor, PrescribableDrug tramadol)
    {
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        var encounter = await doctor.PostAsync<EncounterDetail>("/api/v1/emr/encounters", new StartEncounterRequest(
            patient.Id, null, null, EncounterType.OutPatient, null, null, null, "Low back pain"));
        var draft = await doctor.PostAsync<PrescriptionDto>("/api/v1/clinical/prescriptions", new CreatePrescriptionRequest(
            patient.Id, encounter.Id, VisitId: null, AdmissionId: null, IsInpatient: false, PractitionerId: null, Notes: null, Advice: null, RefillsAllowed: 0,
            [
                new PrescriptionItemRequest(tramadol.Id, tramadol.Name, tramadol.GenericName, tramadol.Strength, tramadol.DosageForm, "Oral", "1 cap", DoseFrequency.BD,
                    CustomFrequency: null, DosesPerDay: null, 3, Quantity: 6, Instructions: null, tramadol.IsControlled, tramadol.ControlledSchedule),
            ]));
        var signed = (await doctor.PostAsync<SignPrescriptionResult>($"/api/v1/clinical/prescriptions/{draft.Id}/sign",
            new SignPrescriptionRequest("Reviewed: needed for this patient now.", AcknowledgeWarnings: true, ConfirmControlledDrugs: true, draft.Version))).Prescription;
        return new Signed(patient.Id, patient.Uhid, await RestrictedRecords.FullNameAsync(server, patient.Id), signed.PrescriptionNumber);
    }

    private static async Task<List<ControlledDrugRegisterDto>> LinesAsync(ApiClient reader) =>
        [.. (await reader.GetAsync<PagedResult<ControlledDrugRegisterDto>>($"{Register}?pageSize=200")).Items];

    private static ControlledDrugRegisterDto Line(List<ControlledDrugRegisterDto> lines, Signed signed) =>
        lines.Single(l => l.PrescriptionNumber == signed.PrescriptionNumber);
}
