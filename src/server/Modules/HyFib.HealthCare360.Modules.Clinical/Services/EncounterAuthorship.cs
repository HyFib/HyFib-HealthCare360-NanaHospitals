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
        return (await RightsAsync([encounter], ct))[encounter.Id];
    }

    /// <summary>
    /// What the signed-in user may do with each of <paramref name="encounters"/> while it is open: the one rule for a single
    /// note (<see cref="RightAsync"/>) and for the worklist's visits. The setting (once per facility), the user's doctor,
    /// the authors' kinds, the visits' doctors, the department heads and the handovers are each read once for all of them;
    /// a stay's care team once per stay, from Inpatient, which gives it one stay at a time.
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, EncounterRight>> RightsAsync(IReadOnlyCollection<Encounter> encounters, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(encounters);
        var rights = new Dictionary<Guid, EncounterRight>();
        if (encounters.Count == 0)
        {
            return rights;
        }

        var unrestricted = new HashSet<Guid>();
        foreach (var facility in encounters.Select(e => e.FacilityId).Distinct())
        {
            if (await settings.GetAsync<bool?>(ClinicalSignOff.EncounterAmendByAuthorSetting, facility, ct) == false)
            {
                unrestricted.Add(facility);
            }
        }

        var own = currentUser.PractitionerId;
        var others = encounters.Where(e => !unrestricted.Contains(e.FacilityId) && e.PractitionerId != own).ToList();
        var writer = others.Count > 0 ? await WriterAsync(ct) : null;
        var cover = writer is not null ? await CoverAsync(others, writer, ct) : null;
        foreach (var encounter in encounters)
        {
            rights[encounter.Id] = unrestricted.Contains(encounter.FacilityId) ? EncounterRight.Unrestricted
                : encounter.PractitionerId == own ? EncounterRight.Author
                : writer is null || cover is null ? EncounterRight.Scribe
                : ClinicalSignOff.MayWriteEncounter(encounter, writer, cover.Supervision(encounter),
                    encounter.AdmissionId is { } stay ? cover.Stays.GetValueOrDefault(stay) : null, cover.Handovers, cover.Now)
                    ? EncounterRight.Covering
                    : EncounterRight.None;
        }

        return rights;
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

    /// <summary>What decides whether <paramref name="writer"/> covers for the authors of <paramref name="encounters"/>, read set by set.</summary>
    private async Task<Cover> CoverAsync(IReadOnlyCollection<Encounter> encounters, EncounterWriter writer, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var authors = encounters.Select(e => e.PractitionerId).Distinct().ToList();
        var visitIds = encounters.Select(e => e.VisitId).OfType<Guid>().Distinct().ToList();
        var departmentIds = encounters.Select(e => e.DepartmentId).OfType<Guid>().Distinct().ToList();
        var kinds = await db.Set<Practitioner>().AsNoTracking().IgnoreQueryFilters().Where(p => authors.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.Kind, ct);
        var visitDoctors = visitIds.Count == 0
            ? []
            : await db.Set<Visit>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).Where(v => visitIds.Contains(v.Id))
                .ToDictionaryAsync(v => v.Id, v => v.PractitionerId, ct);
        var heads = departmentIds.Count == 0
            ? []
            : await db.Set<Department>().AsNoTracking().IgnoreQueryFilters().Where(d => departmentIds.Contains(d.Id))
                .ToDictionaryAsync(d => d.Id, d => d.HeadPractitionerId, ct);
        var handovers = await db.Set<DoctorHandover>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(h => authors.Contains(h.FromPractitionerId) && h.ToPractitionerId == writer.PractitionerId && h.EndedAt == null && h.Until > now)
            .ToListAsync(ct);
        var stays = new Dictionary<Guid, StayCareTeam?>();
        foreach (var admissionId in encounters.Select(e => e.AdmissionId).OfType<Guid>().Distinct())
        {
            stays[admissionId] = await careTeams.OfAdmissionAsync(admissionId, ct);
        }

        return new Cover(now, kinds, visitDoctors, heads, handovers, stays);
    }

    /// <summary>The facts <see cref="ClinicalSignOff.MayWriteEncounter(Encounter, EncounterWriter?, EncounterSupervision, StayCareTeam?, IEnumerable{DoctorHandover}, DateTimeOffset)"/> needs, preloaded.</summary>
    private sealed record Cover(
        DateTimeOffset Now,
        Dictionary<Guid, PractitionerKind> AuthorKinds,
        Dictionary<Guid, Guid?> VisitDoctors,
        Dictionary<Guid, Guid?> DepartmentHeads,
        List<DoctorHandover> Handovers,
        Dictionary<Guid, StayCareTeam?> Stays)
    {
        public EncounterSupervision Supervision(Encounter encounter) => new(
            AuthorKinds.GetValueOrDefault(encounter.PractitionerId),
            encounter.VisitId is { } visit ? VisitDoctors.GetValueOrDefault(visit) : null,
            encounter.DepartmentId is { } department ? DepartmentHeads.GetValueOrDefault(department) : null);
    }

    private async Task<Error> NotAuthorAsync(Encounter encounter, CancellationToken ct)
    {
        var author = (await PrintQueries.PractitionerNamesAsync(db, [encounter.PractitionerId], ct)).GetValueOrDefault(encounter.PractitionerId) ?? "another doctor";
        return Error.Forbidden("encounter.not_author",
            $"This encounter is {author}'s. It is written and signed by {author}, a doctor on the same stay's care team, a doctor {author} handed the patient "
            + "over to, or, for a resident's note, the consultant the patient is under. Start your own note for the patient instead.");
    }
}
