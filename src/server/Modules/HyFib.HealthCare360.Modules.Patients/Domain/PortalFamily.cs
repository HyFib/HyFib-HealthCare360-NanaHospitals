using System.Linq.Expressions;

namespace HyFib.HealthCare360.Modules.Patients.Domain;

/// <summary>What the linked patient is to the family member who sees their records.</summary>
public enum FamilyRelation
{
    Parent = 0,
    Child,
    Spouse,
    Sibling,
    Grandparent,
    Grandchild,
    Other,
}

public enum FamilyLinkSource
{
    /// <summary>
    /// Made by staff at the front desk after checking identities and recording the patient's consent, with a code sent to
    /// the patient's own number and one sent to the family member's.
    /// </summary>
    FrontDesk = 0,

    /// <summary>Made in the portal with a code sent to the patient's own mobile number.</summary>
    PortalCode,
}

/// <summary>
/// Lets the portal account of <see cref="AccountPhone"/> see the records of a patient registered under another mobile
/// number (PP-01). Everyone registered with the account's own number is its family without a link. A link is made at the
/// front desk, when staff have checked who both people are and recorded the patient's consent, or in the portal, when the
/// account holder enters a code sent to the patient's own mobile number. The patient, the account holder or staff can
/// end it at any time, and it stops at once wherever the portal checks whose records an account may see.
/// <para>
/// A link shows the patient's records only once the family member's number is proved to be theirs
/// (<see cref="AccountPhoneConfirmedAt"/>): a number typed at the desk with one digit wrong belongs to a stranger, who could
/// sign in with it and see everything the link gives.
/// </para>
/// </summary>
public sealed class PortalFamilyLink : AuditableEntity
{
    /// <summary>The mobile number (E.164) the family member signs in to the portal with.</summary>
    public string AccountPhone { get; set; } = string.Empty;

    public Guid PatientId { get; set; }
    public FamilyRelation Relation { get; set; }
    public FamilyLinkSource Source { get; set; }
    public DateTimeOffset LinkedAt { get; set; }

    /// <summary>The member of staff at the front desk, or the portal user who entered the code.</summary>
    public Guid? LinkedByUserId { get; set; }

    /// <summary>Front desk: who agreed, the patient or, for a child or a patient who cannot, their guardian.</summary>
    public string? ConsentGivenBy { get; set; }

    /// <summary>The patient's number the code was sent to (the one the patient read out at the desk, or passed on).</summary>
    public string? CodeSentTo { get; set; }

    /// <summary>
    /// When <see cref="AccountPhone"/> was proved to be the family member's: at the front desk, the code sent to it came back
    /// as the family member read it out; in the portal, the account holder signed in with it by a code sent to it. Until then
    /// the link shows nothing (<see cref="InForce"/>). Links the desk made before the second code was asked for were never
    /// proved, and were ended when it began to be.
    /// </summary>
    public DateTimeOffset? AccountPhoneConfirmedAt { get; set; }

    public DateTimeOffset? RevokedAt { get; set; }
    public Guid? RevokedByUserId { get; set; }
    public string? RevokedReason { get; set; }

    public bool IsActive => RevokedAt is null;

    /// <summary>
    /// The links that show the patient's records to their account (<see cref="IsActive"/>, and the family member's number
    /// proved): every reader of whose records an account sees goes through this, so a link never shows anything unproved.
    /// </summary>
    public static Expression<Func<PortalFamilyLink, bool>> InForce { get; } = l => l.RevokedAt == null && l.AccountPhoneConfirmedAt != null;

    public Result Revoke(string reason, Guid? userId, DateTimeOffset now)
    {
        if (RevokedAt is not null)
        {
            return Error.Rule("portal.family_link_ended", "This family member can no longer see the records.");
        }

        RevokedAt = now;
        RevokedByUserId = userId;
        RevokedReason = reason.Trim();
        return Result.Success();
    }
}

/// <summary>
/// A code sent to a patient's own mobile number when a portal account asks to see their records (PP-01). The account
/// holder enters it to make the link: the patient agrees by passing it on. A request that matches no patient is kept too,
/// with no patient and no message sent, so the portal never tells whether a UHID and a mobile number belong together.
/// <para>
/// At the front desk a second code goes to the family member's own number (<see cref="MemberCodeHash"/>): the patient's
/// code says the patient agrees, the family member's that the number staff typed is theirs. Both are entered in one try.
/// </para>
/// </summary>
public sealed class PortalFamilyCode : Entity
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
    public const int MaxAttempts = 5;

    /// <summary>The account asking, by the number it signs in with (E.164).</summary>
    public string AccountPhone { get; set; } = string.Empty;

    /// <summary>The number entered for the patient, and the one the code went to when a patient matched.</summary>
    public string TargetPhone { get; set; } = string.Empty;

    public Guid? PatientId { get; set; }
    public FamilyRelation Relation { get; set; }
    public string? CodeHash { get; set; }

    /// <summary>
    /// Front desk: the hash of the code sent to the family member's own number (<see cref="AccountPhone"/>), which they read
    /// out at the desk. None in the portal, where the account holder signed in with that number by a code already.
    /// </summary>
    public string? MemberCodeHash { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public int Attempts { get; set; }
    public DateTimeOffset? ConsumedAt { get; set; }

    /// <summary>A code the front desk sent: one to the patient's number and one to the family member's.</summary>
    public bool IsFrontDesk => MemberCodeHash is not null;

    public bool IsOpen(DateTimeOffset now) => ConsumedAt is null && ExpiresAt > now && Attempts < MaxAttempts;

    /// <summary>
    /// Checks an entered code against <paramref name="enteredHash"/>, the hash of what was typed. Each try counts, and a
    /// request that matched no patient never succeeds. A code the front desk sent needs its second code too
    /// (<see cref="Verify(string, string?, DateTimeOffset)"/>), so it never succeeds here.
    /// </summary>
    public Result<Guid> Verify(string enteredHash, DateTimeOffset now) => Verify(enteredHash, null, now);

    /// <summary>
    /// Checks the codes entered in one try: <paramref name="enteredHash"/> for the code sent to the patient's number and,
    /// for a code the front desk sent, <paramref name="enteredMemberHash"/> for the one sent to the family member's
    /// (<see cref="MemberCodeHash"/>). The try counts once whichever is wrong, and the refusal names each wrong one
    /// (<c>code</c>, <c>memberCode</c>), so the desk can tell a number typed wrong from a code read out wrong.
    /// </summary>
    public Result<Guid> Verify(string enteredHash, string? enteredMemberHash, DateTimeOffset now)
    {
        if (!IsOpen(now))
        {
            return Error.Rule("portal.family_code_expired", "This code can no longer be used. Ask for a new one.");
        }

        Attempts++;
        var codeWrong = PatientId is null || CodeHash is null || !SecretTokens.FixedTimeEquals(CodeHash, enteredHash);
        var memberWrong = MemberCodeHash is not null
                          && (enteredMemberHash is null || !SecretTokens.FixedTimeEquals(MemberCodeHash, enteredMemberHash));
        if (codeWrong || memberWrong)
        {
            var fields = new Dictionary<string, string[]>();
            if (codeWrong)
            {
                fields["code"] = ["The code is incorrect."];
            }

            if (memberWrong)
            {
                fields["memberCode"] = ["The code is incorrect."];
            }

            return Error.Validation("validation", "The code is incorrect.", fields);
        }

        ConsumedAt = now;
        return PatientId!.Value;
    }
}
