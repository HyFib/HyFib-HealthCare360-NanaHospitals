using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Platform.Settings;

namespace HyFib.HealthCare360.Modules.Clinical.Services;

/// <summary>What the signed-in user may do with an open encounter (<see cref="EncounterAuthorship"/>).</summary>
internal enum EncounterRight
{
    /// <summary>The hospital lets anyone who may write encounters write and sign any (<see cref="ClinicalSignOff.EncounterAmendByAuthorSetting"/> off).</summary>
    Unrestricted,

    /// <summary>The doctor the encounter was started for.</summary>
    Author,

    /// <summary>A doctor covering for its author: the same stay's care team, a handover, or the consultant supervising a resident.</summary>
    Covering,

    /// <summary>An account not linked to a doctor (a scribe, or a nurse or therapist with a practitioner record): writes, never signs.</summary>
    Scribe,

    /// <summary>Another doctor, who neither writes nor signs it.</summary>
    None,
}

/// <summary>
/// Who writes and signs an open encounter (maker-checker, slice 15): its author, a doctor covering for them (on the care
/// team of its stay with them, on a handover from them, or the consultant supervising a resident who wrote it,
/// <see cref="ClinicalSignOff"/>), and an account not linked to a doctor, which writes the note it was given (a scribe) but
/// never signs it, as a signature records the signer's own doctor. Its diagnoses follow the note. A hospital that lets any
/// doctor amend another's encounter (<see cref="ClinicalSignOff.EncounterAmendByAuthorSetting"/> off, which a second
/// administrator approves) lets any doctor write and sign it as well. A signed encounter changes only through an amendment,
/// which has its own rule (<see cref="EncounterService.AmendAsync"/>).
/// </summary>
internal sealed class EncounterAuthorship(
    HospitalDbContext db,
    IStayCareTeams careTeams,
    ICurrentUser currentUser,
    ISettingsService settings,
    TimeProvider time)
{
    /// <summary>What the signed-in user may do with <paramref name="encounter"/> while it is open.</summary>
    public async Task<EncounterRight> RightAsync(Encounter encounter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(encounter);
        if (await settings.GetAsync<bool?>(ClinicalSignOff.EncounterAmendByAuthorSetting, encounter.FacilityId, ct) == false)
        {
            return EncounterRight.Unrestricted;
        }

        if (currentUser.PractitionerId is { } own && own == encounter.PractitionerId)
        {
            return EncounterRight.Author;
        }

        if (await WriterAsync(ct) is not { } writer)
        {
            return EncounterRight.Scribe;
        }

        var now = time.GetUtcNow();
        var stay = encounter.AdmissionId is { } admissionId ? await careTeams.OfAdmissionAsync(admissionId, ct) : null;
        var handovers = await db.Set<DoctorHandover>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(h => h.FromPractitionerId == encounter.PractitionerId && h.ToPractitionerId == writer.PractitionerId && h.EndedAt == null && h.Until > now)
            .ToListAsync(ct);
        return ClinicalSignOff.MayWriteEncounter(encounter, writer, await SupervisionAsync(encounter, ct), stay, handovers, now)
            ? EncounterRight.Covering
            : EncounterRight.None;
    }

    /// <summary>Why the signed-in user may not write the open <paramref name="encounter"/> (or its diagnoses); null when they may.</summary>
    public async Task<Error?> WriteRefusalAsync(Encounter encounter, CancellationToken ct) =>
        await RightAsync(encounter, ct) == EncounterRight.None ? await NotAuthorAsync(encounter, ct) : null;

    /// <summary>Why the signed-in user may not sign the open <paramref name="encounter"/>; null when they may.</summary>
    public async Task<Error?> SignRefusalAsync(Encounter encounter, CancellationToken ct) => await RightAsync(encounter, ct) switch
    {
        EncounterRight.None => await NotAuthorAsync(encounter, ct),
        EncounterRight.Scribe => Error.Forbidden("encounter.doctor_required",
            "An encounter is signed by a doctor as themselves: your account is not linked to a doctor in the practitioner list. Its doctor signs it."),
        _ => null,
    };

    /// <summary>
    /// Whether the signed-in user is a doctor (a consultant, resident or visiting doctor in the practitioner list), who
    /// starts encounters in their own name only; a nurse or therapist with a practitioner record writes for a doctor.
    /// </summary>
    public async Task<bool> IsDoctorAsync(CancellationToken ct) => await WriterAsync(ct) is not null;

    /// <summary>The signed-in user's doctor, or null when their account is not linked to one.</summary>
    private async Task<EncounterWriter?> WriterAsync(CancellationToken ct)
    {
        if (currentUser.PractitionerId is not { } practitionerId)
        {
            return null;
        }

        var kind = await db.Set<Practitioner>().AsNoTracking().IgnoreQueryFilters().Where(p => p.Id == practitionerId)
            .Select(p => (PractitionerKind?)p.Kind).FirstOrDefaultAsync(ct);
        return kind is { } k && PractitionerKinds.IsDoctor(k) ? new EncounterWriter(practitionerId, k) : null;
    }

    private async Task<EncounterSupervision> SupervisionAsync(Encounter encounter, CancellationToken ct)
    {
        var authorKind = await db.Set<Practitioner>().AsNoTracking().IgnoreQueryFilters().Where(p => p.Id == encounter.PractitionerId)
            .Select(p => p.Kind).FirstOrDefaultAsync(ct);
        var visitDoctor = encounter.VisitId is { } visitId
            ? await db.Set<Visit>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).Where(v => v.Id == visitId)
                .Select(v => v.PractitionerId).FirstOrDefaultAsync(ct)
            : null;
        var head = encounter.DepartmentId is { } departmentId
            ? await db.Set<Department>().AsNoTracking().IgnoreQueryFilters().Where(d => d.Id == departmentId).Select(d => d.HeadPractitionerId).FirstOrDefaultAsync(ct)
            : null;
        return new EncounterSupervision(authorKind, visitDoctor, head);
    }

    private async Task<Error> NotAuthorAsync(Encounter encounter, CancellationToken ct)
    {
        var author = (await PrintQueries.PractitionerNamesAsync(db, [encounter.PractitionerId], ct)).GetValueOrDefault(encounter.PractitionerId) ?? "another doctor";
        return Error.Forbidden("encounter.not_author",
            $"This encounter is {author}'s. It is written and signed by {author}, a doctor on the same stay's care team, a doctor {author} handed the patient "
            + "over to, or, for a resident's note, the consultant the patient is under. Start your own note for the patient instead.");
    }
}
