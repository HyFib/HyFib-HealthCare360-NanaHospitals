using HyFib.HealthCare360.Platform.Http;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Records made before request hashes were keyed (review of 2 December 2026, ID-1) kept a plain SHA-256 of a body that
/// gives the password again, and the recovery key's answer with it. The server deletes those as it starts; every other
/// record, and every record with a keyed hash, stays to answer its retry.
/// </summary>
public sealed class IdempotencyPasswordHashCleanupTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_plain_hashes_of_requests_that_gave_the_password_again_are_deleted()
    {
        var scope = "it-cleanup-" + Guid.NewGuid().ToString("N");
        string[] gavePassword =
        [
            $"/api/v1/auth/sessions/{Guid.NewGuid()}/end", "/api/v1/auth/sessions/end-others", "/api/v1/admin/sessions/end-all",
            "/api/v1/admin/backups/recovery-key", "/api/v1/admin/system/keys/data/k-2026/retire",
        ];
        await using (var setup = server.Services.CreateAsyncScope())
        {
            var db = setup.ServiceProvider.GetRequiredService<HospitalDbContext>();
            foreach (var path in gavePassword)
            {
                db.Add(Record(scope, path, new string('A', 64)));
            }

            db.Add(Record(scope, "/api/v1/admin/sessions/end-all", IdempotencyMiddleware.KeyedHashPrefix + "keyed"));
            db.Add(Record(scope, "/api/v1/patients", new string('B', 64)));
            await db.SaveChangesAsync(Ct);
        }

        await using var check = server.Services.CreateAsyncScope();
        var context = check.ServiceProvider.GetRequiredService<HospitalDbContext>();
        (await IdempotencyCleanupService.RemovePasswordHashesAsync(context, Ct)).ShouldBeGreaterThanOrEqualTo(gavePassword.Length);

        var left = await context.Set<IdempotencyRecord>().AsNoTracking().Where(r => r.Scope == scope).Select(r => r.Path).ToListAsync(Ct);
        left.Order(StringComparer.Ordinal).ShouldBe(["/api/v1/admin/sessions/end-all", "/api/v1/patients"]);
    }

    private static IdempotencyRecord Record(string scope, string path, string hash) => new()
    {
        Scope = scope,
        Key = Guid.NewGuid().ToString(),
        RequestHash = hash,
        Method = "POST",
        Path = path,
        State = IdempotencyState.Completed,
        StatusCode = 200,
        CreatedAt = DateTimeOffset.UtcNow,
        ExpiresAt = DateTimeOffset.UtcNow.AddHours(24),
    };
}
