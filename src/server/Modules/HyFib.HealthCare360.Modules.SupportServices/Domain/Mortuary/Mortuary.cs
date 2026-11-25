using HyFib.HealthCare360.Modules.Inpatient.Domain;

namespace HyFib.HealthCare360.Modules.SupportServices.Domain.Mortuary;

/// <summary>A place in a cold chamber; it holds one body.</summary>
public sealed class MortuarySlot : AuditableEntity, IFacilityScoped
{
    public Guid FacilityId { get; set; }

    /// <summary>The label on the chamber door, such as "A-3".</summary>
    public string Code { get; set; } = string.Empty;

    public string? Chamber { get; set; }
    public bool IsActive { get; set; } = true;
}

public enum BodySource
{
    /// <summary>A patient who died in the hospital, whose death is certified or whose stay was discharged as expired.</summary>
    InHospitalDeath = 0,

    /// <summary>Brought to the emergency department without signs of life.</summary>
    BroughtDead,

    /// <summary>Brought by the police for the hospital's mortuary (an inquest body).</summary>
    Police,
}

public enum BodyStatus
{
    InStorage = 0,
    Released,
}

public enum ReleaseTo
{
    Relatives = 0,
    PoliceForPostMortem,
    BodyDonation,

    /// <summary>An unclaimed body handed to the municipality for disposal, on the police's clearance.</summary>
    Municipality,
}

/// <summary>
/// The second member of the mortuary staff who witnessed a release at the screen of the one who released the body, with
/// their own user name and password (ADR-014).
/// </summary>
public sealed record BodyReleaseWitness(Guid UserId, string Name);

/// <summary>
/// The police's clearance of a medico-legal body (or an unclaimed one): the police station, the inquest or FIR number, the
/// officer's name and number, and the date of the clearance, each required and none a placeholder.
/// </summary>
public sealed record PoliceClearanceDetails(string? Station, string? CaseNumber, string? OfficerName, string? OfficerNumber, DateOnly? Date)
{
    /// <summary>"Inquest/FIR 211/2026, B2 Ashok Nagar police station, SI Kannan (4521), 12-11-2026".</summary>
    public string Summary =>
        $"Inquest/FIR {CaseNumber?.Trim()}, {Station?.Trim()} police station, {OfficerName?.Trim()} ({OfficerNumber?.Trim()}), "
        + (Date is { } date ? date.ToString("dd-MM-yyyy", System.Globalization.CultureInfo.InvariantCulture) : string.Empty);

