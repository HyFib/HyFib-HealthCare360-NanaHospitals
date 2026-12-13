using System.Linq.Expressions;
using FluentValidation;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Documents;
using HyFib.HealthCare360.Platform.Files;
using HyFib.HealthCare360.Platform.Http;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Localization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.Platform.Settings;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace HyFib.HealthCare360.Platform.Organization;

public sealed record FacilityDto(
    Guid Id, string Code, string Name, string? LegalName, Address Address, string? Phone, string? Email, string? Website,
    string? Gstin, string? Pan, string? RegistrationNumber, string? NabhNumber, string? HfrId, string TimeZone, string Currency,
    Guid? LogoFileId, string? LetterheadNote, bool IsActive, uint Version);

public sealed record SaveFacilityRequest(
    string Code, string Name, string? LegalName, Address? Address, string? Phone, string? Email, string? Website, string? Gstin,
    string? Pan, string? RegistrationNumber, string? NabhNumber, string? HfrId, string? LetterheadNote, Guid? LogoFileId, bool IsActive, uint? Version);

/// <summary>The letterhead details being edited, to preview before they are saved.</summary>
public sealed record LetterheadPreviewRequest(
    string? Name, string? LegalName, Address? Address, string? Phone, string? Email, string? Website, string? Gstin, string? Pan,
    string? RegistrationNumber, string? NabhNumber, string? LetterheadNote, Guid? LogoFileId);

public sealed record DepartmentDto(
    Guid Id, Guid FacilityId, string Code, string Name, DepartmentKind Kind, Guid? SpecialtyId, Guid? HeadPractitionerId,
    string? Location, string? Phone, string? TokenPrefix, int DisplayOrder, bool IsActive, uint Version);

public sealed record SaveDepartmentRequest(
    string Code, string Name, DepartmentKind Kind, Guid? SpecialtyId, Guid? HeadPractitionerId, string? Location, string? Phone,
    string? TokenPrefix, int DisplayOrder, bool IsActive, uint? Version);

public sealed record SpecialtyDto(Guid Id, string Code, string Name, string? Description, bool IsActive, uint Version);

public sealed record SaveSpecialtyRequest(string Code, string Name, string? Description, bool IsActive, uint? Version);

/// <param name="LinkedAccounts">On a single practitioner's read: the staff accounts that sign as them.</param>
/// <param name="PendingIdentity">On a single practitioner's read: a registration number, HPR ID or signature waiting for a second administrator.</param>
/// <param name="PendingFee">On a single practitioner's read: consultation fees waiting for someone who approves prices.</param>
public sealed record PractitionerDto(
    Guid Id, string Code, string Title, string FirstName, string? LastName, string DisplayName, Gender Gender, string? Qualification,
    string? RegistrationCouncil, string? RegistrationNumber, string? HprId, Guid? SpecialtyId, string? SpecialtyName, Guid? DepartmentId, string? DepartmentName,
    PractitionerKind Kind, string? Phone, string? Email, decimal ConsultationFeeNew, decimal ConsultationFeeFollowUp, int FollowUpValidityDays,
    IReadOnlyList<string> Languages, string? Bio, Guid? PhotoFileId, Guid? SignatureFileId, bool AvailableForOnlineBooking,
    bool AvailableForTelehealth, IReadOnlyList<Guid> FacilityIds, bool IsActive, uint Version,
    IReadOnlyList<string>? LinkedAccounts = null, PendingPractitionerIdentity? PendingIdentity = null, PendingPractitionerFee? PendingFee = null,
    PractitionerHprCheckDto? HprCheck = null);

public sealed record SavePractitionerRequest(
    string Code, string Title, string FirstName, string? LastName, Gender Gender, string? Qualification, string? RegistrationCouncil,
    string? RegistrationNumber, string? HprId, Guid? SpecialtyId, Guid? DepartmentId, PractitionerKind Kind, string? Phone, string? Email,
    decimal ConsultationFeeNew, decimal ConsultationFeeFollowUp, int FollowUpValidityDays, IReadOnlyList<string>? Languages, string? Bio,
    Guid? PhotoFileId, Guid? SignatureFileId, bool AvailableForOnlineBooking, bool AvailableForTelehealth, IReadOnlyList<Guid>? FacilityIds,
    bool IsActive, uint? Version, bool TakeOutOfUseAnyway = false);

/// <param name="PendingPrice">The price terms waiting for a second person (maker-checker), on a single service's read.</param>
/// <param name="NeedsNoSurgicalCounts">
/// An operation the hospital has marked as needing no swab, needle or instrument counts: the WHO Sign-out may mark them not
/// applicable. Off for every other service: counts are required.
/// </param>
public sealed record ServiceItemDto(
    Guid Id, string Code, string Name, string? ShortName, ServiceCategory Category, Guid? DepartmentId, decimal BasePrice, decimal TaxRate,
    string? SacCode, bool IsDiscountAllowed, bool IsPriceEditable, string? Description, bool IsActive, uint Version,
    IReadOnlyDictionary<string, string> LocalNames, PendingServicePrice? PendingPrice = null, bool NeedsNoSurgicalCounts = false);

/// <param name="Reason">Why the price changes, for the person who approves it.</param>
/// <param name="NeedsNoSurgicalCounts">Mark an operation as needing no counts; left out, the setting stands (a new service needs counts).</param>
public sealed record SaveServiceItemRequest(
    string Code, string Name, string? ShortName, ServiceCategory Category, Guid? DepartmentId, decimal BasePrice, decimal TaxRate,
    string? SacCode, bool IsDiscountAllowed, bool IsPriceEditable, string? Description, bool IsActive, uint? Version,
    IReadOnlyDictionary<string, string>? LocalNames = null, string? Reason = null, bool? NeedsNoSurgicalCounts = null);

/// <summary>A language a service may be named in, and whether it is the local language of an active facility.</summary>
public sealed record LocalLanguageItem(string Code, string Name, bool AtFacility);

/// <summary>An address as the organisation tables store it: each part within its column, and a 6-digit PIN code.</summary>
public sealed class AddressValidator : AbstractValidator<Address>
{
    public AddressValidator()
    {
        RuleFor(x => x.Line1).SafeText(200);
        RuleFor(x => x.Line2).SafeText(200);
        RuleFor(x => x.City).SafeText(100);
        RuleFor(x => x.District).SafeText(100);
        RuleFor(x => x.State).SafeText(100);
        RuleFor(x => x.State).Must(state => IndianStates.Code(state) is not null).When(x => !string.IsNullOrWhiteSpace(x.State) && InIndia(x))
            .WithMessage("Enter a state or union territory of India, such as Tamil Nadu.");
        RuleFor(x => x.PinCode).PinCode().When(x => !string.IsNullOrWhiteSpace(x.PinCode));
        RuleFor(x => x.Country).SafeText(100);
    }

    /// <summary>An address in India, which is what one with no country is.</summary>
    public static bool InIndia(Address address) =>
        string.IsNullOrWhiteSpace(address.Country) || string.Equals(address.Country.Trim(), "India", StringComparison.OrdinalIgnoreCase);
}

public sealed class SaveFacilityRequestValidator : AbstractValidator<SaveFacilityRequest>
{
    public SaveFacilityRequestValidator()
    {
        RuleFor(x => x.Code).NotEmpty().Matches("^[A-Z]{2,6}$").WithMessage("Use 2–6 capital letters.");
        RuleFor(x => x.Name).NotEmpty().SafeText(200);
        RuleFor(x => x.LegalName).SafeText(200);
        RuleFor(x => x.Address!).SetValidator(new AddressValidator()).When(x => x.Address is not null);
        RuleFor(x => x.Phone).PhoneNumber();
        RuleFor(x => x.Email).MaximumLength(256).EmailAddress().When(x => !string.IsNullOrWhiteSpace(x.Email));
        RuleFor(x => x.Website).SafeText(256).Must(MasterRules.IsWebAddress).When(x => !string.IsNullOrWhiteSpace(x.Website))
            .WithMessage("Enter a web address such as www.nanahospitals.in.");
        RuleFor(x => x.Gstin).Gstin().When(x => !string.IsNullOrWhiteSpace(x.Gstin));
        RuleFor(x => x.Pan).Matches("^[A-Z]{5}[0-9]{4}[A-Z]$").When(x => !string.IsNullOrWhiteSpace(x.Pan)).WithMessage("Enter a valid PAN.");
        RuleFor(x => x.RegistrationNumber).SafeText(64);
        RuleFor(x => x.NabhNumber).SafeText(64);
        RuleFor(x => x.HfrId).SafeText(64);
        RuleFor(x => x.LetterheadNote).SafeText(300);
    }
}

