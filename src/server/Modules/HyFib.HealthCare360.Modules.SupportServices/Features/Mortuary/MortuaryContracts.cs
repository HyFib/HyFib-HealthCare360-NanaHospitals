using HyFib.HealthCare360.Modules.SupportServices.Domain.Mortuary;

namespace HyFib.HealthCare360.Modules.SupportServices.Features.Mortuary;

/// <summary>A slot and who is in it.</summary>
public sealed record MortuarySlotDto(
    Guid Id, string Code, string? Chamber, bool IsActive, Guid? BodyId, string? BodyNumber, string? Name, DateTimeOffset? ReceivedAt, bool Unclaimed, uint Version);

public sealed record SlotInput(Guid? Id, string Code, string? Chamber, bool IsActive, uint? Version);

/// <summary>
/// The slots as the administrator sets them: new ones without an id, changed ones with the version they were loaded at; a slot
/// in use cannot be switched off.
/// </summary>
public sealed record SaveSlotsRequest(IReadOnlyList<SlotInput> Slots);

/// <summary>A body received. <paramref name="PatientId"/> for an in-hospital death (the name, sex and time of death are then the patient's).</summary>
public sealed record ReceiveBodyRequest(
    BodySource Source,
    Guid? PatientId,
    string? Name,
    bool Identified,
    string? Sex,
    int? AgeYears,
    DateTimeOffset? DiedAt,
    string? BroughtBy,
    bool IsMlc,
    string? MlcNumber,
    string? PoliceStation,
    string? IdentificationMarks,
    string? Belongings,
    Guid SlotId);

/// <summary>
/// A body released. <paramref name="Clearance"/>: the police's clearance in parts (station, inquest or FIR number, officer's name and
/// number, date), required for a medico-legal body to the relatives or an unclaimed body to the municipality.
/// <paramref name="Tag"/>: the two identifiers read from the tag on the body (its number and the patient's UHID, or the name and age
/// on it for a body with no patient record), which must match the record. <paramref name="WitnessConfirmationId"/>: a second member of the mortuary staff's confirmation, given at
/// this screen with their own user name and password (<c>POST /api/v1/auth/witness</c>, purpose <c>mortuary.release</c>);
/// required when the release is on the police's clearance (a medico-legal body to the relatives, an unclaimed body to the
/// municipality).
/// </summary>
public sealed record ReleaseBodyRequest(
    ReleaseTo To,
    string ReceivedBy,
    string? Relationship,
    string? IdProof,
    PoliceClearanceDetails? Clearance,
    bool BelongingsHandedOver,
    string? Notes,
    uint Version,
    Guid? WitnessConfirmationId = null,
    BodyTagReading? Tag = null);

/// <summary>The MCCD of the patient who died here, as the release dialog shows it.</summary>
public sealed record MccdDto(string SerialNumber, bool Settled, string Words);

/// <summary>
/// What the release dialog shows before a body goes: whether the death is medico-legal (<paramref name="MedicoLegal"/>: marked so, the
/// police's case, or called so by the MCCD, which then is never the authority), the releases that ask for the MCCD
/// (<paramref name="MccdRequiredFor"/>) and for the police's clearance with a witness (<paramref name="ClearanceRequiredFor"/>), the MCCD as
/// it stands (null when none is issued), and the patient's bill (null for a body with no patient record). The bill is shown, and never a
/// reason to hold the body.
/// </summary>
public sealed record ReleaseCheckDto(
    Guid BodyId, IReadOnlyList<ReleaseTo> MccdRequiredFor, MccdDto? Mccd, BodyBillStatus? BillStatus, decimal? DuesAmount, bool DuesApproved = false,
    bool MedicoLegal = false, IReadOnlyList<ReleaseTo>? ClearanceRequiredFor = null);

