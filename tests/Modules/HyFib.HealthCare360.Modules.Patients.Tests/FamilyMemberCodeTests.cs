using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.Modules.Patients.Tests;

/// <summary>
/// A family link at the front desk needs the family member's number proved (FO-1): a second code goes to it, and the desk
/// enters both in one try. A link shows the patient's records only once its number is proved (<see cref="PortalFamilyLink.InForce"/>).
/// </summary>
public sealed class FamilyMemberCodeTests
{
    private static readonly DateTimeOffset Sent = new(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Patient = Guid.CreateVersion7();

    [Fact]
    public void Both_codes_right_make_the_link()
    {
        var code = DeskCode("482913", "715264");

        var verified = code.Verify(SecretTokens.Hash("482913"), SecretTokens.Hash("715264"), Sent.AddMinutes(3));

        verified.Value.ShouldBe(Patient);
        code.ConsumedAt.ShouldBe(Sent.AddMinutes(3));
        code.Attempts.ShouldBe(1);
    }

    [Fact]
    public void The_patients_code_alone_shares_nothing()
    {
        var code = DeskCode("482913", "715264");

        var alone = code.Verify(SecretTokens.Hash("482913"), null, Sent.AddMinutes(1));

        alone.Error!.Fields!.Keys.ShouldBe(["memberCode"]);
        code.ConsumedAt.ShouldBeNull();
        code.Attempts.ShouldBe(1, "a try without the family member's code counts");
    }

    [Fact]
    public void A_wrong_family_members_code_is_named_and_counts_once()
    {
        var code = DeskCode("482913", "715264");

        var wrong = code.Verify(SecretTokens.Hash("482913"), SecretTokens.Hash("000000"), Sent.AddMinutes(1));

        wrong.Error!.Type.ShouldBe(ErrorType.Validation);
        wrong.Error.Fields!.Keys.ShouldBe(["memberCode"], "the desk is told which code is wrong: here, perhaps the number typed");
        code.Attempts.ShouldBe(1);
    }

    [Fact]
    public void Both_codes_wrong_are_both_named_in_one_try()
    {
        var code = DeskCode("482913", "715264");

        var wrong = code.Verify(SecretTokens.Hash("111111"), SecretTokens.Hash("000000"), Sent.AddMinutes(1));

        wrong.Error!.Fields!.Keys.ShouldBe(["code", "memberCode"], ignoreOrder: true);
        code.Attempts.ShouldBe(1);
    }

    [Fact]
    public void Five_tries_spend_the_pair()
    {
        var code = DeskCode("482913", "715264");
        for (var i = 0; i < PortalFamilyCode.MaxAttempts; i++)
        {
            code.Verify(SecretTokens.Hash("482913"), SecretTokens.Hash("000000"), Sent.AddMinutes(1));
        }

        code.Verify(SecretTokens.Hash("482913"), SecretTokens.Hash("715264"), Sent.AddMinutes(2)).Error!.Code.ShouldBe("portal.family_code_expired");
    }

    [Fact]
    public void A_desk_code_cannot_be_used_as_a_portal_code()
    {
        // The portal enters one code: a pair the desk sent never succeeds there, even with the patient's code right.
        var code = DeskCode("482913", "715264");

        code.IsFrontDesk.ShouldBeTrue();
        code.Verify(SecretTokens.Hash("482913"), Sent.AddMinutes(1)).IsFailure.ShouldBeTrue();
    }

    [Fact]
    public void A_portal_code_needs_only_its_one_code()
    {
        var code = new PortalFamilyCode
        {
            AccountPhone = "+919800000001",
            TargetPhone = "+919800000002",
            PatientId = Patient,
            CodeHash = SecretTokens.Hash("482913"),
            CreatedAt = Sent,
            ExpiresAt = Sent + PortalFamilyCode.Lifetime,
        };

        code.IsFrontDesk.ShouldBeFalse();
        code.Verify(SecretTokens.Hash("482913"), Sent.AddMinutes(1)).Value.ShouldBe(Patient);
    }

    [Fact]
    public void A_link_is_in_force_only_once_its_number_is_proved_and_while_it_is_not_ended()
    {
        var inForce = PortalFamilyLink.InForce.Compile();
        var proved = Link(confirmedAt: Sent);
        var unproved = Link(confirmedAt: null);
        var ended = Link(confirmedAt: Sent);
        ended.Revoke("Patient asked", null, Sent.AddDays(1));

        inForce(proved).ShouldBeTrue();
        inForce(unproved).ShouldBeFalse("a number typed at the desk and never proved shows nothing");
        inForce(ended).ShouldBeFalse();
        unproved.IsActive.ShouldBeTrue("not ended, but not in force either");
    }

    private static PortalFamilyCode DeskCode(string patientCode, string memberCode) => new()
    {
        AccountPhone = "+919800000001",
        TargetPhone = "+919800000002",
        PatientId = Patient,
        Relation = FamilyRelation.Parent,
        CodeHash = SecretTokens.Hash(patientCode),
        MemberCodeHash = SecretTokens.Hash(memberCode),
        CreatedAt = Sent,
        ExpiresAt = Sent + PortalFamilyCode.Lifetime,
    };

    private static PortalFamilyLink Link(DateTimeOffset? confirmedAt) => new()
    {
        AccountPhone = "+919800000001",
        PatientId = Patient,
        Relation = FamilyRelation.Parent,
        Source = FamilyLinkSource.FrontDesk,
        LinkedAt = Sent,
        AccountPhoneConfirmedAt = confirmedAt,
    };
}
