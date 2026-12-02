using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory.Rules;

namespace HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory;

/// <summary>
/// What an analyser said about a result besides its value, kept as it sent it: the unit (ASTM R.5, HL7 OBX-6), the
/// abnormal flags (R.7, OBX-8), the result status (R.9, OBX-11: F final, P preliminary…) and its comment (C records,
/// NTE segments).
/// </summary>
public sealed record AnalyserReading(string? Unit, string? Flags, string? Status, string? Comment)
{
    /// <summary>The value as the analyser sent it, before HC360 read it ("Neg" for the test's Nil).</summary>
    public string? Value { get; init; }
}

/// <summary>Everything captured for one result entry, already interpreted against the patient's reference interval.</summary>
public sealed record ResultCapture(
    InterpretedResult Value,
    DeltaOutcome Delta,
    string? Remarks,
    string? Organism,
    string? ColonyCount,
    string? Method,
    string? InstrumentCode,
    AnalyserReading? Reading = null);

/// <summary>
/// One analyte result on one order item (LIS-02, LIS-04). A placeholder row is created when the tube is received,
/// then filled by manual entry or an analyser, then verified by a pathologist or auto-validated. The flag, the
/// reference text and the delta against the previous result are stored as they were at entry, because the printed
/// report must not change when masters are edited later. Every change is audited through the unit of work.
/// </summary>
public sealed class LabResult : AuditableEntity, IFacilityScoped
{
    /// <summary>Longest analyser word kept in <see cref="InstrumentValue"/>.</summary>
    public const int InstrumentValueLength = 64;

    public Guid FacilityId { get; set; }
    public Guid LabOrderId { get; set; }
    public Guid LabOrderItemId { get; set; }

    /// <summary>The analyte (a component of a panel, or the test itself for a single-analyte test).</summary>
    public Guid LabTestId { get; set; }

    public Guid? SampleId { get; set; }
    public Guid PatientId { get; set; }
    public string TestCode { get; set; } = string.Empty;
    public string TestName { get; set; } = string.Empty;
    public string? GroupName { get; set; }
    public int DisplayOrder { get; set; }
    public LabResultType ResultType { get; set; }
    public LabResultStatus Status { get; set; }

    /// <summary>The result as printed ("13.5", "&lt;0.005", "Non-reactive").</summary>
    public string? ValueText { get; set; }

    public decimal? NumericValue { get; set; }
    public string? Unit { get; set; }
    public ResultFlag? Flag { get; set; }
    public string? ReferenceText { get; set; }
    public decimal? PreviousValue { get; set; }
    public DateTimeOffset? PreviousResultAt { get; set; }
    public decimal? DeltaPercent { get; set; }
    public bool DeltaExceeded { get; set; }
    public string? Method { get; set; }
    public string? InstrumentCode { get; set; }

    /// <summary>The unit the analyser sent with the value; null for a value typed in, or an analyser that sent none.</summary>
    public string? InstrumentUnit { get; set; }

    /// <summary>The analyser's abnormal flags as it sent them (H, L, W, a suspect-count flag…).</summary>
    public string? InstrumentFlags { get; set; }

    /// <summary>The analyser's result status (F final, P preliminary, C correction…); null when it sent none.</summary>
    public string? InstrumentStatus { get; set; }

    /// <summary>The analyser's comment on the result.</summary>
    public string? InstrumentComment { get; set; }

    /// <summary>
    /// The analyser's own word for an answer HC360 read as one of the test's answers ("Neg" kept as Nil, "+-" as
    /// Trace); null when it sent the answer as the test writes it, and for every value typed in.
    /// </summary>
    public string? InstrumentValue { get; set; }

    /// <summary>
    /// Why the auto-validation rules left an analyser result for a person, as they found it when the result came, so
    /// the pathologist verifying it sees why. Empty for a value typed in and for an auto-validated result. On a test
    /// with no value it says what the analyser said of it instead: that it withdrew its result, or could not obtain one.
    /// </summary>
    public List<string> HeldReasons { get; set; } = [];

    /// <summary>Verified by the auto-validation rules (in range, QC accepted, delta passed) rather than by a person.</summary>
    public bool AutoValidated { get; set; }

    public string? Remarks { get; set; }
    public string? Organism { get; set; }
    public string? ColonyCount { get; set; }
    public DateTimeOffset? EnteredAt { get; set; }
    public Guid? EnteredBy { get; set; }
    public DateTimeOffset? VerifiedAt { get; set; }
    public Guid? VerifiedBy { get; set; }

    public List<LabSusceptibility> Susceptibilities { get; set; } = [];

    public bool IsCritical => Flag.IsCritical();