public sealed class LetterheadPreviewRequestValidator : AbstractValidator<LetterheadPreviewRequest>
{
    public LetterheadPreviewRequestValidator()
    {
        RuleFor(x => x.Name).SafeText(200);
        RuleFor(x => x.LegalName).SafeText(200);
        RuleFor(x => x.Address!).SetValidator(new AddressValidator()).When(x => x.Address is not null);
        RuleFor(x => x.Phone).SafeText(32);
        RuleFor(x => x.Email).SafeText(256);
        RuleFor(x => x.Website).SafeText(256);
        RuleFor(x => x.Gstin).SafeText(15);
        RuleFor(x => x.Pan).SafeText(10);
        RuleFor(x => x.RegistrationNumber).SafeText(64);
        RuleFor(x => x.NabhNumber).SafeText(64);
        RuleFor(x => x.LetterheadNote).SafeText(300);
    }
}

public sealed class SaveDepartmentRequestValidator : AbstractValidator<SaveDepartmentRequest>
{
    public SaveDepartmentRequestValidator()
    {
        RuleFor(x => x.Code).NotEmpty().MaximumLength(16).Matches("^[A-Z0-9-]+$").WithMessage("Use capital letters, digits or dashes.");
        RuleFor(x => x.Name).NotEmpty().SafeText(128);
        RuleFor(x => x.Kind).IsInEnum();
        RuleFor(x => x.Location).SafeText(128);
        RuleFor(x => x.Phone).PhoneNumber();
        RuleFor(x => x.TokenPrefix).MaximumLength(4).Matches("^[A-Z]*$").When(x => x.TokenPrefix is not null).WithMessage("Use up to 4 capital letters.");
        RuleFor(x => x.DisplayOrder).InclusiveBetween(0, 9999);
    }
}

public sealed class SaveSpecialtyRequestValidator : AbstractValidator<SaveSpecialtyRequest>
{
    public SaveSpecialtyRequestValidator()
    {
        RuleFor(x => x.Code).NotEmpty().MaximumLength(16).Matches(MasterRules.CodePattern).WithMessage(MasterRules.CodeMessage);
        RuleFor(x => x.Name).NotEmpty().SafeText(128);
        RuleFor(x => x.Description).SafeText(500);
    }
}

public sealed class SavePractitionerRequestValidator : AbstractValidator<SavePractitionerRequest>
{
    public SavePractitionerRequestValidator()
    {
        RuleFor(x => x.Code).NotEmpty().MaximumLength(16).Matches(MasterRules.CodePattern).WithMessage(MasterRules.CodeMessage);
        RuleFor(x => x.Title).SafeText(16);
        RuleFor(x => x.FirstName).NotEmpty().SafeText(100);
        RuleFor(x => x.LastName).SafeText(100);
        RuleFor(x => x.Gender).IsInEnum();
        RuleFor(x => x.Kind).IsInEnum();
        RuleFor(x => x.Qualification).SafeText(200);
        RuleFor(x => x.RegistrationCouncil).SafeText(128);
        RuleFor(x => x.RegistrationNumber).SafeText(64);
        RuleFor(x => x.RegistrationNumber).NotEmpty().When(x => PractitionerKinds.IsDoctor(x.Kind))
            .WithMessage("Medical council registration number is required for doctors.");
        RuleFor(x => x.HprId).HprId();
        RuleFor(x => x.Phone).PhoneNumber();
        RuleFor(x => x.Email).MaximumLength(256).EmailAddress().When(x => !string.IsNullOrWhiteSpace(x.Email));
        RuleFor(x => x.ConsultationFeeNew).InclusiveBetween(0, MasterRules.MaxFee).PrecisionScale(12, 2, ignoreTrailingZeros: true);
        RuleFor(x => x.ConsultationFeeFollowUp).InclusiveBetween(0, MasterRules.MaxFee).PrecisionScale(12, 2, ignoreTrailingZeros: true);
        RuleFor(x => x.FollowUpValidityDays).InclusiveBetween(0, 90);
        RuleFor(x => x.Languages).Must(l => l is null || l.Count <= 12).WithMessage("List at most 12 languages.");
        RuleForEach(x => x.Languages).NotEmpty().SafeText(40);
        RuleFor(x => x.Bio).SafeText(2000);
        RuleFor(x => x.FacilityIds).Must(f => f is null || f.Count <= 50).WithMessage("Choose at most 50 facilities.");
        RuleForEach(x => x.FacilityIds).NotEmpty();
    }
}

public sealed class SaveServiceItemRequestValidator : AbstractValidator<SaveServiceItemRequest>
{
    public SaveServiceItemRequestValidator()
    {
        RuleFor(x => x.Code).NotEmpty().MaximumLength(32).Matches(MasterRules.CodePattern).WithMessage(MasterRules.CodeMessage);
        RuleFor(x => x.Name).NotEmpty().SafeText(200);
        RuleFor(x => x.ShortName).SafeText(64);
        RuleForEach(x => x.LocalNames).ChildRules(name =>
        {
            name.RuleFor(n => n.Key).Must(LocalLanguages.IsCode).WithMessage("Name the language by its code, such as ta or hi.");
            name.RuleFor(n => n.Value).SafeText(200);
        });
        RuleFor(x => x.Category).IsInEnum();
        RuleFor(x => x.BasePrice).InclusiveBetween(0, MasterRules.MaxPrice).PrecisionScale(12, 2, ignoreTrailingZeros: true);
        RuleFor(x => x.TaxRate).InclusiveBetween(0, 28).PrecisionScale(5, 2, ignoreTrailingZeros: true);
        RuleFor(x => x.SacCode).Matches("^[0-9]{4,8}$").When(x => !string.IsNullOrWhiteSpace(x.SacCode)).WithMessage("Enter the 4–8 digit SAC or HSN code.");
        RuleFor(x => x.Description).SafeText(1000);
        RuleFor(x => x.Reason).SafeText(500);
    }
}

/// <summary>
/// The file store categories of the masters' images. The staff app uploads each image with its category, and a save accepts
/// only an image of the right one, so no other stored file (a patient's photo or document) can be put on a letterhead.
/// </summary>
public static class MasterImages
{
    public const string Logo = "logo";
    public const string Photo = "staff-photo";
    public const string Signature = "signature";
}

/// <summary>Rules the organisation masters share.</summary>
public static class MasterRules
{
    public const string CodePattern = "^[A-Za-z0-9][A-Za-z0-9._-]*$";
    public const string CodeMessage = "Use letters, digits, dots or dashes, starting with a letter or digit.";
    public const decimal MaxFee = 1_000_000m;
    public const decimal MaxPrice = 10_000_000m;

    /// <summary>
    /// Codes are permanent: modules find their records by code (the REG-NEW and CONS-* services, the LAB department, the
    /// facility code in UHIDs and bill numbers), so a renamed code would quietly break them.
    /// </summary>
    public const string PermanentCode = "A code can't be changed once it is saved: records and other screens refer to it.";

    /// <summary>"www.example.in" or a full http(s) address.</summary>
    public static bool IsWebAddress(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        var text = value.Trim();
        var withScheme = text.Contains("://", StringComparison.Ordinal) ? text : "https://" + text;
        return Uri.TryCreate(withScheme, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https"
            && uri.Host.Contains('.', StringComparison.Ordinal)
            && !text.Any(char.IsWhiteSpace);
    }
}

/// <summary>Organisation masters: facilities, departments, specialities, practitioners and the service catalogue (HMS-03).</summary>
internal static class OrganizationEndpoints
{
    private static readonly string[] ImageTypes = ["image/png", "image/jpeg", "image/webp"];

