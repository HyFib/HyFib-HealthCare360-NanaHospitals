using HyFib.HealthCare360.Modules.HR.Domain;

namespace HyFib.HealthCare360.Modules.HR.Features.Rostering;

/// <summary>A department's minimum staff of a category on a shift.</summary>
public sealed record CoverageMinimumDto(
    Guid Id,
    Guid DepartmentId,
    string? DepartmentName,
    Guid ShiftId,
    string? ShiftCode,
    StaffCategory Category,
    int Minimum,
    uint Version);

/// <summary>Sets the fewest staff of <see cref="Category"/> the department needs on the shift every day.</summary>
public sealed record CreateCoverageMinimumRequest(Guid DepartmentId, Guid ShiftId, StaffCategory Category, int Minimum);

/// <summary>Changes a minimum, at the version shown.</summary>
public sealed record UpdateCoverageMinimumRequest(int Minimum, uint Version);

/// <summary>A minimum on a day: the staff who count toward it (<see cref="Rostered"/>) against <see cref="Required"/>.</summary>
public sealed record CoverageDayDto(
    DateOnly Date,
    Guid DepartmentId,
    string? DepartmentName,
    Guid ShiftId,
    string ShiftCode,
    StaffCategory Category,
    int Required,
    int Rostered)
{
    public bool IsShort => Rostered < Required;
}

public sealed class CreateCoverageMinimumRequestValidator : AbstractValidator<CreateCoverageMinimumRequest>
{
    public CreateCoverageMinimumRequestValidator()
    {
        RuleFor(x => x.DepartmentId).NotEmpty();
        RuleFor(x => x.ShiftId).NotEmpty();
        RuleFor(x => x.Category).IsInEnum();
        RuleFor(x => x.Minimum).InclusiveBetween(1, CoverageMinimum.MaxStaff);
    }
}

public sealed class UpdateCoverageMinimumRequestValidator : AbstractValidator<UpdateCoverageMinimumRequest>
{
    public UpdateCoverageMinimumRequestValidator()
    {
        RuleFor(x => x.Minimum).InclusiveBetween(1, CoverageMinimum.MaxStaff);
        RuleFor(x => x.Version).GreaterThan(0u).WithMessage("Send the version of the minimum you are changing.");
    }
}