    /// <summary>Records (or re-records before verification) the value. Verified results change only through reopen or amendment.</summary>
    public Result Record(ResultCapture capture, Guid? by, DateTimeOffset at)
    {
        if (Status == LabResultStatus.Verified)
        {
            return Error.Rule("lab.result_verified", $"{TestName} is already verified. Reopen it, or amend the released report, to change it.");
        }

        Apply(capture);
        Status = LabResultStatus.Entered;
        EnteredAt = at;
        EnteredBy = by;
        return Result.Success();
    }

    public Result Verify(Guid? by, DateTimeOffset at, bool automatic)
    {
        switch (Status)
        {
            case LabResultStatus.Verified:
                return Result.Success();
            case LabResultStatus.Pending:
                return Error.Rule("lab.result_missing", $"Enter a value for {TestName} before verifying it.");
        }

        Status = LabResultStatus.Verified;
        VerifiedAt = at;
        VerifiedBy = automatic ? null : by;
        AutoValidated = automatic;
        return Result.Success();
    }

    /// <summary>
    /// True when the analyser's result came for a tube whose number may have been mistyped (the notice in
    /// <see cref="HeldReasons"/>): it is verified only on its own sheet, with the notice in front of the pathologist. The
    /// notice is about the tube, so it stays when a value is typed in again; and every other result entered on that tube
    /// needs the same acknowledgement (<c>LabResultService</c> flags them), among them the ones HC360 calculates from it.
    /// </summary>
    public bool CarriesTubeNumberNotice => HeldReasons.Any(AutoValidationPolicy.IsTubeNumberNotice);

    /// <summary>
    /// True when a lab user put the analyser's result on this test from the unmatched results (the reasons in
    /// <see cref="HeldReasons"/>, <see cref="AssignedResults"/>): a person, not the tube number, chose where it went, and the
    /// analyser may have named another patient for it. Like the tube-number notice, it is verified only on its own sheet,
    /// never in bulk. A value typed in again replaces the analyser's, and why a person chose the test goes with it; the
    /// doubt about the sample (another patient named, a tube number that does not check) stays, so this stays true.
    /// </summary>
    public bool AssignedFromUnmatched => AssignedResults.AssignedByHand(HeldReasons);

    /// <summary>An analyser result left for a person: why the auto-validation rules did not verify it.</summary>
    public void HoldForReview(IEnumerable<string> reasons) => HeldReasons = [.. reasons];

    /// <summary>
    /// Adds why a person verifies this result to the reasons it holds, keeping those it holds already: a result put on its
    /// test by hand keeps the notice about its tube's number that its entry kept, with why a person chose the test.
    /// </summary>
    public void AddHeldReasons(IEnumerable<string> reasons) => HeldReasons = [.. HeldReasons, .. reasons.Where(r => !HeldReasons.Contains(r))];