    public static void Map(IEndpointRouteBuilder app)
    {
        var masters = app.MapGroup("/api/v1/masters").WithTags("Masters");

        masters.MapGet("/facilities", async (HospitalDbContext db, CancellationToken ct) =>
                TypedResults.Ok(await db.Set<Facility>().OrderBy(f => f.Name).Select(ToFacilityDto).ToListAsync(ct)))
            .RequirePermission(PlatformPermissions.MastersRead);
        masters.MapGet("/facilities/{id:guid}", async (Guid id, HospitalDbContext db, CancellationToken ct) =>
                await db.Set<Facility>().Where(f => f.Id == id).Select(ToFacilityDto).FirstOrDefaultAsync(ct) is { } dto
                    ? TypedResults.Ok(dto)
                    : Error.NotFound(nameof(Facility), id).ToProblem())
            .RequirePermission(PlatformPermissions.MastersRead);
        masters.MapPost("/facilities", (SaveFacilityRequest r, HospitalDbContext db, ICurrentUser u, ISessionValidator sessions, IAuditLogger audit, TimeProvider time,
                CancellationToken ct) => SaveFacility(null, r, db, u, sessions, audit, time, ct))
            .RequirePermission(PlatformPermissions.MastersManage).WithValidation<SaveFacilityRequest>();
        masters.MapPut("/facilities/{id:guid}", (Guid id, SaveFacilityRequest r, HospitalDbContext db, ICurrentUser u, ISessionValidator sessions, IAuditLogger audit,
                TimeProvider time, CancellationToken ct) => SaveFacility(id, r, db, u, sessions, audit, time, ct))
            .RequirePermission(PlatformPermissions.MastersManage).WithValidation<SaveFacilityRequest>().RequireVersion();
        masters.MapPost("/facilities/letterhead-preview", PreviewLetterhead)
            .RequirePermission(PlatformPermissions.MastersManage).WithValidation<LetterheadPreviewRequest>();

        masters.MapGet("/departments", ListDepartments).RequirePermission(PlatformPermissions.MastersRead);
        masters.MapGet("/departments/{id:guid}", async (Guid id, HospitalDbContext db, CancellationToken ct) =>
                await db.Set<Department>().Where(d => d.Id == id).Select(ToDepartmentDto).FirstOrDefaultAsync(ct) is { } dto
                    ? TypedResults.Ok(dto)
                    : Error.NotFound(nameof(Department), id).ToProblem())
            .RequirePermission(PlatformPermissions.MastersRead);
        masters.MapPost("/departments", (SaveDepartmentRequest r, HospitalDbContext db, ICurrentUser u, CancellationToken ct) => SaveDepartment(null, r, db, u, ct))
            .RequirePermission(PlatformPermissions.MastersManage).WithValidation<SaveDepartmentRequest>();
        masters.MapPut("/departments/{id:guid}", (Guid id, SaveDepartmentRequest r, HospitalDbContext db, ICurrentUser u, CancellationToken ct) => SaveDepartment(id, r, db, u, ct))
            .RequirePermission(PlatformPermissions.MastersManage).WithValidation<SaveDepartmentRequest>().RequireVersion();

        masters.MapGet("/specialties", async (HospitalDbContext db, CancellationToken ct) =>
                TypedResults.Ok(await db.Set<Specialty>().OrderBy(s => s.Name).Select(ToSpecialtyDto).ToListAsync(ct)))
            .RequirePermission(PlatformPermissions.MastersRead);
        masters.MapGet("/specialties/{id:guid}", async (Guid id, HospitalDbContext db, CancellationToken ct) =>
                await db.Set<Specialty>().Where(s => s.Id == id).Select(ToSpecialtyDto).FirstOrDefaultAsync(ct) is { } dto
                    ? TypedResults.Ok(dto)
                    : Error.NotFound(nameof(Specialty), id).ToProblem())
            .RequirePermission(PlatformPermissions.MastersRead);
        masters.MapPost("/specialties", (SaveSpecialtyRequest r, HospitalDbContext db, CancellationToken ct) => SaveSpecialty(null, r, db, ct))
            .RequirePermission(PlatformPermissions.MastersManage).WithValidation<SaveSpecialtyRequest>();
        masters.MapPut("/specialties/{id:guid}", (Guid id, SaveSpecialtyRequest r, HospitalDbContext db, CancellationToken ct) => SaveSpecialty(id, r, db, ct))
            .RequirePermission(PlatformPermissions.MastersManage).WithValidation<SaveSpecialtyRequest>().RequireVersion();

        masters.MapGet("/practitioners", ListPractitioners).RequirePermission(PlatformPermissions.MastersRead);
        PractitionerHprEndpoints.Map(masters);
        masters.MapGet("/practitioners/{id:guid}", async (Guid id, HospitalDbContext db, PractitionerIdentityApprovals identities, PractitionerFeeApprovals fees,
                    PractitionerHprChecks hpr, CancellationToken ct) =>
                await PractitionerQuery(db, db.Set<Practitioner>().Where(p => p.Id == id)).FirstOrDefaultAsync(ct) is { } dto
                    ? TypedResults.Ok(dto with
                    {
                        LinkedAccounts = await identities.LinkedAccountsAsync(id, ct),
                        PendingIdentity = await identities.PendingAsync(id, ct),
                        PendingFee = await fees.PendingAsync(id, ct),
                        HprCheck = await hpr.LatestAsync(await db.Set<Practitioner>().AsNoTracking().FirstAsync(p => p.Id == id, ct), ct),
                    })
                    : Error.NotFound(nameof(Practitioner), id).ToProblem())
            .RequirePermission(PlatformPermissions.MastersRead);
        // A practitioner's consultation fees wait for someone who approves prices (masters.practitioner_fee): a new one is
        // created (201) with the request's id, a save that changes them answers 202, as a linked doctor's identity does.
        masters.MapPost("/practitioners", (SavePractitionerRequest r, HospitalDbContext db, PractitionerWorkSources work, PractitionerIdentityApprovals identities,
                    PractitionerFeeApprovals fees, IAuditLogger audit, CancellationToken ct) =>
                SavePractitioner(null, r, db, work, identities, fees, audit, ct))
            .RequirePermission(PlatformPermissions.MastersManage).WithValidation<SavePractitionerRequest>();
        masters.MapPut("/practitioners/{id:guid}", (Guid id, SavePractitionerRequest r, HospitalDbContext db, PractitionerWorkSources work, PractitionerIdentityApprovals identities,
                    PractitionerFeeApprovals fees, IAuditLogger audit, CancellationToken ct) =>
                SavePractitioner(id, r, db, work, identities, fees, audit, ct))
            .RequirePermission(PlatformPermissions.MastersManage).WithValidation<SavePractitionerRequest>().RequireVersion();

        masters.MapGet("/services", ListServices).RequirePermission(PlatformPermissions.MastersRead);
        masters.MapGet("/services/{id:guid}", async (Guid id, HospitalDbContext db, ServicePrices prices, CancellationToken ct) =>
                await db.Set<ServiceItem>().Where(s => s.Id == id).Select(ToServiceDto).FirstOrDefaultAsync(ct) is { } dto
                    ? TypedResults.Ok(dto with { PendingPrice = await prices.PendingAsync(id, ct) })
                    : Error.NotFound(nameof(ServiceItem), id).ToProblem())
            .RequirePermission(PlatformPermissions.MastersRead);
        masters.MapPost("/services", (SaveServiceItemRequest r, HospitalDbContext db, ServicePrices prices, ServiceChargeSources sources, CancellationToken ct) =>
                SaveService(null, r, db, prices, sources, ct))
            .RequirePermission(PlatformPermissions.MastersManage).WithValidation<SaveServiceItemRequest>();
        masters.MapPut("/services/{id:guid}", (Guid id, SaveServiceItemRequest r, HospitalDbContext db, ServicePrices prices, ServiceChargeSources sources, CancellationToken ct) =>
                SaveService(id, r, db, prices, sources, ct))
            .RequirePermission(PlatformPermissions.MastersManage).WithValidation<SaveServiceItemRequest>().RequireVersion();

        var lookups = masters.MapGroup("/lookups");
        lookups.MapGet("/departments", async (DepartmentKind? kind, HospitalDbContext db, CancellationToken ct) =>
                TypedResults.Ok(await db.Set<Department>()
                    .Where(d => d.IsActive && (kind == null || d.Kind == kind))
                    .OrderBy(d => d.DisplayOrder).ThenBy(d => d.Name)
                    .Select(d => new LookupItem(d.Id, d.Code, d.Name)).ToListAsync(ct)))
            .RequirePermission(PlatformPermissions.MastersRead);
        lookups.MapGet("/specialties", async (HospitalDbContext db, CancellationToken ct) =>
                TypedResults.Ok(await db.Set<Specialty>().Where(s => s.IsActive).OrderBy(s => s.Name)
                    .Select(s => new LookupItem(s.Id, s.Code, s.Name)).ToListAsync(ct)))
            .RequirePermission(PlatformPermissions.MastersRead);
        lookups.MapGet("/local-languages", LocalLanguagesAtFacilities).RequirePermission(PlatformPermissions.MastersRead);
        // kind narrows the list to those kinds (the OT's nurse picker asks for nurses and OT technicians); none gives every kind.
        lookups.MapGet("/practitioners", async (
                Guid? departmentId, string? search, PractitionerKind[]? kind, HospitalDbContext db, ICurrentUser user, CancellationToken ct) =>
            {
                var query = db.Set<Practitioner>().Where(p => p.IsActive && (departmentId == null || p.DepartmentId == departmentId));
                if (kind is { Length: > 0 })
                {
                    query = query.Where(p => kind.Contains(p.Kind));
                }

                if (user.FacilityId is { } facilityId)
                {
                    query = query.Where(p => p.FacilityIds.Count == 0 || p.FacilityIds.Contains(facilityId));
                }

                if (!string.IsNullOrWhiteSpace(search))
                {
                    var like = search.Trim().ToLikePattern();
                    query = query.Where(p => EF.Functions.ILike(p.DisplayName, like, QueryExtensions.LikeEscape) || EF.Functions.ILike(p.Code, like, QueryExtensions.LikeEscape));
                }

                return TypedResults.Ok(await query.OrderBy(p => p.DisplayName).Take(50).Select(p => new LookupItem(p.Id, p.Code, p.DisplayName)).ToListAsync(ct));
            })
            .RequirePermission(PlatformPermissions.MastersRead);
        // orderable=true is the EMR's search: it leaves out the services a department charges by itself, which no one orders.
        lookups.MapGet("/services", async (ServiceCategory? category, string? search, bool? orderable, HospitalDbContext db, ChargeOnlyServices chargeOnly, CancellationToken ct) =>
            {
                var query = db.Set<ServiceItem>().Where(s => s.IsActive && (category == null || s.Category == category));
                if (orderable == true)
                {
                    var notOrdered = chargeOnly.Codes.ToList();
                    query = query.Where(s => !notOrdered.Contains(s.Code));
                }

                if (!string.IsNullOrWhiteSpace(search))
                {
                    // Each word in the name or the code, in any order: a doctor orders "chest X-ray" for "X-ray chest PA view".
                    query = query.WhereEveryWord(search, like => s =>
                        EF.Functions.ILike(s.Name, like, QueryExtensions.LikeEscape) || EF.Functions.ILike(s.Code, like, QueryExtensions.LikeEscape));
                }

                return TypedResults.Ok(await query.OrderBy(s => s.Name).Take(50).Select(ToServiceDto).ToListAsync(ct));
            })
            .RequirePermission(PlatformPermissions.MastersRead);
    }