public sealed record BodyDto(
    Guid Id,
    string Number,
    Guid? PatientId,
    string? Uhid,
    BodySource Source,
    string Name,
    bool Identified,
    string? Sex,
    int? AgeYears,
    DateTimeOffset? DiedAt,
    DateTimeOffset ReceivedAt,
    string ReceivedByName,
    string? BroughtBy,
    // Medico-legal as the release treats it (BodyRecord.IsMedicoLegal): marked so, or brought dead or by the police.
    bool IsMlc,
    string? MlcNumber,
    string? PoliceStation,
    string? IdentificationMarks,
    string? Belongings,
    string? SlotCode,
    BodyStatus Status,
    bool Unclaimed,
    DateTimeOffset? ReleasedAt,
    ReleaseTo? ReleasedTo,
    string? ReceivedBy,
    string? Relationship,
    string? IdProof,
    string? PoliceClearance,
    bool BelongingsHandedOver,
    string? ReleaseNotes,
    string? ReleasedByName,
    uint Version,
    string? ReleaseWitnessName = null)
{
    /// <summary>The police's clearance of the release, in parts (<see cref="PoliceClearance"/> is the same in one line).</summary>
    public PoliceClearanceDetails? Clearance { get; init; }

    /// <summary>The tag number and UHID (or name and age) read from the body's tag at the release.</summary>
    public string? TagNumber { get; init; }

    public string? TagUhid { get; init; }
    public string? TagName { get; init; }
    public int? TagAgeYears { get; init; }

    /// <summary>The MCCD the release stood on.</summary>
    public string? MccdNumber { get; init; }

    /// <summary>The patient's bill as the release saw it: settled, dues approved by management, or dues outstanding (flagged to billing).</summary>
    public BodyBillStatus? BillStatus { get; init; }

    public decimal? DuesAmount { get; init; }
}

public sealed class SaveSlotsRequestValidator : AbstractValidator<SaveSlotsRequest>
{
    public SaveSlotsRequestValidator()
    {
        RuleFor(x => x.Slots).NotEmpty().Must(s => s.Count <= 200).WithMessage("At most 200 slots.");
        RuleForEach(x => x.Slots).ChildRules(s =>
        {
            s.RuleFor(x => x.Code).NotEmpty().SafeText(16);
            s.RuleFor(x => x.Chamber).SafeText(100);
            s.RuleFor(x => x.Version).NotNull().When(x => x.Id is not null).WithMessage("Send the version of the slot you changed.");
        });
        RuleFor(x => x.Slots).Must(s => s.Select(x => x.Code.Trim().ToUpperInvariant()).Distinct().Count() == s.Count)
            .WithMessage("Each slot needs its own label.");
    }
}

public sealed class ReceiveBodyRequestValidator : AbstractValidator<ReceiveBodyRequest>
{
    public ReceiveBodyRequestValidator()
    {
        RuleFor(x => x.Source).IsInEnum();
        RuleFor(x => x.PatientId).NotNull().When(x => x.Source == BodySource.InHospitalDeath)
            .WithMessage("Choose the patient who died in the hospital.");
        RuleFor(x => x.Name).NotEmpty().SafeText(200).When(x => x.PatientId is null);
        RuleFor(x => x.Sex).SafeText(16);
        RuleFor(x => x.AgeYears).InclusiveBetween(0, 130);
        RuleFor(x => x.BroughtBy).SafeText(200);
        RuleFor(x => x.MlcNumber).SafeText(64);
        RuleFor(x => x.PoliceStation).NotEmpty().SafeText(200).When(x => x.IsMlc || x.Source == BodySource.Police)
            .WithMessage("Name the police station of a medico-legal or police body.");
        RuleFor(x => x.IdentificationMarks).SafeText(1000);
        RuleFor(x => x.Belongings).SafeText(2000);
    }
}

public sealed class ReleaseBodyRequestValidator : AbstractValidator<ReleaseBodyRequest>
{
    public ReleaseBodyRequestValidator()
    {
        RuleFor(x => x.To).IsInEnum();
        RuleFor(x => x.ReceivedBy).NotEmpty().SafeText(200);
        RuleFor(x => x.Relationship).SafeText(64);
        RuleFor(x => x.IdProof).SafeText(200);
        RuleFor(x => x.Clearance!.Station).SafeText(200).When(x => x.Clearance is not null);
        RuleFor(x => x.Clearance!.CaseNumber).SafeText(100).When(x => x.Clearance is not null);
        RuleFor(x => x.Clearance!.OfficerName).SafeText(120).When(x => x.Clearance is not null);
        RuleFor(x => x.Clearance!.OfficerNumber).SafeText(40).When(x => x.Clearance is not null);
        RuleFor(x => x.Tag!.TagNumber).SafeText(24).When(x => x.Tag is not null);
        RuleFor(x => x.Tag!.Uhid).SafeText(40).When(x => x.Tag is not null);
        RuleFor(x => x.Tag!.Name).SafeText(200).When(x => x.Tag is not null);
        RuleFor(x => x.Tag!.AgeYears).InclusiveBetween(0, 130).When(x => x.Tag is { AgeYears: not null });
        RuleFor(x => x.Notes).SafeText(1000);
        RuleFor(x => x.Version).SeenVersion();
        RuleFor(x => x.WitnessConfirmationId).OptionalId();
    }
}