    /// <summary>Whether the text is blank or stands in for an answer ("N/A", "xxx", "----", "pending").</summary>
    public static bool IsPlaceholder(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        // "xxx" and "----" stand in for an answer; "111" is a real buckle number, so a run of one character is a placeholder only in letters.
        var letters = new string(text.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        return letters.Length == 0 || (!letters.Any(char.IsDigit) && letters.Distinct().Count() == 1)
            || letters is "na" or "nil" or "nill" or "none" or "null" or "tbd" or "tba" or "unknown" or "pending" or "test" or "dummy" or "notavailable"
                or "notapplicable" or "same" or "asdf" or "abc" or "later" or "yes" or "no";
    }

    /// <summary>
    /// The clearance, checked: every part given and meant, the date neither in the future (<paramref name="today"/> is the hospital's date)
    /// nor before the death (<paramref name="notBefore"/>: the hospital's date of the death, or of the body's receipt where the time of
    /// death is not known).
    /// </summary>
    public static Result<PoliceClearanceDetails> Check(PoliceClearanceDetails? clearance, DateOnly today, DateOnly notBefore)
    {
        if (clearance is null)
        {
            return Error.Field("policeClearance", "Record the police's clearance: the station, the inquest or FIR number, the officer's name and number, and the date.");
        }

        if (IsPlaceholder(clearance.Station) || clearance.Station!.Trim().Length < 2)
        {
            return Error.Field("policeClearance.station", "Name the police station that cleared the body.");
        }

        if (IsPlaceholder(clearance.CaseNumber) || !clearance.CaseNumber!.Any(char.IsDigit))
        {
            return Error.Field("policeClearance.caseNumber", "Record the inquest or FIR number, with its digits as the police wrote it.");
        }

        if (IsPlaceholder(clearance.OfficerName) || !clearance.OfficerName!.Any(char.IsLetter) || clearance.OfficerName!.Trim().Length < 3)
        {
            return Error.Field("policeClearance.officerName", "Record the name of the police officer who cleared the body.");
        }

        if (IsPlaceholder(clearance.OfficerNumber) || !clearance.OfficerNumber!.Any(char.IsDigit))
        {
            return Error.Field("policeClearance.officerNumber", "Record the officer's number (buckle, PC or phone number).");
        }

        if (clearance.Date is not { } date)
        {
            return Error.Field("policeClearance.date", "Record the date of the police's clearance.");
        }

        if (date > today)
        {
            return Error.Field("policeClearance.date", "The police's clearance cannot be dated in the future.");
        }

        if (date < notBefore)
        {
            return Error.Field("policeClearance.date",
                $"The police's clearance cannot be dated before the death ({notBefore.ToString("dd-MM-yyyy", System.Globalization.CultureInfo.InvariantCulture)}).");
        }

        return clearance with
        {
            Station = clearance.Station.Trim(),
            CaseNumber = clearance.CaseNumber!.Trim(),
            OfficerName = clearance.OfficerName.Trim(),
            OfficerNumber = clearance.OfficerNumber!.Trim(),
        };
    }
}

/// <summary>
/// The two identifiers read from the tag on the body at the release, to be matched against the body's record: the tag number
/// and the patient's UHID, or for a body with no patient record the name and age on the tag.
/// </summary>
public sealed record BodyTagReading(string? TagNumber, string? Uhid, string? Name, int? AgeYears);

/// <summary>Where the patient's bill stood when the body was released. A body is never held for dues; this is recorded and flagged.</summary>
public enum BodyBillStatus
{
    /// <summary>Nothing due.</summary>
    Settled = 0,

    /// <summary>Dues left, with the approval of management to leave with them.</summary>
    DuesApproved,

    /// <summary>Dues left with no approval of management: flagged to billing.</summary>
    DuesOutstanding,
}

/// <summary>What the release looked up at the time: the patient's UHID, their MCCD and their bill, and today's date in the hospital.</summary>
public sealed record BodyReleaseChecks(string? PatientUhid, DeathCertificateStatus? Mccd, PatientBillStanding? Bill, DateOnly Today);

/// <summary>Who received the body, and on what authority.</summary>
public sealed record BodyRelease(
    ReleaseTo To, string ReceivedBy, string? Relationship, string? IdProof, PoliceClearanceDetails? Clearance, bool BelongingsHandedOver, string? Notes,
    BodyTagReading? Tag);

/// <summary>
/// The mortuary register: a body received into a cold-storage slot, with who brought it and what came with it, and its
/// release to the relatives, the police for a post-mortem, a medical college or the municipality. A medico-legal body
/// goes to relatives only once the police have cleared it (the inquest or post-mortem is done); an unclaimed body is
/// handed to the municipality on the police's clearance too.
/// </summary>
public sealed class BodyRecord : AuditableEntity, IFacilityScoped
{
    /// <summary>After this long in storage an unreleased body is unclaimed, and the police are to be told.</summary>
    public static readonly TimeSpan UnclaimedAfter = TimeSpan.FromHours(72);

    public Guid FacilityId { get; set; }
    public string Number { get; set; } = string.Empty;
    public Guid? PatientId { get; set; }
    public BodySource Source { get; set; }

    /// <summary>The name, or a description for an unidentified body ("Unknown male, about 40").</summary>
    public string Name { get; set; } = string.Empty;