    // ---------------------------------------------------------------- facilities

    private static readonly Expression<Func<Facility, FacilityDto>> ToFacilityDto = f => new FacilityDto(
        f.Id, f.Code, f.Name, f.LegalName, f.Address, f.Phone, f.Email, f.Website, f.Gstin, f.Pan, f.RegistrationNumber, f.NabhNumber,
        f.HfrId, f.TimeZone, f.Currency, f.LogoFileId, f.LetterheadNote, f.IsActive, f.Version);

    /// <summary>
    /// Adds or changes a facility. Taken out of use, the sessions signed in to it end at once, as when a facility is taken
    /// away from a user: a session's tokens carry its facility, and would otherwise go on working there. Their next sign-in
    /// goes to a facility in use.
    /// </summary>
    private static async Task<IResult> SaveFacility(
        Guid? id, SaveFacilityRequest request, HospitalDbContext db, ICurrentUser user, ISessionValidator sessions, IAuditLogger audit, TimeProvider time,
        CancellationToken ct)
    {
        var code = request.Code.Trim().ToUpperInvariant();
        Facility facility;
        var takenOutOfUse = false;

        // Taking a facility out of use checks the others in use and saves in one transaction (see TakingOutOfUseProblemAsync).
        await using var transaction = id is not null && !request.IsActive ? await db.Database.BeginTransactionAsync(ct) : null;
        if (id is { } existingId)
        {
            var found = await db.Set<Facility>().FirstOrDefaultAsync(f => f.Id == existingId, ct);
            if (found is null)
            {
                return Error.NotFound(nameof(Facility), existingId).ToProblem();
            }

            if (found.Code != code)
            {
                return Error.Field("code", MasterRules.PermanentCode).ToProblem();
            }

            if (found.IsActive && !request.IsActive && await TakingOutOfUseProblemAsync(found, db, user, ct) is { } rule)
            {
                return rule.ToProblem();
            }

            takenOutOfUse = found.IsActive && !request.IsActive;
            facility = found;
            if (request.Version is { } v)
            {
                db.SetExpectedVersion(facility, v);
            }
        }
        else
        {
            if (await db.Set<Facility>().IgnoreQueryFilters([HospitalDbContext.SoftDeleteFilter]).AnyAsync(f => f.Code == code, ct))
            {
                return Error.Conflict("facility.duplicate_code", "Another facility already uses that code.").ToProblem();
            }

            facility = new Facility { Code = code };
        }

        var problems = new FieldProblems();
        problems.Add("logoFileId", await ImageProblemAsync(db, request.LogoFileId, id is null ? null : facility.LogoFileId, MasterImages.Logo, ct));
        if (problems.ToError() is { } invalid)
        {
            return invalid.ToProblem();
        }

        if (id is null)
        {
            db.Add(facility);
        }

        facility.Name = request.Name.Trim();
        facility.LegalName = Clean(request.LegalName);
        facility.Address = CleanAddress(request.Address);
        facility.Phone = Phone.Normalize(request.Phone);
        facility.Email = Clean(request.Email);
        facility.Website = Clean(request.Website);
        facility.Gstin = Clean(request.Gstin)?.ToUpperInvariant();
        facility.Pan = Clean(request.Pan)?.ToUpperInvariant();
        facility.RegistrationNumber = Clean(request.RegistrationNumber);
        facility.NabhNumber = Clean(request.NabhNumber);
        facility.HfrId = Clean(request.HfrId);
        facility.LetterheadNote = Clean(request.LetterheadNote);
        facility.LogoFileId = request.LogoFileId;
        facility.IsActive = request.IsActive;

        var ended = takenOutOfUse ? await AccountApprovals.RevokeSessionsInAsync(db, facility.Id, time.GetUtcNow(), ct) : [];
        if (ended.Count > 0)
        {
            audit.Add(new AuditEntry(AuditCategories.Security, "facility.sessions_ended",
                $"{ended.Count} session(s) signed in to {facility.Name} ended: the facility was taken out of use")
            {
                EntityType = nameof(Facility),
                EntityId = facility.Id.ToString(),
                Details = new { users = ended.Select(s => s.UserId).Distinct() },
            });
        }

        await db.SaveChangesAsync(ct);
        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }

