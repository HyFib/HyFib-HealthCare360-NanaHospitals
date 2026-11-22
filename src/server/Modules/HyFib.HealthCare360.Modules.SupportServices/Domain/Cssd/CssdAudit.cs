namespace HyFib.HealthCare360.Modules.SupportServices.Domain.Cssd;

/// <summary>The audit entries of CSSD's clinical overrides.</summary>
public static class CssdAudit
{
    /// <summary>
    /// A load released early (<see cref="SterilizationLoad.ReleaseEarly"/>), audited at Critical as an override of a clinical
    /// block is: what held it, the clinical reason, and the indicators it went out on.
    /// </summary>
    public static AuditEntry EarlyRelease(SterilizationLoad load, ReleaseHold overridden) =>
        new(AuditCategories.Clinical, "cssd.release_early",
            $"Load {load.CycleNumber} on {load.SterilizerName} released early ({Words(load.EarlyRelease)}): {load.EarlyReleaseReason}")
        {
            EntityType = nameof(SterilizationLoad),
            EntityId = load.Id.ToString(),
            Severity = AuditSeverity.Critical,
            Details = new
            {
                Held = overridden.Code,
                HeldBecause = overridden.Message,
                Kind = load.EarlyRelease,
                Reason = load.EarlyReleaseReason,
                load.SterilizerName,
                load.ContainsImplants,
                load.CarriesBiologicalIndicator,
                load.ChemicalIndicator,
                load.Class5Integrator,
                load.BiologicalIndicator,
                Packs = load.Packs.Count,
            },
        };

    /// <summary>
    /// An implant set unmarked: new loads of it go out on their chemical indicator, an override of a clinical block, so it is
    /// audited at Critical with its reason.
    /// </summary>
    public static AuditEntry ImplantSetUnmarked(InstrumentSet set, string reason) =>
        new(AuditCategories.Clinical, "cssd.implant_set_unmarked", $"Instrument set {set.Code} {set.Name} unmarked as an implant set: {reason.Trim()}")
        {
            EntityType = nameof(InstrumentSet),
            EntityId = set.Id.ToString(),
            Severity = AuditSeverity.Critical,
            Details = new { set.Code, set.Name, Reason = reason.Trim() },
        };

    private static string Words(EarlyReleaseKind? kind) => kind switch
    {
        EarlyReleaseKind.BeforeBiologicalIndicator => "before its biological indicator result",
        EarlyReleaseKind.BiologicalIndicatorOverdue => "with the sterilizer's biological indicator test overdue",
        _ => "on the rules",
    };
}
