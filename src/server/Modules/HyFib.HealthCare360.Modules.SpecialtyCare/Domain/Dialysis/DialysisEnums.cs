namespace HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Dialysis;

/// <summary>
/// Blood-borne virus status used to segregate dialysis machines. A co-infected patient is assigned the dedication
/// chosen by the nephrologist (usually HBsAg, the most transmissible in dialysis units). The values are stored by name, so
/// none is renamed.
/// </summary>
public enum SeroStatus
{
    Negative = 0,
    HBsAg,
    HCV,
    HIV,

    /// <summary>
    /// No infection status on record yet: a status comes only with the lab result that supports it (<c>InfectionStatusService</c>),
    /// never by default. Such a patient is dialysed only on a machine dedicated to patients awaiting serology.
    /// </summary>
    AwaitingSerology,
}

public enum VascularAccessType
{
    /// <summary>Arteriovenous fistula.</summary>
    AVF = 0,

    /// <summary>Arteriovenous graft.</summary>
    AVG,

    /// <summary>Tunnelled or temporary haemodialysis catheter.</summary>
    Catheter,
}

public enum DialysisShift
{
    Morning = 0,
    Afternoon,
    Evening,
    Night,
}

public enum DialysisMachineStatus
{
    Available = 0,
    InUse,
    Maintenance,
    Retired,
}

public enum DialysisSessionStatus
{
    Scheduled = 0,
    InProgress,
    Completed,
    Cancelled,

    /// <summary>The patient did not come (tracked separately because missed dialysis is a clinical risk).</summary>
    Missed,
}

public enum DialyzerReusePolicy
{
    SingleUse = 0,
    Reuse,
}

public enum DialysisComplication
{
    Hypotension = 0,
    MuscleCramps,
    NauseaVomiting,
    Headache,
    ChestPain,
    FeverRigors,
    Arrhythmia,
    AccessBleeding,
    CircuitClotting,
    Hypoglycaemia,
    Other,
}

/// <summary>Where a doctor's EMR order for dialysis stands (<see cref="DialysisOrder"/>). Stored by name.</summary>
public enum DialysisOrderStatus
{
    /// <summary>Sessions are still to be booked or given.</summary>
    Open = 0,

    /// <summary>The sessions ordered were all given; the order line is completed.</summary>
    Completed,

    /// <summary>The order line was cancelled in the EMR.</summary>
    Cancelled,
}