        AccountApprovals.Invalidate(sessions, ended);
        return id is null ? TypedResults.Created($"/api/v1/masters/facilities/{facility.Id}", new { facility.Id }) : TypedResults.NoContent();
    }

    /// <summary>
    /// Staff sign in to a facility, and only to one in use: the facility the user is signed in to, and the last one in use,
    /// stay in use. The facilities in use are locked until the caller's transaction ends, so two administrators taking out
    /// the last two at the same moment are served one after the other, and the second sees the first one's change.
    /// </summary>
    private static async Task<Error?> TakingOutOfUseProblemAsync(Facility facility, HospitalDbContext db, ICurrentUser user, CancellationToken ct)
    {
        if (user.FacilityId == facility.Id)
        {
            return Error.Rule("facility.current", "You are signed in to this facility. Sign in to another facility to take this one out of use.");
        }

        var inUse = await db.Database
            .SqlQuery<Guid>($"SELECT id AS \"Value\" FROM org.facilities WHERE is_active AND NOT is_deleted FOR UPDATE")
            .ToListAsync(ct);
        return inUse.Any(other => other != facility.Id)
            ? null
            : Error.Rule("facility.last_active", "At least one facility must stay in use, because staff sign in to a facility.");
    }

    /// <summary>
    /// The letterhead as documents will print it, from details not yet saved: the report letterhead with a sample report under
    /// it. The logo is shown only when it would be accepted on save.
    /// </summary>
    private static async Task<IResult> PreviewLetterhead(LetterheadPreviewRequest request, HospitalDbContext db, DocumentAssets assets, CancellationToken ct)
    {
        var logo = await ImageProblemAsync(db, request.LogoFileId, null, MasterImages.Logo, ct) is null ? await assets.ImageAsync(request.LogoFileId, ct) : null;
        var name = Clean(request.Name) ?? "Hospital name";
        var letterhead = new DocumentLetterhead(
            name,
            Clean(request.LegalName),
            Clean(CleanAddress(request.Address).ToString()),
            Phone.Normalize(request.Phone) ?? Clean(request.Phone),
            Clean(request.Email),
            Clean(request.Website),
            Clean(request.RegistrationNumber),
            Clean(request.NabhNumber),
            Clean(request.Gstin)?.ToUpperInvariant(),
            Clean(request.Pan)?.ToUpperInvariant(),
            Clean(request.LetterheadNote),
            logo);

        var billLine = string.Join(" · ", new[]
        {
            Clean(request.LegalName) ?? name,
            letterhead.Gstin is { } gstin ? $"GSTIN {gstin}" : null,
            letterhead.Pan is { } pan ? $"PAN {pan}" : null,
            letterhead.RegistrationNumber is { } registration ? $"Registration {registration}" : null,
        }.Where(part => part is not null));

        var document = new PrintableDocument
        {
            Title = "Letterhead preview",
            FileName = "letterhead-preview",
            Styles = DocumentParts.Styles,
            Body = Html.Of($"""
                {DocumentParts.Letterhead(letterhead)}
                {DocumentParts.Title("Sample report")}
                {DocumentParts.Fields([("Patient", "Sample patient"), ("UHID", "—"), ("Report no.", "—"), ("Date", "—")])}
                <p class="muted">Lab, radiology, cardiology and health check-up reports and MIS exports begin like this. Prescriptions and discharge summaries print the same details beside the doctor's name.</p>
                <p class="muted">Bills print: {billLine}</p>
                """),
        };

        return TypedResults.Ok(document.ToDto());
    }

    // ---------------------------------------------------------------- departments

    private static readonly Expression<Func<Department, DepartmentDto>> ToDepartmentDto = d => new DepartmentDto(
        d.Id, d.FacilityId, d.Code, d.Name, d.Kind, d.SpecialtyId, d.HeadPractitionerId, d.Location, d.Phone, d.TokenPrefix, d.DisplayOrder,
        d.IsActive, d.Version);

    private static async Task<IResult> ListDepartments(DepartmentKind? kind, bool? active, string? search, HospitalDbContext db, CancellationToken ct)
    {
        var query = db.Set<Department>().AsQueryable();
        if (kind is not null)
        {
            query = query.Where(d => d.Kind == kind);
        }

        if (active is not null)
        {
            query = query.Where(d => d.IsActive == active);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var like = search.Trim().ToLikePattern();
            query = query.Where(d => EF.Functions.ILike(d.Name, like, QueryExtensions.LikeEscape) || EF.Functions.ILike(d.Code, like, QueryExtensions.LikeEscape));
        }

        return TypedResults.Ok(await query.OrderBy(d => d.DisplayOrder).ThenBy(d => d.Name).Select(ToDepartmentDto).ToListAsync(ct));
    }

    private static async Task<IResult> SaveDepartment(Guid? id, SaveDepartmentRequest request, HospitalDbContext db, ICurrentUser user, CancellationToken ct)
    {
        if (user.FacilityId is not { } facilityId)
        {
            return Error.Rule("facility.required", "Select a facility first.").ToProblem();
        }

        var code = request.Code.Trim().ToUpperInvariant();
        Department department;
        if (id is { } existingId)
        {
            var found = await db.Set<Department>().FirstOrDefaultAsync(d => d.Id == existingId, ct);
            if (found is null)
            {
                return Error.NotFound(nameof(Department), existingId).ToProblem();
            }

            if (found.Code != code)
            {
                return Error.Field("code", MasterRules.PermanentCode).ToProblem();
            }

            department = found;
            if (request.Version is { } v)
            {
                db.SetExpectedVersion(department, v);
            }
        }
        else
        {
            if (await db.Set<Department>().IgnoreQueryFilters([HospitalDbContext.SoftDeleteFilter]).AnyAsync(d => d.Code == code, ct))
            {
                return Error.Conflict("department.duplicate_code", "Another department in this facility uses that code.").ToProblem();
            }

            department = new Department { FacilityId = facilityId, Code = code };
        }

        var problems = new FieldProblems();
        problems.Add("specialtyId", await SpecialtyProblemAsync(db, request.SpecialtyId, id is null ? null : department.SpecialtyId, ct));
        problems.Add("headPractitionerId", await PractitionerProblemAsync(db, request.HeadPractitionerId, id is null ? null : department.HeadPractitionerId, ct));
        if (problems.ToError() is { } invalid)
        {
            return invalid.ToProblem();
        }

        if (id is null)
        {
            db.Add(department);
        }

        department.Name = request.Name.Trim();
        department.Kind = request.Kind;
        department.SpecialtyId = request.SpecialtyId;
        department.HeadPractitionerId = request.HeadPractitionerId;
        department.Location = Clean(request.Location);
        department.Phone = Phone.Normalize(request.Phone);
        department.TokenPrefix = Clean(request.TokenPrefix)?.ToUpperInvariant();
        department.DisplayOrder = request.DisplayOrder;
        department.IsActive = request.IsActive;

        await db.SaveChangesAsync(ct);
        return id is null ? TypedResults.Created($"/api/v1/masters/departments/{department.Id}", new { department.Id }) : TypedResults.NoContent();
    }

    // ---------------------------------------------------------------- specialties

    private static readonly Expression<Func<Specialty, SpecialtyDto>> ToSpecialtyDto =
        s => new SpecialtyDto(s.Id, s.Code, s.Name, s.Description, s.IsActive, s.Version);

