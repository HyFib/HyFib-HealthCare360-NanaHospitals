using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// First names for the patients tests register with the duplicate check on, as the front office does. Every test of a run
/// registers into the same database, and registration is refused as a possible duplicate when a patient there has the
/// same first name and date of birth, or the same first name and mobile number (FO-01, <see cref="PatientDuplicateCheckTests"/>).
/// A first name from <see cref="FirstName"/> is one no other patient of the run has, so the check runs and matches no one,
/// whatever date of birth the test gives. Only the same mobile number with an age within a year still matches, which the
/// tests' random mobile numbers make a chance of well under one in a million runs.
/// </summary>
internal static class TestPatients
{
    /// <summary>
    /// The reason a test gives when it registers a patient with the duplicate check confirmed (<c>ConfirmedNotDuplicate:
    /// true</c>): a strong match found then takes one of at least 10 characters, which the audit trail keeps (FO-01).
    /// </summary>
    public const string NotDuplicateReason = "Registered by a test: a person of its own";

    /// <summary>
    /// Registers <paramref name="request"/> as the desk does. A confirmation must name the records the desk was shown (FO-01):
    /// when the duplicate check holds a registration that says the patient is somebody else (<c>ConfirmedNotDuplicate</c>),
    /// with 409 <c>patient.possible_duplicate</c> and the records found, it is sent again naming those records, with its reason
    /// (or <see cref="NotDuplicateReason"/>). Any other answer than 201 throws as the API client does (<see cref="HttpRequestException"/>,
    /// with the status and the problem), so a test can expect a refusal.
    /// </summary>
    public static async Task<PatientCreated> RegisterAsync(ApiClient desk, RegisterPatientRequest request)
    {
        using var response = await desk.SendRawAsync(HttpMethod.Post, "/api/v1/patients", request);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        if (response.StatusCode == HttpStatusCode.Conflict && request.ConfirmedNotDuplicate)
        {
            var problem = JsonDocument.Parse(body).RootElement;
            if (problem.TryGetProperty("code", out var code) && code.GetString() == "patient.possible_duplicate"
                && problem.TryGetProperty("data", out var shown) && shown.ValueKind == JsonValueKind.Array)
            {
                return await desk.PostAsync<PatientCreated>("/api/v1/patients", request with
                {
                    NotDuplicateReason = request.NotDuplicateReason ?? NotDuplicateReason,
                    NotDuplicateOf = [.. shown.EnumerateArray().Select(c => c.GetProperty("id").GetGuid())],
                });
            }
        }

        // Any other answer fails as the API client's would, so a test can expect a refusal (409 patient.abha_in_use, say).
        return await ApiClient.ReadAsync<PatientCreated>(response, HttpMethod.Post, "/api/v1/patients");
    }

    private static int _issued;

    /// <summary>
    /// <paramref name="name"/> and four letters that count up with every name given out: <c>Ravi</c> gives <c>Raviaaab</c>,
    /// the next call <c>Ashaaaac</c>, so no two first names from here are alike, even ignoring case.
    /// </summary>
    public static string FirstName(string name)
    {
        var number = Interlocked.Increment(ref _issued);
        var letters = new char[4];
        for (var i = letters.Length - 1; i >= 0; i--)
        {
            letters[i] = (char)('a' + (number % 26));
            number /= 26;
        }

        return name + new string(letters);
    }
}
