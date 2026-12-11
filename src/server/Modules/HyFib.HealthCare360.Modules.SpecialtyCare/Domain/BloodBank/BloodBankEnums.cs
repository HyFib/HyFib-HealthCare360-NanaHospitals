namespace HyFib.HealthCare360.Modules.SpecialtyCare.Domain.BloodBank;

public enum BloodComponentType
{
    WholeBlood = 0,

    /// <summary>Packed red blood cells.</summary>
    PRBC,

    /// <summary>Fresh frozen plasma.</summary>
    FFP,

    /// <summary>Random-donor platelet concentrate.</summary>
    PlateletConcentrate,
    Cryoprecipitate,
}

public enum BloodUnitStatus
{
    /// <summary>Collected/prepared but grouping and TTI screening are not complete: must not be issued.</summary>
    Quarantine = 0,
    Available,

    /// <summary>Cross-matched compatible and held for one blood request.</summary>
    Reserved,
    Issued,
    Discarded,
    Expired,
}

public enum TtiResult
{
    Pending = 0,
    NonReactive,
    Reactive,
}

public enum DonationType
{
    Voluntary = 0,

    /// <summary>A relative/friend donating to replace blood used by a patient.</summary>
    Replacement,
}

/// <summary>Number of satellite bags, which limits the components that can be separated.</summary>
public enum BloodBagType
{
    Single = 0,
    Double,
    Triple,
    Quadruple,
}

public enum DonationStatus
{
    Collected = 0,
    Separated,
    Discarded,
}

public enum DonorEligibilityOutcome
{
    Eligible = 0,
    TemporarilyDeferred,
    PermanentlyDeferred,
}

public enum BloodRequestUrgency
{
    Routine = 0,
    Urgent,

    /// <summary>Life-threatening bleeding: allows authorised release of uncross-matched O Rh(D)-negative red cells / AB plasma.</summary>
    Emergency,
}

/// <summary>How far the bedside may rely on the patient's group a unit's request goes on (<see cref="BloodRequest.StandingGiven"/>).</summary>
public enum PatientGroupStanding
{
    /// <summary>The blood bank has not grouped the request's sample (blood released in an emergency only).</summary>
    NotGrouped = 0,

    /// <summary>Confirmed on two samples, agreeing with the patient's group on record, or where the facility does not apply the two-sample rule.</summary>
    Grouped,

    /// <summary>No group on record and the second sample not grouped yet: the group rests on one sample (the doctor's override).</summary>
    OneSample,

    /// <summary>Samples of the patient disagree on it: possible wrong blood in a tube.</summary>
    SamplesDisagree,
}

public enum BloodRequestStatus
{
    /// <summary>Awaiting the patient's sample and blood-bank grouping.</summary>
    Pending = 0,
    InProcess,

    /// <summary>All requested units are cross-matched and reserved.</summary>
    Ready,
    PartiallyIssued,
    Issued,
    Cancelled,

    /// <summary>Ended with some of the units requested issued and the rest not to come (<see cref="BloodRequest.Close"/>).</summary>
    Closed,
}

public enum CrossmatchMethod
{
    ImmediateSpin = 0,

    /// <summary>Indirect antiglobulin (AHG/Coombs) cross-match.</summary>
    AntiHumanGlobulin,
    GelCard,
    Electronic,
}

public enum CrossmatchResult
{
    Compatible = 0,
    Incompatible,
}

public enum ReactionSymptom
{
    Fever = 0,
    ChillsRigors,
    Urticaria,
    Itching,
    Flushing,
    Dyspnoea,
    Wheeze,
    Hypotension,
    Hypertension,
    Tachycardia,
    ChestPain,
    BackPain,
    Haemoglobinuria,
    Oliguria,
    NauseaVomiting,
    Other,
}

/// <summary>Classification used by the Haemovigilance Programme of India (HvPI).</summary>
public enum ReactionType
{
    Unclassified = 0,
    FebrileNonHaemolytic,
    AllergicMinor,
    Anaphylactic,
    AcuteHaemolytic,
    DelayedHaemolytic,
    TransfusionAssociatedCirculatoryOverload,
    TransfusionRelatedAcuteLungInjury,
    BacterialContamination,
    Hypotensive,
    Other,
}

public enum ReactionSeverity
{
    Mild = 0,
    Moderate,
    Severe,
    LifeThreatening,
    Death,
}

/// <summary>
/// How sure the blood bank is that the transfusion caused the reaction (ISBT and the Haemovigilance Programme of India),
/// weakest to strongest; a reaction is reported to haemovigilance while it is at least possible.
/// </summary>
public enum ReactionImputability
{
    /// <summary>Not yet assessed by the blood bank (the ward reports only what it saw).</summary>
    NotAssessed = 0,
    Excluded,
    Unlikely,
    Possible,
    Probable,
    Definite,
}

public enum ReactionStatus
{
    Reported = 0,
    UnderInvestigation,
    Closed,
}

/// <summary>Where a unit's transfusion stands, from the bedside check on.</summary>
public enum TransfusionStatus
{
    /// <summary>Checked at the bedside by two staff and started.</summary>
    InProgress = 0,

    /// <summary>Given in full, or as much as was ordered.</summary>
    Completed,

    /// <summary>Stopped before the end: a reaction, or another reason the staff gave.</summary>
    Stopped,
}

/// <summary>When a set of observations was taken during a transfusion (BSH 2017: before, at 15 minutes, at the end).</summary>
public enum TransfusionObservationKind
{
    /// <summary>Before the start, as part of the bedside check.</summary>
    Baseline = 0,

    /// <summary>About 15 minutes after the start, when severe reactions usually show.</summary>
    FifteenMinutes,

    /// <summary>Any later set while it runs.</summary>
    Later,

    /// <summary>At the end, or when it was stopped.</summary>
    End,
}