    /// <summary>
    /// The analyser that gave the value withdrew it (posted in error, deleted), before it was verified: the value stops
    /// being a result. The test is pending again, to be run again or entered by hand, with <paramref name="why"/> for the
    /// bench; the audit trail keeps the value. False, changing nothing, when the test holds no value of that analyser's:
    /// none yet, one typed in or from another analyser, or a verified one (a person checks that instead).
    /// </summary>
    public bool Withdraw(string instrumentCode, string why)
    {
        if (Status != LabResultStatus.Entered || !string.Equals(InstrumentCode, instrumentCode, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        ClearEntry();
        HeldReasons = [why];
        return true;
    }

    /// <summary>
    /// A result HC360 calculates (<see cref="Rules.CalculatedResults"/>) that cannot be calculated now, with why for whoever
    /// enters it: the value calculated before goes, verified or not (its inputs changed), and the test is pending again;
    /// the audit trail keeps the value. On a test with no value yet, only says why.
    /// </summary>
    public void LeaveUncalculated(string why)
    {
        if (Status != LabResultStatus.Pending)
        {
            ClearEntry();
        }

        HeldReasons = [why];
    }

    /// <summary>Everything an entry set goes with it, as on a test that never had a value; the method stays the test's.</summary>
    private void ClearEntry()
    {
        ValueText = null;
        NumericValue = null;
        Flag = null;
        ReferenceText = null;
        PreviousValue = null;
        PreviousResultAt = null;
        DeltaPercent = null;
        DeltaExceeded = false;
        Remarks = null;
        Organism = null;
        ColonyCount = null;
        InstrumentCode = null;
        InstrumentUnit = null;
        InstrumentFlags = null;
        InstrumentStatus = null;
        InstrumentComment = null;
        InstrumentValue = null;
        Status = LabResultStatus.Pending;
        EnteredAt = null;
        EnteredBy = null;
        VerifiedAt = null;
        VerifiedBy = null;
        AutoValidated = false;
    }

    /// <summary>
    /// Adds what an analyser said of the test (it could not obtain a result, say) to what whoever enters or verifies it
    /// sees. False when the result is verified, or says it already.
    /// </summary>
    public bool Note(string note)
    {
        if (Status == LabResultStatus.Verified || HeldReasons.Contains(note))
        {
            return false;
        }

        HeldReasons = [.. HeldReasons, note];
        return true;
    }

    /// <summary>
    /// The value the analyser sent now, from the same analyser and with the same unit, flags, status and comment: the
    /// message sent again (its acknowledgement was lost), which changes nothing.
    /// </summary>
    public bool HoldsReading(ResultCapture capture) =>
        HoldsValue(capture)
        && string.Equals(InstrumentCode, capture.InstrumentCode, StringComparison.OrdinalIgnoreCase)
        && InstrumentUnit == capture.Reading?.Unit
        && InstrumentFlags == capture.Reading?.Flags
        && InstrumentStatus == capture.Reading?.Status
        && InstrumentComment == capture.Reading?.Comment;

    /// <summary>The same value as printed (and, for a number, as stored), whoever gave it.</summary>
    public bool HoldsValue(ResultCapture capture) =>
        ValueText == capture.Value.ValueText && NumericValue == capture.Value.NumericValue;

    /// <summary>Sends a verified (not yet released) result back for correction or a rerun.</summary>
    public Result Reopen()
    {
        if (Status != LabResultStatus.Verified)
        {
            return Error.Rule("lab.result_not_verified", $"{TestName} is not verified.");
        }

        Status = LabResultStatus.Entered;
        VerifiedAt = null;
        VerifiedBy = null;
        AutoValidated = false;
        return Result.Success();
    }

    /// <summary>
    /// Corrects a verified, released result. The amending pathologist becomes the verifier; the caller records the
    /// old and new values in the report's amendment history.
    /// </summary>
    public Result Amend(ResultCapture capture, Guid? by, DateTimeOffset at)
    {
        if (Status != LabResultStatus.Verified)
        {
            return Error.Rule("lab.result_not_verified", $"{TestName} is not verified; correct it through result entry instead.");
        }

        Apply(capture);
        VerifiedAt = at;
        VerifiedBy = by;
        AutoValidated = false;
        return Result.Success();
    }

    /// <summary>Printable value with its unit, used in amendment notes and alerts.</summary>
    public string Describe() =>
        ValueText is null ? "(no value)"
        : string.IsNullOrEmpty(Unit) ? ValueText
        : $"{ValueText} {Unit}";

    private void Apply(ResultCapture capture)
    {
        ValueText = capture.Value.ValueText;
        NumericValue = capture.Value.NumericValue;
        Flag = capture.Value.Flag;
        ReferenceText = capture.Value.ReferenceText;
        PreviousValue = capture.Delta.PreviousValue;
        PreviousResultAt = capture.Delta.PreviousAt;
        DeltaPercent = capture.Delta.Percent;
        DeltaExceeded = capture.Delta.Exceeded;
        Remarks = capture.Remarks;
        Organism = capture.Organism;
        ColonyCount = capture.ColonyCount;
        Method = capture.Method ?? Method;
        InstrumentCode = capture.InstrumentCode;

        // What the analyser said describes its own value only: a value typed in, or amended, carries none of it.
        InstrumentUnit = capture.Reading?.Unit;
        InstrumentFlags = capture.Reading?.Flags;
        InstrumentStatus = capture.Reading?.Status;
        InstrumentComment = capture.Reading?.Comment;
        InstrumentValue = ResultType == LabResultType.Options
                          && capture.Reading?.Value?.Trim() is { Length: > 0 } sent
                          && !string.Equals(sent, capture.Value.ValueText, StringComparison.OrdinalIgnoreCase)
            ? sent[..Math.Min(sent.Length, InstrumentValueLength)]
            : null;

        // Why the analyser's run may belong to another tube or patient stays: the tube-number notice, and the doubt an
        // analyser's message put on the test by hand raised (it named another patient for the sample, or was given a tube
        // number that does not check). The doubt is about the tube, not about the value, so a value typed in again does not
        // settle it. The other reasons were about the value that is gone, why a person chose the test for it among them.
        HeldReasons = [.. HeldReasons.Where(r => AutoValidationPolicy.IsTubeNumberNotice(r) || AssignedResults.IsSampleDoubt(r))];
    }
}

/// <summary>Antibiotic susceptibility for a culture result (CLSI interpretation, optional MIC).</summary>
public sealed class LabSusceptibility : AuditableEntity
{
    public Guid LabResultId { get; set; }
    public string Antibiotic { get; set; } = string.Empty;
    public SusceptibilityInterpretation Interpretation { get; set; }

    /// <summary>Minimum inhibitory concentration as reported ("≤0.25 µg/mL"); null for disc diffusion.</summary>
    public string? Mic { get; set; }

    public int DisplayOrder { get; set; }
}
