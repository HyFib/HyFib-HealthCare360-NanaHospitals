using HyFib.HealthCare360.Modules.HR.Domain;

namespace HyFib.HealthCare360.Modules.HR.Features.Rostering;

public sealed record RotationPatternDto(Guid Id, string Name, IReadOnlyList<string> Steps, bool IsActive, uint Version);

/// <summary>A rotation's name and steps (shift codes, or OFF for a week off); edits send the version shown.</summary>
public sealed record SaveRotationPatternRequest(string Name, IReadOnlyList<string> Steps, bool IsActive = true, uint? Version = null);

/// <param name="EmployeeId">Someone of the period's department (anyone of the facility's, for a whole-facility period).</param>
/// <param name="StartStep">The step they work on the first day the rotation fills (0 for the first).</param>
public sealed record RotationMemberInput(Guid EmployeeId, int StartStep);

/// <summary>
/// Fills a draft period with a rotation: every day from <see cref="From"/> to <see cref="To"/> (the whole period when empty)
/// for each member. Days already planned are kept unless <see cref="Overwrite"/>.
/// </summary>
public sealed record ApplyRotationRequest(Guid PatternId, IReadOnlyList<RotationMemberInput> Members, DateOnly? From = null, DateOnly? To = null, bool Overwrite = false);

public sealed class SaveRotationPatternRequestValidator : AbstractValidator<SaveRotationPatternRequest>
{
    public SaveRotationPatternRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().SafeText(120);
        RuleFor(x => x.Steps).NotEmpty().Must(s => s.Count <= RotationPattern.MaxSteps)
            .WithMessage($"A rotation has at most {RotationPattern.MaxSteps} steps.");
        RuleForEach(x => x.Steps).NotEmpty().MaximumLength(16).Must(s => s.Trim().All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_'))
            .WithMessage($"Each step is a shift code or {RotationGenerator.OffCode}.");
    }
}

public sealed class ApplyRotationRequestValidator : AbstractValidator<ApplyRotationRequest>
{
    public const int MaxMembers = 100;

    public ApplyRotationRequestValidator()
    {
        RuleFor(x => x.PatternId).NotEmpty();
        RuleFor(x => x.Members).NotEmpty().Must(m => m.Count <= MaxMembers).WithMessage($"Apply a rotation to at most {MaxMembers} staff at a time.");
        RuleForEach(x => x.Members).ChildRules(member =>
        {
            member.RuleFor(m => m.EmployeeId).NotEmpty();
            member.RuleFor(m => m.StartStep).InclusiveBetween(0, RotationPattern.MaxSteps - 1);
        });
        RuleFor(x => x.To).GreaterThanOrEqualTo(x => x.From).When(x => x.From is not null && x.To is not null)
            .WithMessage("The rotation must end on or after the day it starts.");
    }
}
