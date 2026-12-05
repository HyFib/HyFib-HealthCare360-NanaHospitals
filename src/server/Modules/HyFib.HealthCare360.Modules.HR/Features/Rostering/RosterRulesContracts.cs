using HyFib.HealthCare360.Modules.HR.Domain;

namespace HyFib.HealthCare360.Modules.HR.Features.Rostering;

/// <summary>
/// A facility's roster rules for everyone (<see cref="Scope"/> "default") or for a staff category: <see cref="IsSet"/> when the
/// facility set them, otherwise the rules it falls back to. <see cref="Version"/> is null until they are set.
/// </summary>
public sealed record RosterRulesDto(
    string Scope,
    StaffCategory? Category,
    bool IsSet,
    int MinimumRestHours,
    RuleSeverity RestSeverity,
    int? MaxHoursPerDay,
    RuleSeverity DailySeverity,
    int? MaxHoursPerWeek,
    RuleSeverity WeeklySeverity,
    int? MaxConsecutiveNights,
    RuleSeverity NightsSeverity,
    RuleSeverity LeaveSeverity,
    RuleSeverity RegistrationSeverity,
    uint? Version);

/// <summary>Sets roster rules; an empty limit is not checked. The first save creates them (no version), later ones send it.</summary>
public sealed record SaveRosterRulesRequest(
    int MinimumRestHours,
    RuleSeverity RestSeverity,
    int? MaxHoursPerDay,
    RuleSeverity DailySeverity,
    int? MaxHoursPerWeek,
    RuleSeverity WeeklySeverity,
    int? MaxConsecutiveNights,
    RuleSeverity NightsSeverity,
    RuleSeverity LeaveSeverity,
    RuleSeverity RegistrationSeverity,
    uint? Version);

public sealed class SaveRosterRulesRequestValidator : AbstractValidator<SaveRosterRulesRequest>
{
    public SaveRosterRulesRequestValidator()
    {
        RuleFor(x => x.MinimumRestHours).InclusiveBetween(0, 24);
        RuleFor(x => x.MaxHoursPerDay).InclusiveBetween(1, 24);
        RuleFor(x => x.MaxHoursPerWeek).InclusiveBetween(1, 7 * 24);
        RuleFor(x => x.MaxConsecutiveNights).InclusiveBetween(1, RosterRules.MaxNightsLimit);
        RuleFor(x => x.RestSeverity).IsInEnum();
        RuleFor(x => x.DailySeverity).IsInEnum();
        RuleFor(x => x.WeeklySeverity).IsInEnum();
        RuleFor(x => x.NightsSeverity).IsInEnum();
        RuleFor(x => x.LeaveSeverity).IsInEnum();
        RuleFor(x => x.RegistrationSeverity).IsInEnum();
    }
}
