using System.Security.Cryptography;
using System.Text;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.Extensions.Logging;

namespace HyFib.HealthCare360.Modules.VirtualCare.Services;

/// <summary>
/// The limit on failed guest joins of a video consultation (TEL-01): joins with a link that does not work, a wrong or
/// expired token or no such consultation. They are counted per consultation link and per client address in the store
/// every server shares (<see cref="IClusterStore"/>), not per connection, so a new connection for each try buys no new
/// tries, whichever server answers. <see cref="MaxFailuresPerLink"/> failures on a link, or
/// <see cref="MaxFailuresPerAddress"/> from one address (more, as the patients of one mobile network can share one),
/// refuse every further guest join of that link or from that address, the right token included, until
/// <see cref="Lockout"/> passes without another failure. A new link for the consultation (re-sent by the front desk or
/// the doctor) starts its own count, so the patient is not kept out by somebody else's guessing.
/// <para>
/// The store keeps no address and no part of the link: a link is counted under a hash of its token's stored hash, and an
/// address under an HMAC with a key derived from the hospital's data key (every IPv4 address can be hashed in minutes, so
/// a plain hash would give them back). Reaching a limit is logged with the consultation's id only.
/// </para>
/// </summary>
public sealed class GuestJoinLimiter(IClusterStore store, IFieldProtector protector, ILogger<GuestJoinLimiter> logger)
{
    public const int MaxFailuresPerLink = 5;
    public const int MaxFailuresPerAddress = 20;
    public static readonly TimeSpan Lockout = TimeSpan.FromMinutes(15);

    /// <summary>What a client without a known address is counted as by <c>ClientAddresses</c>: never counted together.</summary>
    private const string UnknownAddress = "unknown";

    private readonly byte[] _addressKey = protector.DeriveKey("telehealth-guest-join-address");

    /// <summary>
    /// Whether guest joins of the consultation's current link (<paramref name="joinTokenHash"/>, null when it has none), or
    /// from <paramref name="address"/>, are refused for now. <paramref name="sessionId"/> is null for a consultation that
    /// does not exist, which has no link to count: only the address counts then.
    /// </summary>
    public async Task<bool> IsLockedAsync(Guid? sessionId, string? joinTokenHash, string? address, CancellationToken ct)
    {
        foreach (var (key, max, _) in Counts(sessionId, joinTokenHash, address))
        {
            if (await store.GetCountAsync(key, ct) >= max)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Counts a failed join against the consultation's current link (none when it does not exist) and the client's address.</summary>
    public async Task RecordFailureAsync(Guid? sessionId, string? joinTokenHash, string? address, CancellationToken ct)
    {
        foreach (var (key, max, isLink) in Counts(sessionId, joinTokenHash, address))
        {
            var count = await store.IncrementUntilQuietAsync(key, Lockout, ct);
            if (count.Count != max)
            {
                continue;
            }

            if (isLink)
            {
                logger.LogWarning(
                    "The join link of telehealth session {SessionId} refuses guests for {Minutes} minutes after {Failures} failed joins",
                    sessionId, (int)Lockout.TotalMinutes, max);
            }
            else
            {
                logger.LogWarning(
                    "A client address refuses telehealth guest joins for {Minutes} minutes after {Failures} failed joins",
                    (int)Lockout.TotalMinutes, max);
            }
        }
    }

    private IEnumerable<(string Key, int Max, bool IsLink)> Counts(Guid? sessionId, string? joinTokenHash, string? address)
    {
        if (sessionId is { } session)
        {
            var link = joinTokenHash is null ? "none" : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(joinTokenHash)), 0, 8);
            yield return ($"tele:join:link:{session:N}:{link}", MaxFailuresPerLink, true);
        }

        if (!string.IsNullOrEmpty(address) && address != UnknownAddress)
        {
            var hash = Convert.ToHexString(HMACSHA256.HashData(_addressKey, Encoding.UTF8.GetBytes(address)), 0, 16);
            yield return ("tele:join:ip:" + hash, MaxFailuresPerAddress, false);
        }
    }
}