    private static async Task<IResult> SaveSpecialty(Guid? id, SaveSpecialtyRequest request, HospitalDbContext db, CancellationToken ct)
    {
        var code = request.Code.Trim().ToUpperInvariant();
        Specialty specialty;
        if (id is { } existingId)
        {
            var found = await db.Set<Specialty>().FirstOrDefaultAsync(s => s.Id == existingId, ct);
            if (found is null)
            {
                return Error.NotFound(nameof(Specialty), existingId).ToProblem();
            }

            if (found.Code != code)
            {
                return Error.Field("code", MasterRules.PermanentCode).ToProblem();
            }

            specialty = found;
            if (request.Version is { } v)
            {
                db.SetExpectedVersion(specialty, v);
            }
        }
        else
        {
            if (await db.Set<Specialty>().IgnoreQueryFilters([HospitalDbContext.SoftDeleteFilter]).AnyAsync(s => s.Code == code, ct))
            {
                return Error.Conflict("specialty.duplicate_code", "Another speciality uses that code.").ToProblem();
            }

            specialty = new Specialty { Code = code };
            db.Add(specialty);
        }

        specialty.Name = request.Name.Trim();
        specialty.Description = Clean(request.Description);
        specialty.IsActive = request.IsActive;
        await db.SaveChangesAsync(ct);
        return id is null ? TypedResults.Created($"/api/v1/masters/specialties/{specialty.Id}", new { specialty.Id }) : TypedResults.NoContent();
    }

    // ---------------------------------------------------------------- practitioners