    public bool Identified { get; set; } = true;
    public string? Sex { get; set; }
    public int? AgeYears { get; set; }
    public DateTimeOffset? DiedAt { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
    public string ReceivedByName { get; set; } = string.Empty;
    public string? BroughtBy { get; set; }
    public bool IsMlc { get; set; }
    public string? MlcNumber { get; set; }
    public string? PoliceStation { get; set; }
    public string? IdentificationMarks { get; set; }

    /// <summary>Jewellery, money and clothes received with the body, listed.</summary>
    public string? Belongings { get; set; }

    /// <summary>The slot the body is in; null once released.</summary>
    public Guid? SlotId { get; private set; }

    /// <summary>The slot it was kept in, kept after the release for the register.</summary>
    public string? SlotCode { get; private set; }
    public BodyStatus Status { get; private set; }
    public DateTimeOffset? ReleasedAt { get; private set; }
    public ReleaseTo? ReleasedTo { get; private set; }
    public string? ReceivedBy { get; private set; }
    public string? Relationship { get; private set; }
    public string? IdProof { get; private set; }

    /// <summary>The police's clearance in one line (<see cref="PoliceClearanceDetails.Summary"/>); its parts follow.</summary>
    public string? PoliceClearance { get; private set; }

    public string? ClearanceStation { get; private set; }
    public string? ClearanceCaseNumber { get; private set; }
    public string? ClearanceOfficerName { get; private set; }
    public string? ClearanceOfficerNumber { get; private set; }
    public DateOnly? ClearanceDate { get; private set; }

    /// <summary>The tag number and the UHID (or name and age) read from the body's tag at the release, which matched the record.</summary>
    public string? ReleaseTagNumber { get; private set; }

    public string? ReleaseTagUhid { get; private set; }
    public string? ReleaseTagName { get; private set; }
    public int? ReleaseTagAgeYears { get; private set; }

    /// <summary>The MCCD (Form 4/4A) the release stood on, or null where none is asked for.</summary>
    public string? ReleaseMccdNumber { get; private set; }

    /// <summary>The patient's bill as the release saw it, and what was due (null for a body with no patient record).</summary>
    public BodyBillStatus? ReleaseBillStatus { get; private set; }

    public decimal? ReleaseDuesAmount { get; private set; }
    public bool BelongingsHandedOver { get; private set; }
    public string? ReleaseNotes { get; private set; }
    public string? ReleasedByName { get; private set; }

    /// <summary>The member of staff who released the body.</summary>
    public Guid? ReleasedByUserId { get; private set; }

    /// <summary>
    /// The second member of staff who witnessed a release on the police's clearance (<see cref="NeedsPoliceClearance"/>);
    /// null for a release that needs none, unless one was asked for.
    /// </summary>
    public Guid? ReleaseWitnessUserId { get; private set; }

    public string? ReleaseWitnessName { get; private set; }

    /// <summary>
    /// A release on the police's clearance: a medico-legal body to the relatives, or an unclaimed body to the municipality.
    /// The clearance is recorded and the release is witnessed by a second member of staff (maker-checker, slice 9).
    /// </summary>
    public bool NeedsPoliceClearance(ReleaseTo to, bool certifiedMedicoLegal = false) =>
        (to == ReleaseTo.Relatives && IsMedicoLegal(certifiedMedicoLegal)) || to == ReleaseTo.Municipality;

    /// <summary>A body brought dead, or by the police: the police's case, registered as medico-legal as Indian hospitals register brought-dead cases.</summary>
    public bool IsPolicesCase => Source is BodySource.BroughtDead or BodySource.Police;

    /// <summary>
    /// Whether the body is a medico-legal one: marked so (<see cref="IsMlc"/>), the police's case (<see cref="IsPolicesCase"/>), or a death the
    /// hospital's own certificate calls medico-legal (<paramref name="certifiedMedicoLegal"/>, whatever the visit's MLC flag says).
    /// </summary>
    public bool IsMedicoLegal(bool certifiedMedicoLegal = false) => IsMlc || IsPolicesCase || certifiedMedicoLegal;

    /// <summary>
    /// Whether the body leaves only once the patient's MCCD is issued (and confirmed where Clinical asks): a body of a patient who died
    /// in the hospital, to the relatives or for donation. A medico-legal body (<see cref="IsMedicoLegal"/>) goes to the police for the
    /// post-mortem and to the relatives on the police's clearance, never on the MCCD; an unclaimed body goes on the police's clearance.
    /// </summary>
    public bool RequiresMccd(ReleaseTo to, bool certifiedMedicoLegal = false) =>
        Source == BodySource.InHospitalDeath && !IsMedicoLegal(certifiedMedicoLegal) && to is ReleaseTo.Relatives or ReleaseTo.BodyDonation;

    /// <summary>How the dues stood: settled, or left with management's approval, or left with none.</summary>
    public static BodyBillStatus BillStatusOf(PatientBillStanding bill) =>
        bill.Outstanding <= 0 ? BodyBillStatus.Settled : bill.DuesApproved ? BodyBillStatus.DuesApproved : BodyBillStatus.DuesOutstanding;

    public bool Unclaimed(DateTimeOffset now) => Status == BodyStatus.InStorage && now - ReceivedAt > UnclaimedAfter;

    public void Store(MortuarySlot slot)
    {
        SlotId = slot.Id;
        SlotCode = slot.Code;
    }

    /// <summary>
    /// Releases the body on the authority its case needs. One released on the police's clearance is witnessed by a second
    /// member of staff, never the one who releases it.
    /// </summary>
    public Result Release(BodyRelease release, Guid? byUserId, string byName, BodyReleaseWitness? witness, BodyReleaseChecks checks, DateTimeOffset now)
    {
        var certifiedMedicoLegal = checks.Mccd is { MedicoLegal: true };
        if (Status == BodyStatus.Released)
        {
            return Error.Rule("mortuary.released", "This body has already been released.");
        }

        if (string.IsNullOrWhiteSpace(release.ReceivedBy))
        {
            return Error.Field("receivedBy", "Name who receives the body.");
        }

        switch (release.To)
        {
            case ReleaseTo.Relatives:
                if (string.IsNullOrWhiteSpace(release.Relationship) || string.IsNullOrWhiteSpace(release.IdProof))
                {
                    return Error.Field("idProof", "Record the relative's relationship and their identity proof.");
                }

                if (!Identified)
                {
                    return Error.Rule("mortuary.unidentified", "An unidentified body goes to relatives only once the police identify it.");
                }

                break;
            case ReleaseTo.PoliceForPostMortem:
                if (string.IsNullOrWhiteSpace(release.IdProof))
                {
                    return Error.Field("idProof", "Record the officer's name, number and police station.");
                }

                break;
            case ReleaseTo.Municipality:
                break;
            case ReleaseTo.BodyDonation:
                if (IsMedicoLegal(certifiedMedicoLegal))
                {
                    return Error.Rule("mortuary.mlc_donation", "A medico-legal body, or one brought dead or by the police, cannot be donated.");
                }

                break;
        }

        // The wrong body is never handed over: the tag on the body is read, and both of its identifiers match the record.
        var tag = CheckTag(release.Tag, checks.PatientUhid);
        if (tag.IsFailure)
        {
            return tag.Error!;
        }

        string? mccd = null;
        if (RequiresMccd(release.To, certifiedMedicoLegal))
        {
            if (checks.Mccd is null)
            {
                return Error.Rule("mortuary.mccd_missing",
                    "The medical certificate of cause of death (MCCD, Form 4/4A) is not issued yet. The body goes to the relatives, or for donation, once the doctor has issued it.");
            }

            if (!checks.Mccd.Settled)
            {
                return Error.Rule("mortuary.mccd_unconfirmed",
                    $"The MCCD ({checks.Mccd.Words}) is not confirmed yet. The body goes once a second doctor has confirmed it.");
            }

            mccd = checks.Mccd.SerialNumber;
        }

        PoliceClearanceDetails? clearance = null;
        if (NeedsPoliceClearance(release.To, certifiedMedicoLegal))
        {
            var checkedClearance = PoliceClearanceDetails.Check(release.Clearance, checks.Today, IndiaClock.LocalDate(DiedAt ?? ReceivedAt));
            if (checkedClearance.IsFailure)
            {
                return checkedClearance.Error!;
            }

            clearance = checkedClearance.Value;
            if (witness is null)
            {
                return Error.Rule("mortuary.witness_required",
                    "A body released on the police's clearance is witnessed: a second member of the mortuary staff confirms the release here with their own user name and password.");
            }
        }

        if (witness is not null && byUserId is not null && witness.UserId == byUserId)
        {
            return Error.Rule("mortuary.witness_is_releaser", "The witness is someone other than the member of staff who releases the body.");
        }

        Status = BodyStatus.Released;
        ReleasedAt = now;
        ReleaseMccdNumber = mccd;

        // Released as a medico-legal body on the MCCD's word: the register and the slip say so from now on, whatever the MCCD
        // says later.
        IsMlc |= certifiedMedicoLegal;
        (ReleaseTagNumber, ReleaseTagUhid, ReleaseTagName, ReleaseTagAgeYears) = tag.Value;
        if (checks.Bill is { } bill)
        {
            ReleaseBillStatus = BillStatusOf(bill);
            ReleaseDuesAmount = Math.Max(0m, bill.Outstanding);
        }

        if (clearance is not null)
        {
            (ClearanceStation, ClearanceCaseNumber, ClearanceOfficerName, ClearanceOfficerNumber, ClearanceDate) =
                (clearance.Station, clearance.CaseNumber, clearance.OfficerName, clearance.OfficerNumber, clearance.Date);
            PoliceClearance = clearance.Summary;
        }

        ReleasedByUserId = byUserId;
        ReleaseWitnessUserId = witness?.UserId;
        ReleaseWitnessName = witness?.Name;
        ReleasedTo = release.To;
        ReceivedBy = release.ReceivedBy.Trim();
        Relationship = Trim(release.Relationship);
        IdProof = Trim(release.IdProof);
        BelongingsHandedOver = release.BelongingsHandedOver;
        ReleaseNotes = Trim(release.Notes);
        ReleasedByName = byName;
        SlotId = null;
        return Result.Success();
    }

    /// <summary>
    /// The tag's two identifiers against the record: its number, and the patient's UHID, or for a body with no patient record the name
    /// and, where the record has one, the age.
    /// </summary>
    private Result<(string? Number, string? Uhid, string? Name, int? Age)> CheckTag(BodyTagReading? tag, string? patientUhid)
    {
        if (tag is null || string.IsNullOrWhiteSpace(tag.TagNumber))
        {
            return Error.Field("tagNumber", "Read the number on the body's tag.");
        }

        if (!string.Equals(tag.TagNumber.Trim(), Number, StringComparison.OrdinalIgnoreCase))
        {
            return Error.Rule("mortuary.tag_mismatch", "The number on the tag is not this body's. Check the tag: this may be the wrong body.");
        }

        (string? Number, string? Uhid, string? Name, int? Age) read;
        if (PatientId is not null)
        {
            if (string.IsNullOrWhiteSpace(tag.Uhid))
            {
                return Error.Field("tagUhid", "Read the patient's UHID on the body's tag.");
            }

            if (!string.Equals(tag.Uhid.Trim(), patientUhid, StringComparison.OrdinalIgnoreCase))
            {
                return Error.Rule("mortuary.tag_mismatch", "The UHID on the tag is not this body's. Check the tag: this may be the wrong body.");
            }

            read = (Number, tag.Uhid.Trim().ToUpperInvariant(), null, null);
            return read;
        }

        if (string.IsNullOrWhiteSpace(tag.Name))
        {
            return Error.Field("tagName", "Read the name or description on the body's tag.");
        }

        if (!string.Equals(Collapse(tag.Name), Collapse(Name), StringComparison.OrdinalIgnoreCase))
        {
            return Error.Rule("mortuary.tag_mismatch", "The name on the tag is not this body's. Check the tag: this may be the wrong body.");
        }

        if (AgeYears is { } age)
        {
            if (tag.AgeYears is null)
            {
                return Error.Field("tagAgeYears", "Read the age on the body's tag.");
            }

            if (tag.AgeYears != age)
            {
                return Error.Rule("mortuary.tag_mismatch", "The age on the tag is not this body's. Check the tag: this may be the wrong body.");
            }
        }

        read = (Number, null, tag.Name.Trim(), tag.AgeYears);
        return read;
    }

    private static string Collapse(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string? Trim(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
