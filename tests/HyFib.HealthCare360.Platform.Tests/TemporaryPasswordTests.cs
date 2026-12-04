using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Security;

namespace HyFib.HealthCare360.Platform.Tests;

public sealed class TemporaryPasswordTests
{
    [Fact]
    public void A_drawn_code_attackers_try_is_drawn_again_rather_than_given_out()
    {
        // A random code can match the breached-password set by chance; the policy would then refuse the account's creation.
        var draws = new Queue<string>(["qwerty123456", "password", "KX7P-M3QD-9TRW"]);

        var password = AccessAdminEndpoints.GenerateTemporaryPassword(draws.Dequeue);

        password.ShouldBe("KX7P-M3QD-9TRW");
        draws.ShouldBeEmpty();
    }

    [Fact]
    public void A_temporary_password_passes_the_password_policy()
    {
        var password = AccessAdminEndpoints.GenerateTemporaryPassword();

        password.ShouldMatch("^[A-Z2-9]{4}-[A-Z2-9]{4}-[A-Z2-9]{4}$");
        PasswordPolicy.IsKnownToAttackers(password).ShouldBeFalse();
    }
}