    /// <summary>
    /// The given practitioners as <see cref="PractitionerDto"/>, in name order. Filter the entities before projecting them:
    /// EF cannot translate a filter or a sort on a record built by its constructor.
    /// </summary>
    internal static IQueryable<PractitionerDto> PractitionerQuery(HospitalDbContext db, IQueryable<Practitioner> practitioners) =>
        from p in practitioners
        join s in db.Set<Specialty>() on p.SpecialtyId equals s.Id into specialties
        from s in specialties.DefaultIfEmpty()
        join d in db.Set<Department>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]) on p.DepartmentId equals d.Id into departments
        from d in departments.DefaultIfEmpty()
        orderby p.DisplayName
        select new PractitionerDto(
            p.Id, p.Code, p.Title, p.FirstName, p.LastName, p.DisplayName, p.Gender, p.Qualification, p.RegistrationCouncil, p.RegistrationNumber,
            p.HprId, p.SpecialtyId, s != null ? s.Name : null, p.DepartmentId, d != null ? d.Name : null, p.Kind, p.Phone, p.Email,
            p.ConsultationFeeNew, p.ConsultationFeeFollowUp, p.FollowUpValidityDays, p.Languages, p.Bio, p.PhotoFileId, p.SignatureFileId,
            p.AvailableForOnlineBooking, p.AvailableForTelehealth, p.FacilityIds, p.IsActive, p.Version, null, null);

    private static async Task<IResult> ListPractitioners(
        [AsParameters] PageQuery query, Guid? departmentId, Guid? specialtyId, PractitionerKind? kind, bool? active, HospitalDbContext db, CancellationToken ct)
    {
        var page = query.ToRequest();
        var practitioners = FilterPractitioners(db.Set<Practitioner>(), departmentId, specialtyId, kind, active, page.SearchTerm);
        return TypedResults.Ok(await PractitionerQuery(db, practitioners).ToPagedResultAsync(page, ct));
    }

    internal static IQueryable<Practitioner> FilterPractitioners(
        IQueryable<Practitioner> q, Guid? departmentId, Guid? specialtyId, PractitionerKind? kind, bool? active, string? searchTerm)
    {
        if (departmentId is not null)
        {
            q = q.Where(p => p.DepartmentId == departmentId);
        }

        if (specialtyId is not null)
        {
            q = q.Where(p => p.SpecialtyId == specialtyId);
        }

        if (kind is not null)
        {
            q = q.Where(p => p.Kind == kind);
        }

        if (active is not null)
        {
            q = q.Where(p => p.IsActive == active);
        }

        if (searchTerm is not null)
        {
            var like = searchTerm.ToLikePattern();
            q = q.Where(p => EF.Functions.ILike(p.DisplayName, like, QueryExtensions.LikeEscape) || EF.Functions.ILike(p.Code, like, QueryExtensions.LikeEscape) || (p.RegistrationNumber != null && EF.Functions.ILike(p.RegistrationNumber, like, QueryExtensions.LikeEscape)));
        }

        return q;
    }

    private static async Task<IResult> SavePractitioner(
        Guid? id, SavePractitionerRequest request, HospitalDbContext db, PractitionerWorkSources workSources, PractitionerIdentityApprovals identities,
        PractitionerFeeApprovals fees, IAuditLogger audit, CancellationToken ct)
    {
        var code = request.Code.Trim().ToUpperInvariant();
        Practitioner practitioner;
        PractitionerIdentity? before = null;
        if (id is { } existingId)
        {
            var found = await db.Set<Practitioner>().FirstOrDefaultAsync(p => p.Id == existingId, ct);
            if (found is null)
            {
                return Error.NotFound(nameof(Practitioner), existingId).ToProblem();
            }

            if (found.Code != code)
            {
                return Error.Field("code", MasterRules.PermanentCode).ToProblem();
            }

            practitioner = found;
            before = PractitionerIdentityApprovals.Of(found);
            if (request.Version is { } v)
            {
                db.SetExpectedVersion(practitioner, v);
            }
        }
        else
        {
            if (await db.Set<Practitioner>().IgnoreQueryFilters([HospitalDbContext.SoftDeleteFilter]).AnyAsync(p => p.Code == code, ct))
            {
                return Error.Conflict("practitioner.duplicate_code", "Another practitioner uses that code.").ToProblem();
            }

            practitioner = new Practitioner { Code = code };
        }

        var facilityIds = request.FacilityIds?.Distinct().ToList() ?? [];
        var problems = new FieldProblems();
        problems.Add("specialtyId", await SpecialtyProblemAsync(db, request.SpecialtyId, id is null ? null : practitioner.SpecialtyId, ct));
        problems.Add("departmentId", await DepartmentProblemAsync(db, request.DepartmentId, id is null ? null : practitioner.DepartmentId, ct));
        problems.Add("facilityIds", await FacilitiesProblemAsync(db, facilityIds, id is null ? [] : practitioner.FacilityIds, ct));
        problems.Add("photoFileId", await ImageProblemAsync(db, request.PhotoFileId, id is null ? null : practitioner.PhotoFileId, MasterImages.Photo, ct));
        problems.Add("signatureFileId", await ImageProblemAsync(db, request.SignatureFileId, id is null ? null : practitioner.SignatureFileId, MasterImages.Signature, ct));
        if (problems.ToError() is { } invalid)
        {
            return invalid.ToProblem();
        }

        // A doctor with appointments, patients admitted under them or surgeries ahead is taken out of use only once the
        // person has seen what is ahead: nobody can book or assign the doctor again, and it all has to be moved.
        IReadOnlyList<PractitionerWork> workAhead = [];
        if (id is not null && practitioner.IsActive && !request.IsActive)
        {
            workAhead = await workSources.WorkAheadAsync(practitioner.Id, ct);
            if (workAhead.Count > 0 && !request.TakeOutOfUseAnyway)
            {
                return PractitionerWorkSources.WorkAhead(practitioner.DisplayName, workAhead).ToProblem();
            }
        }

        if (id is null)
        {
            db.Add(practitioner);
        }

        if (workAhead.Count > 0)
        {
            audit.Add(new AuditEntry(AuditCategories.Admin, "practitioner.out_of_use_with_work_ahead",
                $"{practitioner.DisplayName} taken out of use with {string.Join("; ", workAhead.Select(w => w.Words))} ahead")
            {
                EntityType = nameof(Practitioner),
                EntityId = practitioner.Id.ToString(),
                Details = new { workAhead },
            });
        }

        practitioner.Title = Clean(request.Title) ?? string.Empty;
        practitioner.FirstName = request.FirstName.Trim();
        practitioner.LastName = Clean(request.LastName);
        practitioner.DisplayName = Practitioner.ComposeDisplayName(practitioner.Title, practitioner.FirstName, practitioner.LastName);
        practitioner.Gender = request.Gender;
        practitioner.Qualification = Clean(request.Qualification);
        practitioner.RegistrationCouncil = Clean(request.RegistrationCouncil);
        practitioner.RegistrationNumber = Clean(request.RegistrationNumber);
        practitioner.HprId = Clean(request.HprId) is { } hpr ? Hpr.Format(hpr) : null;
        practitioner.SpecialtyId = request.SpecialtyId;
        practitioner.DepartmentId = request.DepartmentId;
        practitioner.Kind = request.Kind;
        practitioner.Phone = Phone.Normalize(request.Phone);
        practitioner.Email = Clean(request.Email);
        practitioner.FollowUpValidityDays = request.FollowUpValidityDays;
        practitioner.Languages = request.Languages?.Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList() ?? [];
        practitioner.Bio = Clean(request.Bio);
        practitioner.PhotoFileId = request.PhotoFileId;
        practitioner.SignatureFileId = request.SignatureFileId;
        practitioner.AvailableForOnlineBooking = request.AvailableForOnlineBooking;
        practitioner.AvailableForTelehealth = request.AvailableForTelehealth;
        practitioner.FacilityIds = facilityIds;
        practitioner.IsActive = request.IsActive;

        // The registration number, HPR ID and signature of a practitioner someone signs in as print on what that account
        // signs: they change only when a second administrator agrees, and stay as they are meanwhile. The rest is saved at
        // once; a practitioner with no account is edited at once. What already waits is not asked for again.
        PractitionerIdentity? identityBefore = null;
        PractitionerIdentity? identityAsked = null;
        List<string> linked = [];
        if (before is not null && PractitionerIdentityApprovals.Of(practitioner) != before)
        {
            linked = await identities.LinkedAccountsAsync(practitioner.Id, ct);
            if (linked.Count > 0)
            {
                var asked = PractitionerIdentityApprovals.Of(practitioner);
                var waiting = await identities.PendingAsync(practitioner.Id, ct);
                var decision = GrantDecision.Ask;
                if (waiting?.Asked != asked)
                {
                    var decided = await identities.DecideAsync(practitioner.Id, ct);
                    if (decided.IsFailure)
                    {
                        return decided.Error!.ToProblem();
                    }

                    decision = decided.Value;
                }

                if (decision == GrantDecision.Ask)
                {
                    practitioner.RegistrationNumber = before.RegistrationNumber;
                    practitioner.HprId = before.HprId;
                    practitioner.SignatureFileId = before.SignatureFileId;
                    (identityBefore, identityAsked) = waiting?.Asked == asked ? (null, null) : (before, asked);
                }
                else
                {
                    identities.AuditMadeAlone(decision, practitioner);
                }
            }
        }

        // The consultation fees are what a self-pay patient is charged instead of the service's approved price: they change
        // only when someone who approves prices agrees, and stay as they are (a new doctor's: none, so the service price
        // applies) meanwhile. Fees already asked for are not asked again; other fees while a change waits are refused.
        var feesNow = id is null ? PractitionerFees.None : PractitionerFees.Of(practitioner);
        var feesAsked = new PractitionerFees(Money.Round(request.ConsultationFeeNew), Money.Round(request.ConsultationFeeFollowUp));
        var askFees = false;
        if (feesAsked != feesNow)
        {
            var waiting = id is null ? null : await fees.PendingAsync(practitioner.Id, ct);
            if (waiting is not null && waiting.Asked != feesAsked)
            {
                return Error.Conflict(PractitionerFeeApprovals.WaitingCode,
                        $"A change to {practitioner.DisplayName}'s consultation fee, asked for by {waiting.RequestedBy}, is waiting for approval. Withdraw it in Approvals first, or wait for its decision.")
                    .ToProblem();
            }

            askFees = waiting is null;
        }

        feesNow.ApplyTo(practitioner);

        // The record, and the requests for its identity and its fees, are kept together or not at all.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.SaveChangesAsync(ct);
        ApprovalRequestDto? identityRequest = null;
        if (identityBefore is not null && identityAsked is not null)
        {
            var approval = await identities.AskAsync(practitioner, identityBefore, identityAsked, linked, ct);
            if (approval.IsFailure)
            {
                return approval.Error!.ToProblem();
            }

            identityRequest = approval.Value;
        }

        ApprovalRequestDto? feeRequest = null;
        if (askFees)
        {
            var approval = await fees.AskAsync(practitioner, feesNow, feesAsked, ct);
            if (approval.IsFailure)
            {
                return approval.Error!.ToProblem();
            }

            feeRequest = approval.Value;
        }

        await transaction.CommitAsync(ct);
        if (id is null)
        {
            return TypedResults.Created($"/api/v1/masters/practitioners/{practitioner.Id}", new { practitioner.Id, FeeApprovalId = feeRequest?.Id });
        }

        // Both asked in one save: the identity's request answers, and the record's read shows both waiting.
        return (identityRequest ?? feeRequest) is { } waits ? TypedResults.Accepted($"/api/v1/approvals/{waits.Id}", waits) : TypedResults.NoContent();
    }

    // ---------------------------------------------------------------- services

    private static readonly Expression<Func<ServiceItem, ServiceItemDto>> ToServiceDto = s => new ServiceItemDto(
        s.Id, s.Code, s.Name, s.ShortName, s.Category, s.DepartmentId, s.BasePrice, s.TaxRate, s.SacCode, s.IsDiscountAllowed,
        s.IsPriceEditable, s.Description, s.IsActive, s.Version, s.LocalNames, null, s.NeedsNoSurgicalCounts);

    private static async Task<IResult> ListServices(
        [AsParameters] PageQuery query, ServiceCategory? category, Guid? departmentId, bool? active, HospitalDbContext db, CancellationToken ct)
    {
        var page = query.ToRequest();
        var q = db.Set<ServiceItem>().AsQueryable();
        if (category is not null)
        {
            q = q.Where(s => s.Category == category);
        }

        if (departmentId is not null)
        {
            q = q.Where(s => s.DepartmentId == departmentId);
        }

        if (active is not null)
        {
            q = q.Where(s => s.IsActive == active);
        }

        if (page.SearchTerm is { } term)
        {
            var like = term.ToLikePattern();
            q = q.Where(s => EF.Functions.ILike(s.Name, like, QueryExtensions.LikeEscape) || EF.Functions.ILike(s.Code, like, QueryExtensions.LikeEscape));
        }

        var sorts = new Dictionary<string, Expression<Func<ServiceItem, object?>>>(StringComparer.OrdinalIgnoreCase)
        {
            ["code"] = s => s.Code,
            ["name"] = s => s.Name,
            ["price"] = s => s.BasePrice,
            ["category"] = s => s.Category,
        };

        return TypedResults.Ok(await q.OrderByKey(page, sorts, s => s.Name).Select(ToServiceDto).ToPagedResultAsync(page, ct));
    }

    private static async Task<IResult> SaveService(
        Guid? id, SaveServiceItemRequest request, HospitalDbContext db, ServicePrices prices, ServiceChargeSources sources, CancellationToken ct)
    {
        var code = request.Code.Trim().ToUpperInvariant();
        ServiceItem service;
        if (id is { } existingId)
        {
            var found = await db.Set<ServiceItem>().FirstOrDefaultAsync(s => s.Id == existingId, ct);
            if (found is null)
            {
                return Error.NotFound(nameof(ServiceItem), existingId).ToProblem();
            }

            if (found.Code != code)
            {
                return Error.Field("code", MasterRules.PermanentCode).ToProblem();
            }

            service = found;
            if (request.Version is { } v)
            {
                db.SetExpectedVersion(service, v);
            }
        }
        else
        {
            if (await db.Set<ServiceItem>().IgnoreQueryFilters([HospitalDbContext.SoftDeleteFilter]).AnyAsync(s => s.Code == code, ct))
            {
                return Error.Conflict("service.duplicate_code", "Another service uses that code.").ToProblem();
            }

            service = new ServiceItem { Code = code };
        }

        var problems = new FieldProblems();
        problems.Add("departmentId", await DepartmentProblemAsync(db, request.DepartmentId, id is null ? null : service.DepartmentId, ct));
        if (problems.ToError() is { } invalid)
        {
            return invalid.ToProblem();
        }

        if (id is null)
        {
            db.Add(service);
        }

        service.Name = request.Name.Trim();
        service.ShortName = Clean(request.ShortName);
        service.LocalNames = CleanNames(request.LocalNames);
        service.Category = request.Category;
        service.DepartmentId = request.DepartmentId;
        service.SacCode = Clean(request.SacCode);
        service.Description = Clean(request.Description);
        service.NeedsNoSurgicalCounts = request.NeedsNoSurgicalCounts ?? service.NeedsNoSurgicalCounts;

        // What a patient pays changes only when two people agree (maker-checker): what only narrows the terms applies now,
        // the rest is asked for. A new service starts out of use at no price, and goes live at the price approved. While a
        // change waits, a save must fit it (ServicePriceTerms.Covers): nothing is asked for twice, and anything else, the
        // price in use put back included, is refused rather than saved while the other change still waits.
        var before = id is null ? ServicePriceTerms.None : ServicePriceTerms.Of(service);
        var asked = new ServicePriceTerms(
            Money.Round(request.BasePrice), request.TaxRate, request.IsPriceEditable, request.IsDiscountAllowed, request.IsActive);
        var now = before.Narrowed(asked);
        var waiting = id is null ? null : await prices.PendingAsync(service.Id, ct);
        if (waiting is not null && !ServicePriceTerms.Covers(waiting.Asked, now, asked))
        {
            return Error.Conflict(ServicePrices.WaitingCode,
                    $"A change to {service.Code}'s price, asked for by {waiting.RequestedBy}, is waiting for approval. Withdraw it in Approvals first, or wait for its decision.")
                .ToProblem();
        }

        // A ward's beds, a stay in progress in one of them or a diet charges some services by itself, day after day:
        // taken out of use, billing would refuse each of those charges and the days would go unbilled.
        if (before.IsActive && !now.IsActive
            && await sources.UsesAsync(service.Id, ct) is { Count: > 0 } uses)
        {
            return ServiceChargeSources.InUse(service.Code, uses).ToProblem();
        }

        now.ApplyTo(service);
        var asking = waiting is null && asked != now;

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.SaveChangesAsync(ct);
        ApprovalRequestDto? requested = null;
        if (asking)
        {
            var approval = await prices.AskAsync(service, now, asked, request.Reason, ct);
            if (approval.IsFailure)
            {
                return approval.Error!.ToProblem();
            }

            requested = approval.Value;
        }

        await transaction.CommitAsync(ct);
        return id is null
            ? TypedResults.Created($"/api/v1/masters/services/{service.Id}", new { service.Id, ApprovalId = requested?.Id })
            : requested is null
                ? TypedResults.NoContent()
                : TypedResults.Accepted($"/api/v1/approvals/{requested.Id}", requested);
    }

    // ---------------------------------------------------------------- references

    // A reference is checked only when it changes, so a record that already points at something since taken out of use can
    // still be saved; a new choice must be in use.

    private static async Task<string?> SpecialtyProblemAsync(HospitalDbContext db, Guid? id, Guid? current, CancellationToken ct) =>
        id is { } value && value != current && !await db.Set<Specialty>().AnyAsync(s => s.Id == value && s.IsActive, ct)
            ? "Choose a speciality that is in use."
            : null;

    // Practitioners and services serve every facility, so their department may belong to any of them.
    private static async Task<string?> DepartmentProblemAsync(HospitalDbContext db, Guid? id, Guid? current, CancellationToken ct) =>
        id is { } value && value != current
        && !await db.Set<Department>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AnyAsync(d => d.Id == value && d.IsActive, ct)
            ? "Choose a department that is in use."
            : null;

    private static async Task<string?> PractitionerProblemAsync(HospitalDbContext db, Guid? id, Guid? current, CancellationToken ct) =>
        id is { } value && value != current && !await db.Set<Practitioner>().AnyAsync(p => p.Id == value && p.IsActive, ct)
            ? "Choose a doctor who is in use."
            : null;

    private static async Task<string?> FacilitiesProblemAsync(HospitalDbContext db, List<Guid> ids, IReadOnlyCollection<Guid> current, CancellationToken ct)
    {
        var added = ids.Except(current).ToList();
        return added.Count > 0 && await db.Set<Facility>().CountAsync(f => added.Contains(f.Id) && f.IsActive, ct) != added.Count
            ? "Choose facilities that are in use."
            : null;
    }

    /// <summary>
    /// A logo, photo or signature must be an image uploaded as one (file category <paramref name="category"/>, see
    /// <see cref="MasterImages"/>) that documents can embed: PNG, JPEG or WebP of at most <see cref="DocumentAssets.MaxImageBytes"/>.
    /// The category is what keeps out every other stored image, including patients' photos, which carry no patient id on
    /// the file itself.
    /// </summary>
    internal static async Task<string?> ImageProblemAsync(HospitalDbContext db, Guid? id, Guid? current, string category, CancellationToken ct)
    {
        if (id is not { } value || value == current)
        {
            return null;
        }

        var file = await db.Set<StoredFile>().AsNoTracking().Where(f => f.Id == value)
            .Select(f => new { f.ContentType, f.SizeBytes, f.PatientId, f.Category })
            .FirstOrDefaultAsync(ct);
        return file switch
        {
            null => "The image was not found. Upload it again.",
            _ when file.PatientId is not null || file.Category != category => "Upload the image here: only an image uploaded for it can be used.",
            _ when !ImageTypes.Contains(file.ContentType) => "Use a PNG, JPEG or WebP image.",
            _ when file.SizeBytes > DocumentAssets.MaxImageBytes => "Use an image of 300 KB or less: documents leave out bigger images.",
            _ => null,
        };
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    // A state in India is kept as GST writes it ("TN" → "Tamil Nadu"), so what reads it can trust it.
    private static Address CleanAddress(Address? address) => address is null
        ? new Address()
        : new Address
        {
            Line1 = Clean(address.Line1),
            Line2 = Clean(address.Line2),
            City = Clean(address.City),
            District = Clean(address.District),
            State = (AddressValidator.InIndia(address) ? IndianStates.Name(address.State) : null) ?? Clean(address.State),
            PinCode = Clean(address.PinCode),
            Country = Clean(address.Country) ?? "India",
        };

    // A blank name is no name.
    private static Dictionary<string, string> CleanNames(IReadOnlyDictionary<string, string>? names) =>
        names?.Where(n => !string.IsNullOrWhiteSpace(n.Value)).ToDictionary(n => n.Key, n => n.Value.Trim(), StringComparer.Ordinal) ?? [];

    /// <summary>
    /// The languages a service may be named in, each marked when it is the local language of an active facility: the
    /// editor offers a name in each of those, for the facility's rate list to print (<see cref="LocalLanguages"/>).
    /// </summary>
    private static async Task<IResult> LocalLanguagesAtFacilities(HospitalDbContext db, ISettingsService settings, CancellationToken ct)
    {
        var facilities = await db.Set<Facility>().AsNoTracking().Where(f => f.IsActive)
            .Select(f => new { f.Id, f.Address, f.Gstin })
            .ToListAsync(ct);
        var local = new HashSet<string>(StringComparer.Ordinal);
        foreach (var facility in facilities)
        {
            if ((await LocalLanguages.OfFacilityAsync(settings, facility.Id, facility.Address, facility.Gstin, ct)).Language is { } language)
            {
                local.Add(language.Code);
            }
        }

        return TypedResults.Ok(LocalLanguages.All.Select(l => new LocalLanguageItem(l.Code, l.Name, local.Contains(l.Code))).ToList());
    }

    /// <summary>Field problems found against the database, answered together as one 400 validation problem.</summary>
    private sealed class FieldProblems
    {
        private readonly Dictionary<string, string[]> _fields = new(StringComparer.Ordinal);

        public void Add(string field, string? message)
        {
            if (message is not null)
            {
                _fields[field] = [message];
            }
        }

        public Error? ToError() => _fields.Count == 0 ? null : Error.Validation("validation", "Please correct the highlighted fields.", _fields);
    }
}
