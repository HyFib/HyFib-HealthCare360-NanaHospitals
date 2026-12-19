using HyFib.HealthCare360.Platform.Numbering;

namespace HyFib.HealthCare360.Modules.HR;

/// <summary>The numbers the HR module issues (administrators set their formats under Hospital setup).</summary>
public static class HRNumberSeries
{
    /// <summary>
    /// Employee codes: the facility code, 00 and three digits, e.g. NH00042 (Nana Hospitals asked for NH00 and three
    /// digits, Dec 2026); past 999 the running number grows, NH001000. Codes issued before as {FAC}EMP{SEQ:5} (NHEMP00042)
    /// are kept (<see cref="Seed.HrSeeder.UpgradeEmployeeCodesAsync"/>). The canteen's staff credit keeps codes in 20
    /// characters, so they may not be longer.
    /// </summary>
    public static NumberSeriesDefinition Employee { get; } =
        new("hr.employee", "Employee code", "Human resources", "{FAC}00{SEQ:3}", NumberResetPolicy.Never, MaxLength: 20);

    internal static IEnumerable<NumberSeriesDefinition> All { get; } = [Employee];
}
