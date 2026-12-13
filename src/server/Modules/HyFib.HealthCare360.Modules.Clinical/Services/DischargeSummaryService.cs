using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Domain.Emergency;
using HyFib.HealthCare360.Modules.Clinical.Features.DischargeSummaries;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Platform.Settings;

namespace HyFib.HealthCare360.Modules.Clinical.Services;

/// <summary>
/// Discharge summaries keyed by admission (EHR-01, PP-02): draft, sign, amend with reason, prefill from the structured
/// record, and print with letterhead. Signing closes the MRD "missing discharge summary" deficiency of the chart.
/// </summary>
public sealed class DischargeSummaryService(
    HospitalDbContext db,
    ClinicalAccess access,
    IAdmissionDirectory admissions,
    ICurrentUser currentUser,
    PatientContactAccess contacts,
    ISettingsService settings,
    IStayCareTeams careTeams,
    IStayDetailsSource stays,
    IStayOperationsSource operations,
    IStayCoverSource covers,
    TimeProvider time)
{
    public async Task<Result<DischargeSummaryDto>> SaveDraftAsync(Guid admissionId, SaveDischargeSummaryRequest request, CancellationToken ct)
    {
        var allowed = await access.EnsureCanRecordAsync(request.PatientId, ct);
        if (allowed.IsFailure)
        {
            return allowed.Error!;
        }

        // The stay and the encounter a summary is written on are the patient's own: one written on another patient's stay
        // would read that stay's record into it (the prefill) and stand for that stay at its discharge.
        if (await OwnershipRefusalAsync(admissionId, request.PatientId, request.EncounterId, ct) is { } notTheirs)
        {
            return notTheirs;
        }

        var recorded = await Summaries().Where(s => s.AdmissionId == admissionId).Select(s => s.DiagnosisCodes)
            .FirstOrDefaultAsync(ct);
        var codes = await CheckCodesAsync(request.DiagnosisCodes, recorded, ct);
        if (codes.IsFailure)
        {
            return codes.Error!;
        }

        var summary = await Summaries().Include(s => s.Amendments).FirstOrDefaultAsync(s => s.AdmissionId == admissionId, ct);
        if (summary is null)
        {
            if (currentUser.FacilityId is not { } facilityId)
            {
                return Error.Rule("facility.required", "Select a facility first.");
            }

            summary = new DischargeSummary { FacilityId = facilityId, AdmissionId = admissionId, PatientId = request.PatientId };
            db.Add(summary);
        }
        else
        {
            if (summary.PatientId != request.PatientId)
            {
                return Error.Rule("discharge_summary.patient_mismatch", "This admission belongs to a different patient.");
            }

            if (request.Version is not { } version)
            {
                return Error.Field("version", "Send the version of the draft you edited.");
            }

            db.SetExpectedVersion(summary, version);
        }

        var updated = summary.Update(request.ToContent());
        if (updated.IsFailure)
        {
            return updated.Error!;
        }

        summary.EncounterId = request.EncounterId ?? summary.EncounterId;
        summary.PractitionerId = request.PractitionerId ?? summary.PractitionerId ?? currentUser.PractitionerId;
        summary.AdmittedAt = request.AdmittedAt ?? summary.AdmittedAt;
        summary.DischargedAt = request.DischargedAt ?? summary.DischargedAt;
        await db.SaveChangesAsync(ct);
        return await ToDtoAsync(summary, ct);
    }

    /// <summary>
    /// Signs the summary as the signed-in doctor. Only the stay's consultant or a doctor on its care team signs it, and as
    /// themselves: never in the consultant's name from an account that is not theirs (maker-checker, slice 15), unless the
    /// hospital lets any doctor sign (<see cref="ClinicalSignOff.DischargeSummaryCareTeamSetting"/> off, which a second
    /// administrator approves).
    /// </summary>
    public Task<Result<DischargeSummaryDto>> SignAsync(Guid id, uint version, CancellationToken ct) =>
        ChangeAsync(id, version, async summary => await CareTeamRefusalAsync(summary, amending: false, ct) is { } refused
            ? refused
            : await SignedAsync(summary, summary.Sign(currentUser.UserId, currentUser.PractitionerId, time.GetUtcNow()), ct), ct);

    /// <summary>
    /// Why the signed-in user may not sign, or amend, <paramref name="summary"/>; null when they may. Only the stay's
    /// consultant or a doctor on its care team signs or amends it, as themselves (maker-checker, slice 15), unless the
    /// hospital lets any doctor (<see cref="ClinicalSignOff.DischargeSummaryCareTeamSetting"/> off, which a second
    /// administrator approves). An amendment answers for the stay as the signature does: the summary goes to the patient, the
    /// portal and other providers over the signer's name, with the amending doctor named on it.
    /// </summary>
    private async Task<Error?> CareTeamRefusalAsync(DischargeSummary summary, bool amending, CancellationToken ct)
    {
        if (await settings.GetAsync<bool?>(ClinicalSignOff.DischargeSummaryCareTeamSetting, summary.FacilityId, ct) == false)
        {
            return null;
        }

        if (currentUser.PractitionerId is not { } doctor)
        {
            return Error.Forbidden("discharge_summary.doctor_required",
                $"A discharge summary is {(amending ? "amended" : "signed")} by a doctor as themselves: your account is not linked to a doctor in the practitioner list.");
        }

        var team = await careTeams.OfAdmissionAsync(summary.AdmissionId, ct);
        if (ClinicalSignOff.MaySignDischargeSummary(doctor, team))
        {
            return null;
        }

        var consultant = team?.ConsultantId is { } c ? (await PrintQueries.PractitionerNamesAsync(db, [c], ct)).GetValueOrDefault(c) : null;
        return Error.Forbidden("discharge_summary.not_care_team",
            $"Only the stay's consultant{(consultant is null ? string.Empty : $" ({consultant})")} or a doctor on its care team {(amending ? "amends" : "signs")} its discharge summary.");
    }

    private async Task<Result> SignedAsync(DischargeSummary summary, Result signed, CancellationToken ct)
    {
        if (signed.IsSuccess)
        {
            await ResolveChartDeficiencyAsync(summary.AdmissionId, ct);
        }

        return signed;
    }

    /// <summary>
    /// Amends the signed summary with a reason, the text as it was kept in its history; by the stay's consultant or a doctor
    /// on its care team, as for signing (<see cref="CareTeamRefusalAsync"/>). The print names the doctor who amended it.
    /// </summary>
    public async Task<Result<DischargeSummaryDto>> AmendAsync(Guid id, AmendDischargeSummaryRequest request, CancellationToken ct)
    {
        var recorded = await Summaries().Where(s => s.Id == id).Select(s => s.DiagnosisCodes).FirstOrDefaultAsync(ct);
        var codes = await CheckCodesAsync(request.DiagnosisCodes, recorded, ct);
        if (codes.IsFailure)
        {
            return codes.Error!;
        }

        return await ChangeAsync(id, request.Version, async summary => await CareTeamRefusalAsync(summary, amending: true, ct) is { } refused
            ? refused
            : summary.Amend(request.ToContent(), request.Reason, currentUser.UserId, time.GetUtcNow()), ct);
    }

    /// <summary>
    /// Suggested content from diagnoses, orders, prescriptions and the latest encounter of the admission, which must be the
    /// stay of <paramref name="patientId"/>: the patient whose chart the caller opened is the only one whose stay is read,
    /// and only that patient's records of it are.
    /// </summary>
    public async Task<Result<DischargeSummaryPrefill>> PrefillAsync(Guid admissionId, Guid patientId, CancellationToken ct)
    {
        if (await OwnershipRefusalAsync(admissionId, patientId, null, ct) is { } notTheirs)
        {
            return notTheirs;
        }

        var encounters = await db.Set<Encounter>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(e => e.AdmissionId == admissionId && e.PatientId == patientId)
            .OrderBy(e => e.StartedAt)
            .ToListAsync(ct);
        var encounterIds = encounters.Select(e => (Guid?)e.Id).ToList();
        var diagnoses = await db.Set<Diagnosis>().AsNoTracking()
            .Where(d => d.PatientId == patientId && encounterIds.Contains(d.EncounterId) && d.Type != DiagnosisType.Differential)
            .OrderByDescending(d => d.IsPrimary).ThenByDescending(d => d.Type == DiagnosisType.Final)
            .ToListAsync(ct);
        var orderLines = await (
                from o in db.Set<ClinicalOrder>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                from i in o.Items
                where o.AdmissionId == admissionId && o.PatientId == patientId && i.Status != OrderItemStatus.Cancelled
                select new { i.ServiceName, i.Category, i.Status })
            .ToListAsync(ct);
        var medicines = await (
                from p in db.Set<Prescription>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                from i in p.Items
                where p.AdmissionId == admissionId && p.PatientId == patientId && p.Status == PrescriptionStatus.Signed
                orderby p.SignedAt descending, i.Sequence
                select new { i.DrugName, i.Strength, i.Dose, i.Frequency, i.CustomFrequency, i.DurationDays })
            .ToListAsync(ct);
        var last = encounters.LastOrDefault();

        var procedures = orderLines.Where(l => l.Category is ServiceCategory.Procedure or ServiceCategory.Surgery).Select(l => l.ServiceName).Distinct().ToList();
        var investigations = orderLines.Where(l => l.Category is ServiceCategory.Laboratory or ServiceCategory.Radiology or ServiceCategory.Cardiology)
            .Select(l => l.Status == OrderItemStatus.Completed ? l.ServiceName : $"{l.ServiceName} (pending)").Distinct().ToList();
        var medicineLines = medicines
            .Select(m => $"{m.DrugName} {m.Strength} — {m.Dose} {(m.Frequency == DoseFrequency.Custom ? m.CustomFrequency : m.Frequency.ToString())} x {m.DurationDays} days".Replace("  ", " ", StringComparison.Ordinal))
            .Distinct()
            .ToList();

        return new DischargeSummaryPrefill(
            diagnoses.Count == 0 ? null : string.Join(Environment.NewLine, diagnoses.Select(d => d.IcdCode is null ? d.Title : $"{d.Title} ({d.IcdCode})").Distinct()),
            diagnoses.Where(d => d.IcdCode is not null).Select(d => d.IcdCode!).Distinct().ToList(),
            encounters.FirstOrDefault()?.ChiefComplaint,
            procedures.Count == 0 ? null : string.Join(Environment.NewLine, procedures),
            investigations.Count == 0 ? null : string.Join(Environment.NewLine, investigations),
            medicineLines.Count == 0 ? null : string.Join(Environment.NewLine, medicineLines),
            last?.FollowUpDate,
            last?.FollowUpAdvice);
    }

    /// <summary>
    /// Why <paramref name="admissionId"/>, or <paramref name="encounterId"/> when one is named, is another patient's (a
    /// field error, naming neither the other patient nor their stay); null when both are the patient's own
    /// (<see cref="ClinicalStays.OtherPatientsEpisodeAsync"/>): in any facility, and of a stay that has ended too, as a
    /// summary is often written after the discharge.
    /// </summary>
    private Task<Error?> OwnershipRefusalAsync(Guid admissionId, Guid patientId, Guid? encounterId, CancellationToken ct) =>
        ClinicalStays.OtherPatientsEpisodeAsync(db, admissions, patientId, admissionId, encounterId, null, ct);

    public async Task<Result<DischargeSummaryPrint>> PrintAsync(Guid id, CancellationToken ct)
    {
        var summary = await Summaries().AsNoTracking().Include(s => s.Amendments).FirstOrDefaultAsync(s => s.Id == id, ct);
        if (summary is null)
        {
            return Error.NotFound(nameof(DischargeSummary), id);
        }

        var patients = await PatientQueries.SummariesAsync(db, [summary.PatientId], time.Today(), await contacts.FullAsync(ct), ct);
        var consultantId = summary.SignedByPractitionerId ?? summary.PractitionerId;
        var stay = await stays.FindAsync(summary.AdmissionId, summary.DischargedAt, ct);
        return new DischargeSummaryPrint(
            await ToDtoAsync(summary, ct),
            patients[summary.PatientId],
            await PrintQueries.LetterheadAsync(db, summary.FacilityId, ct),
            consultantId is { } c ? await PrintQueries.PrescriberAsync(db, c, ct) : null)
        {
            Stay = stay,
            Cover = await covers.FindAsync(summary.AdmissionId, ct),
            Operations = await operations.CompletedAsync(summary.AdmissionId, ct),
            Coding = await CodingAsync(summary.PatientId, summary.AdmissionId, ct),
            Mlc = stay is { IsMlc: true, MlcNumber: { Length: > 0 } number } ? await MlcAsync(summary.PatientId, number, ct) : null,
            Death = await DeathAsync(summary.PatientId, summary.AdmissionId, ct),
        };
    }

    /// <summary>
    /// The stay's coding as the claim will carry it: the newest the MRD verified (<see cref="VerifiedCodingSource"/> takes
    /// the same), else the newest there is, with its status; in any facility, of the summary's patient.
    /// </summary>
    private async Task<DischargeSummaryCoding?> CodingAsync(Guid patientId, Guid admissionId, CancellationToken ct)
    {
        var coding = await db.Set<EncounterCoding>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Include(c => c.Entries)
            .Where(c => c.PatientId == patientId && c.AdmissionId == admissionId)
            .OrderByDescending(c => c.Status == CodingStatus.Verified)
            .ThenByDescending(c => c.VerifiedAt)
            .ThenByDescending(c => c.CreatedAt)
            .FirstOrDefaultAsync(ct);
        if (coding is null)
        {
            return null;
        }

        var lines = coding.Entries.OrderByDescending(e => e.IsPrimary).ThenBy(e => e.Sequence)
            .Select(e => new CodingLine(e.Kind, e.Code, e.Title, e.IsPrimary))
            .ToList();
        return new DischargeSummaryCoding(
            coding.Status,
            coding.VerifiedAt,
            [.. lines.Where(l => l.Kind == CodingEntryKind.Diagnosis)],
            [.. lines.Where(l => l.Kind == CodingEntryKind.Procedure)]);
    }

    /// <summary>The medico-legal record the stay's MLC number names, of the summary's patient, in any facility.</summary>
    private async Task<DischargeSummaryMlc?> MlcAsync(Guid patientId, string number, CancellationToken ct)
    {
        var record = await db.Set<MlcRecord>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(m => m.PatientId == patientId && m.Number == number.Trim())
            .OrderByDescending(m => m.IdentifiedAt)
            .FirstOrDefaultAsync(ct);
        return record is null
            ? null
            : new DischargeSummaryMlc(record.Number, record.Cause, record.IncidentAt, record.SmellOfAlcohol, record.PoliceStation);
    }

    /// <summary>The patient's death in the stay, as certified; one entered in error is not.</summary>
    private async Task<DischargeSummaryDeath?> DeathAsync(Guid patientId, Guid admissionId, CancellationToken ct)
    {
        var death = await db.Set<DeathRecord>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(d => d.PatientId == patientId && d.AdmissionId == admissionId && d.Status != VitalReportStatus.EnteredInError)
            .OrderByDescending(d => d.CertifiedAt)
            .FirstOrDefaultAsync(ct);
        return death is null ? null : new DischargeSummaryDeath(death.DiedAt, [.. death.Causes], death.SerialNumber);
    }

    public IQueryable<DischargeSummary> Summaries() => db.Set<DischargeSummary>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]);

    /// <summary>The summary as the API gives it; its <see cref="DischargeSummary.Amendments"/> must be loaded.</summary>
    public async Task<DischargeSummaryDto> ToDtoAsync(DischargeSummary s, CancellationToken ct)
    {
        var names = await PrintQueries.PractitionerNamesAsync(db, [s.PractitionerId, s.SignedByPractitionerId], ct);
        var latest = s.Amendments.OrderByDescending(a => a.AmendedAt).FirstOrDefault();
        return new DischargeSummaryDto(s.Id, s.AdmissionId, s.PatientId, s.EncounterId, s.PractitionerId,
            s.PractitionerId is { } p ? names.GetValueOrDefault(p) : null, s.AdmittedAt, s.DischargedAt, s.Diagnoses, s.DiagnosisCodes,
            s.PresentingComplaints, s.CourseInHospital, s.Procedures, s.InvestigationsSummary, s.ConditionAtDischarge, s.Medications, s.Advice,
            s.FollowUpDate, s.FollowUpInstructions, s.Status, s.SignedAt, s.SignedByPractitionerId, s.AmendmentReason, s.AmendedAt, s.Amendments.Count,
            s.Version)
        {
            SignedByName = s.SignedByPractitionerId is { } signer ? names.GetValueOrDefault(signer) : null,
            AmendedByName = latest is null ? null : await PrintQueries.UserNameAsync(db, latest.AmendedByUserId, ct),
        };
    }

    private async Task<Result<DischargeSummaryDto>> ChangeAsync(Guid id, uint version, Func<DischargeSummary, Task<Result>> change, CancellationToken ct)
    {
        var summary = await Summaries().Include(s => s.Amendments).FirstOrDefaultAsync(s => s.Id == id, ct);
        if (summary is null)
        {
            return Error.NotFound(nameof(DischargeSummary), id);
        }

        var allowed = await access.EnsureCanOpenAsync(summary.PatientId, ct);
        if (allowed.IsFailure)
        {
            return allowed.Error!;
        }

        db.SetExpectedVersion(summary, version);
        var result = await change(summary);
        if (result.IsFailure)
        {
            return result.Error!;
        }

        await db.SaveChangesAsync(ct);
        return await ToDtoAsync(summary, ct);
    }

    /// <summary>
    /// Discharge summaries must use valid catalogue codes so MRD coding and what is shared (the FHIR API, and ABDM health
    /// records, which code each diagnosis with its catalogue title) stay consistent. A code no longer in use (withdrawn
    /// by an import, or switched off by MRD) is accepted only where the summary already has it.
    /// </summary>
    private async Task<Result> CheckCodesAsync(
        IReadOnlyList<string>? codes, IReadOnlyCollection<string>? recorded, CancellationToken ct)
    {
        var wanted = Normalized(codes);
        if (wanted.Count == 0)
        {
            return Result.Success();
        }

        var catalogue = await db.Set<IcdCode>().Where(c => wanted.Contains(c.Code))
            .Select(c => new { c.Code, c.IsActive })
            .ToListAsync(ct);
        var inUse = catalogue.Where(c => c.IsActive).Select(c => c.Code).ToHashSet(StringComparer.Ordinal);
        var inCatalogue = catalogue.Select(c => c.Code).ToHashSet(StringComparer.Ordinal);
        return CheckCodes(wanted, inUse, inCatalogue, recorded ?? []);
    }

    /// <summary>
    /// The rule of <see cref="CheckCodesAsync"/>, given the codes in use and every code in the catalogue.
    /// </summary>
    internal static Result CheckCodes(
        IReadOnlyList<string>? codes,
        IReadOnlySet<string> inUse,
        IReadOnlySet<string> inCatalogue,
        IReadOnlyCollection<string> recorded)
    {
        var wanted = Normalized(codes);
        var kept = Normalized([.. recorded]).ToHashSet(StringComparer.Ordinal);
        var unknown = wanted.Where(c => !inCatalogue.Contains(c)).ToList();
        if (unknown.Count > 0)
        {
            return Error.Field("diagnosisCodes", $"Unknown ICD code(s): {string.Join(", ", unknown)}.");
        }

        var retired = wanted.Where(c => !inUse.Contains(c) && !kept.Contains(c)).ToList();
        return retired.Count == 0
            ? Result.Success()
            : Error.Field("diagnosisCodes",
                $"No longer in use in the ICD catalogue: {string.Join(", ", retired)}. Choose a current code; " +
                "codes already on the summary can stay.");
    }

    private static List<string> Normalized(IReadOnlyList<string>? codes) =>
        (codes ?? []).Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim().ToUpperInvariant()).Distinct()
            .ToList();

    private async Task ResolveChartDeficiencyAsync(Guid admissionId, CancellationToken ct)
    {
        var chart = await db.Set<MedicalRecord>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).Include(m => m.Deficiencies)
            .FirstOrDefaultAsync(m => m.AdmissionId == admissionId, ct);
        if (chart is null)
        {
            return;
        }

        foreach (var deficiency in chart.Deficiencies.Where(d => d.IsOpen && d.Type == DeficiencyType.MissingDischargeSummary).ToList())
        {
            chart.ResolveDeficiency(deficiency.Id, currentUser.UserId, "Discharge summary signed.", time.GetUtcNow());
        }
    }
}
