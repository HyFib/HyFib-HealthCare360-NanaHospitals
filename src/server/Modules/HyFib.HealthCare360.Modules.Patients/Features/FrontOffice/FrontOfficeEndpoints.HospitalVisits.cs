using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Numbering;

namespace HyFib.HealthCare360.Modules.Patients.Features.FrontOffice;

/// <summary>Someone who came to meet the management, or for repair work.</summary>
/// <param name="PersonToMeet">Whom they came to meet; for a repair, who called or met them.</param>
/// <param name="Purpose">Why they came; for a repair, what needs repair.</param>
/// <param name="Location">Where in the hospital; needed for a repair.</param>
public sealed record RecordHospitalVisitRequest(
    VisitorKind Kind, string VisitorName, string? Organisation, string? Phone, string? PersonToMeet, string? Purpose, string? Location,
    string? IdProofType, string? IdProofNumber, int ValidHours);

/// <param name="Finished">False when the work is not finished and someone has to come again.</param>
public sealed record FinishRepairRequest(string WorkDone, bool? Finished);

public sealed class RecordHospitalVisitRequestValidator : AbstractValidator<RecordHospitalVisitRequest>
{
    public RecordHospitalVisitRequestValidator()
    {
        RuleFor(x => x.Kind).Must(kind => kind is VisitorKind.Management or VisitorKind.Repair)
            .WithMessage("Choose a management visit or repair work. A patient's visitor gets a visitor pass.");
        RuleFor(x => x.VisitorName).NotEmpty().SafeText(200);
        RuleFor(x => x.Organisation).SafeText(200);
        RuleFor(x => x.Phone).PhoneNumber();
        RuleFor(x => x.PersonToMeet).SafeText(200);
        RuleFor(x => x.PersonToMeet).NotEmpty().When(x => x.Kind == VisitorKind.Management).WithMessage("Enter whom they came to meet.");
        RuleFor(x => x.Purpose).SafeText(200);
        RuleFor(x => x.Purpose).NotEmpty().When(x => x.Kind == VisitorKind.Management).WithMessage("Enter why they came.");
        RuleFor(x => x.Purpose).NotEmpty().When(x => x.Kind == VisitorKind.Repair).WithMessage("Enter what needs repair.");
        RuleFor(x => x.Location).SafeText(128);
        RuleFor(x => x.Location).NotEmpty().When(x => x.Kind == VisitorKind.Repair).WithMessage("Enter where in the hospital the work is.");
        RuleFor(x => x.IdProofType).SafeText(64);
        RuleFor(x => x.IdProofNumber).SafeText(32);
        RuleFor(x => x.ValidHours).InclusiveBetween(1, 24 * 7);
    }
}

public sealed class FinishRepairRequestValidator : AbstractValidator<FinishRepairRequest>
{
    public FinishRepairRequestValidator()
    {
        RuleFor(x => x.WorkDone).NotEmpty().WithMessage("Enter what was done.").SafeText(1000);
        RuleFor(x => x.Finished).NotNull().WithMessage("Say whether the work is finished.");
    }
}

/// <summary>Visits to the management and for repair work, kept in the same register as the visitor passes.</summary>
internal static partial class FrontOfficeEndpoints
{
    private static async Task<IResult> RecordHospitalVisit(
        RecordHospitalVisitRequest request, HospitalDbContext db, INumberSeries numbers, ICurrentUser user, TimeProvider time, CancellationToken ct)
    {
        if (user.FacilityId is not { } facilityId)
        {
            return Error.Rule("facility.required", "Select a facility first.").ToProblem();
        }

        var now = time.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var pass = new VisitorPass
        {
            FacilityId = facilityId,
            PassNumber = await numbers.NextAsync(PatientsNumberSeries.VisitorPass, facilityId, ct),
            Kind = request.Kind,
            VisitorName = request.VisitorName.Trim(),
            Organisation = Entered(request.Organisation),
            Phone = Phone.Normalize(request.Phone),
            PersonToMeet = Entered(request.PersonToMeet),
            Purpose = Entered(request.Purpose),
            Location = Entered(request.Location),
            IdProofType = Entered(request.IdProofType),
            IdProofLast4 = LastFour(request.IdProofNumber),
            ValidFrom = now,
            ValidUntil = now.AddHours(request.ValidHours),
            Status = VisitorPassStatus.Active,
        };
        db.Add(pass);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return TypedResults.Created($"/api/v1/front-office/visitor-passes/{pass.Id}", new { pass.Id, pass.PassNumber, pass.ValidUntil });
    }

    private static async Task<IResult> FinishRepair(Guid id, FinishRepairRequest request, HospitalDbContext db, TimeProvider time, CancellationToken ct)
    {
        var pass = await db.Set<VisitorPass>().FirstOrDefaultAsync(v => v.Id == id, ct);
        if (pass is null)
        {
            return Error.NotFound(nameof(VisitorPass), id).ToProblem();
        }

        var done = pass.FinishRepair(request.WorkDone, request.Finished == true, time.GetUtcNow());
        if (done.IsFailure)
        {
            return done.Error!.ToProblem();
        }

        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    private static string? Entered(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>The last four characters of an ID number: the rest is never kept.</summary>
    private static string? LastFour(string? number)
    {
        var normalized = string.IsNullOrWhiteSpace(number) ? string.Empty : Masking.Normalize(number);
        return normalized.Length == 0 ? null : normalized[^Math.Min(4, normalized.Length)..];
    }

    /// <summary>When a day of the hospital's calendar begins, in UTC.</summary>
    private static DateTimeOffset StartOfHospitalDay(DateOnly day)
    {
        var start = day.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(start, HospitalTimeZone.Zone.GetUtcOffset(start)).ToUniversalTime();
    }
}
