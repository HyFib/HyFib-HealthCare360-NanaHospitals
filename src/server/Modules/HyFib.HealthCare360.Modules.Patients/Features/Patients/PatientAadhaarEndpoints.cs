using HyFib.HealthCare360.Modules.Patients.Services;

namespace HyFib.HealthCare360.Modules.Patients.Features.Patients;

/// <summary>Whether a patient's Aadhaar number is on record.</summary>
/// <param name="Last4">Its last four digits; null when none is on record.</param>
/// <param name="InFull">The full number is on record; false with <paramref name="Last4"/> when only those digits are.</param>
public sealed record PatientAadhaarDto(string? Last4, bool InFull);

/// <summary>An Aadhaar number a patient gives at a desk, for a record that has none (or only its last four digits).</summary>
/// <param name="Consent">The patient, told why it is asked for and that giving it is their choice, agreed to give it.</param>
public sealed record RecordPatientAadhaarRequest(string AadhaarNumber, bool Consent);

public sealed class RecordPatientAadhaarRequestValidator : AbstractValidator<RecordPatientAadhaarRequest>
{
    public RecordPatientAadhaarRequestValidator()
    {
        RuleFor(x => x.AadhaarNumber).Must(number => AadhaarCustody.Digits(number) is not null).WithMessage(AadhaarCustody.InvalidMessage);
        RuleFor(x => x.Consent).Equal(true).WithMessage(AadhaarCustody.ConsentMessage);
    }
}

/// <summary>/api/v1/patients/{id}/aadhaar — the patient's Aadhaar number at the OP, IP and lab desks, and opening it in full.</summary>
internal static class PatientAadhaarEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/patients/{patientId:guid}/aadhaar").WithTags("Patients");

        group.MapGet("/", async (Guid patientId, PatientAadhaarService aadhaar, CancellationToken ct) => (await aadhaar.GetAsync(patientId, ct)).ToOk())
            .RequirePermission(PatientsPermissions.Read);
        group.MapPost("/", async (Guid patientId, RecordPatientAadhaarRequest request, PatientAadhaarService aadhaar, CancellationToken ct) =>
                (await aadhaar.RecordAsync(patientId, request, ct)).ToOk())
            .RequirePermission(PatientsPermissions.AadhaarRecord).WithValidation<RecordPatientAadhaarRequest>();

        // The answer is the number itself, so it is never kept for a retry (the idempotency store).
        group.MapPost("/open", async (Guid patientId, OpenAadhaarRequest request, PatientAadhaarService aadhaar, CancellationToken ct) =>
                (await aadhaar.OpenAsync(patientId, request, ct)).ToOk())
            .RequirePermission(PlatformPermissions.AadhaarOpen).WithValidation<OpenAadhaarRequest>().WithoutStoredResponse();
    }
}
