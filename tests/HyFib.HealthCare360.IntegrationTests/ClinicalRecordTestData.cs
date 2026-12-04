using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Platform.Numbering;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// What the tests of the clinical record's rules set up directly in the database (a record put in a sensitive category or
/// made restricted, a sign-off setting relaxed for a facility) and read back from it (a register's counter), and how they
/// read a refusal.
/// </summary>
internal static class ClinicalRecordTestData
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Puts the record in <paramref name="category"/>, as a diagnosis or the MTP register would.</summary>
    public static async Task PutInCategoryAsync(HospitalServer server, Guid patientId, SensitiveCategory category)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var patient = await db.Set<Patient>().SingleAsync(p => p.Id == patientId, Ct);
        patient.SensitiveCategories |= category;
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>Makes the record restricted (VIP), as the desk does at registration.</summary>
    public static async Task MakeRestrictedAsync(HospitalServer server, Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var patient = await db.Set<Patient>().SingleAsync(p => p.Id == patientId, Ct);
        patient.IsVip = true;
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>The last number <paramref name="series"/> issued in the facility (0 before the first).</summary>
    public static async Task<long> LastNumberAsync(HospitalServer server, NumberSeriesDefinition series, Guid facilityId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        return await db.Set<NumberSeries>().AsNoTracking()
            .Where(s => s.Key == series.Key && s.FacilityId == (series.PerFacility ? facilityId : null))
            .Select(s => (long?)s.CurrentValue)
            .FirstOrDefaultAsync(Ct) ?? 0;
    }

    /// <summary>Sets a facility's setting directly (a relaxed sign-off rule otherwise waits for a second administrator).</summary>
    public static async Task SetAsync(HospitalServer server, string key, bool value, Guid facilityId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ISettingsService>().SetAsync(key, value, facilityId, cancellationToken: Ct);
    }

    public static async Task RemoveAsync(HospitalServer server, string key, Guid facilityId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ISettingsService>().RemoveAsync(key, facilityId, Ct);
    }

    public static async Task<Guid> FacilityAsync(ApiClient user) => (await user.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("facilityId").GetGuid();

    /// <summary>The status and problem of a refused request: its code and detail (null when the body has none).</summary>
    public static async Task<(HttpStatusCode Status, string? Code, string? Detail)> RefusalAsync(ApiClient client, HttpMethod method, string path, object? body = null)
    {
        using var response = await client.SendRawAsync(method, path, body);
        var text = await response.Content.ReadAsStringAsync(Ct);
        if (string.IsNullOrWhiteSpace(text))
        {
            return (response.StatusCode, null, null);
        }

        var problem = JsonDocument.Parse(text).RootElement;
        return (response.StatusCode,
            problem.ValueKind == JsonValueKind.Object && problem.TryGetProperty("code", out var code) ? code.GetString() : null,
            problem.ValueKind == JsonValueKind.Object && problem.TryGetProperty("detail", out var detail) ? detail.GetString() : null);
    }

    /// <summary>The field a 400 names first (its <c>errors</c> member).</summary>
    public static async Task<IReadOnlyList<string>> FieldsAsync(ApiClient client, HttpMethod method, string path, object? body)
    {
        using var response = await client.SendRawAsync(method, path, body);
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync(Ct));
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct);
        return problem.TryGetProperty("errors", out var errors) ? [.. errors.EnumerateObject().Select(e => e.Name)] : [];
    }
}
