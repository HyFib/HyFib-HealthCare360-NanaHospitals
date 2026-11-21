namespace HyFib.HealthCare360.Modules.VirtualCare.Domain;

/// <summary>
/// Who goes straight back into a running video consultation without the waiting room (TEL-03): a patient whose
/// connection dropped, as long as it is the same patient. A signed-in portal user is matched by their user id. A guest
/// (whoever opens the SMS/WhatsApp link) has none, and the link proves only that they may ask to join: a forwarded link
/// works for anyone it reaches. So each guest browser is given a re-join credential of its own when it joins, and only a
/// join presenting it goes back in, and only once the doctor has admitted that guest. Every other join of the link, the
/// patient's own in a new tab included, waits for the doctor as a new person.
/// <para>
/// The credential is 256 random bits, handed to the browser in the answer to its join, kept by the guest page for that tab
/// only (never in the link) and presented with the link's token on the next join. The participant row keeps only
/// SHA-256("rejoin:{sessionId}:{credential}"), compared in constant time, so a credential opens one consultation, and
/// only while it is in progress: it is worthless once the consultation ends. A guest the doctor removes from the call
/// loses it (the rows' hash is cleared), so it no longer opens anything.
/// </para>
/// <para>
/// The same browser joining again while it still waits (its connection dropped before the server noticed, or the page
/// was reloaded) takes over its waiting entry instead of adding a second one beside it (<see cref="StillWaitingAs"/>):
/// one browser, one entry, so whichever the doctor admits lets that browser in.
/// </para>
/// </summary>
public static class TelehealthRejoin
{
    /// <summary>Longer credentials are refused before hashing (a real one is 43 characters).</summary>
    public const int MaxCredentialLength = 128;

    public static string NewCredential() => SecretTokens.NewOpaqueToken(32);

    public static string Hash(Guid sessionId, string credential) => SecretTokens.Hash($"rejoin:{sessionId:N}:{credential}");

    /// <summary>Whether <paramref name="credential"/> could be a re-join credential at all (present, and not oversized).</summary>
    public static bool IsCredential(string? credential) => !string.IsNullOrEmpty(credential) && credential.Length <= MaxCredentialLength;

    /// <summary>
    /// The earlier, admitted participant a patient-side join of <paramref name="role"/> comes back as, or null when it waits
    /// for the doctor: always unless the consultation is in progress; a signed-in patient (<paramref name="userId"/>) as the
    /// same user; a guest only with the <paramref name="credential"/> given to an admitted guest of this consultation, and
    /// not taken back by the doctor removing that guest from the call.
    /// </summary>
    public static TelehealthParticipant? ReturningAs(
        TelehealthSession session, TelehealthRole role, Guid? userId, string? credential, IEnumerable<TelehealthParticipant> earlier)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(earlier);
        if (session.Status != TelehealthStatus.InProgress)
        {
            return null;
        }

        var admitted = earlier.Where(p => p.SessionId == session.Id && p.Role == role && p.AdmittedAt is not null);
        return role switch
        {
            TelehealthRole.Patient when userId is { } user => admitted.FirstOrDefault(p => p.UserId == user),
            TelehealthRole.Guest when IsCredential(credential) => admitted.FirstOrDefault(p => Matches(session.Id, credential!, p.RejoinTokenHash)),
            _ => null,
        };
    }

    /// <summary>
    /// The guest of this open consultation still in the waiting room (neither admitted nor gone) whose browser holds
    /// <paramref name="credential"/>, or null: the same browser joining again takes over that entry, rather than adding a
    /// second one the doctor cannot tell from it.
    /// </summary>
    public static TelehealthParticipant? StillWaitingAs(TelehealthSession session, string? credential, IEnumerable<TelehealthParticipant> earlier)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(earlier);
        if (session.IsClosed || !IsCredential(credential))
        {
            return null;
        }

        return earlier.FirstOrDefault(p => p.SessionId == session.Id && p.Role == TelehealthRole.Guest && p.IsWaiting
                                           && Matches(session.Id, credential!, p.RejoinTokenHash));
    }

    private static bool Matches(Guid sessionId, string credential, string? storedHash) =>
        !string.IsNullOrEmpty(storedHash) && SecretTokens.FixedTimeEquals(storedHash, Hash(sessionId, credential));
}
