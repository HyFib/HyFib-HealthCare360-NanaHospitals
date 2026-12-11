using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// The services a department charges by itself, which the EMR neither offers nor accepts as an order: every module's list,
/// asked together, says why each is not ordered.
/// </summary>
public sealed class ChargeOnlyServicesTests
{
    private sealed class Module(params (string Code, string Why)[] codes) : IChargeOnlyServices
    {
        public IReadOnlyDictionary<string, string> Codes { get; } = codes.ToDictionary(c => c.Code, c => c.Why);
    }

    [Fact]
    public void Every_modules_codes_are_asked_together_with_why_each_is_not_ordered()
    {
        var chargeOnly = new ChargeOnlyServices(
        [
            new Module(("DIA-DIALYZER", "the dialysis unit charges a new dialyzer at its first use")),
            new Module(("OT-GAS", "the theatre charges the gases it uses")),
        ]);

        chargeOnly.Codes.ShouldBe(["DIA-DIALYZER", "OT-GAS"], ignoreOrder: true);
        chargeOnly.WhyNotOrdered("DIA-DIALYZER").ShouldBe("the dialysis unit charges a new dialyzer at its first use");
        chargeOnly.WhyNotOrdered("DIA-SESSION").ShouldBeNull("a session is ordered");
        chargeOnly.WhyNotOrdered("dia-dialyzer").ShouldBeNull("codes are matched as the service catalogue holds them, as charges find them");
    }

    [Fact]
    public void A_code_two_modules_list_is_kept_once_and_none_is_no_list()
    {
        new ChargeOnlyServices([new Module(("X-1", "first")), new Module(("X-1", "second"))]).WhyNotOrdered("X-1").ShouldBe("first");
        new ChargeOnlyServices([]).Codes.ShouldBeEmpty();
    }
}
