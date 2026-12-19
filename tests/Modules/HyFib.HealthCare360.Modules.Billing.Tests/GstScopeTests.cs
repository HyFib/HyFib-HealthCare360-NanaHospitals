using HyFib.HealthCare360.Modules.Billing.Services;

namespace HyFib.HealthCare360.Modules.Billing.Tests;

/// <summary>
/// Each GSTIN's returns take the documents issued under it: once the pharmacy has its own GSTIN, its invoices go into its
/// returns and never into the hospital's, and what was issued under the hospital's GSTIN stays there.
/// </summary>
public sealed class GstScopeTests
{
    private const string Hospital = "33AAACN1234F1Z4";
    private const string Pharmacy = "33AABCP5678G1ZB";

    [Fact]
    public void The_hospitals_returns_hold_its_own_documents_and_not_the_pharmacys()
    {
        var scope = new GstScope(Hospital, [Guid.NewGuid()], GstRegistrationKind.Hospital);
        scope.Holds(null).ShouldBeTrue();
        scope.Holds(Hospital).ShouldBeTrue();
        scope.Holds(Pharmacy).ShouldBeFalse();
    }

    [Fact]
    public void The_pharmacys_returns_hold_only_what_was_issued_under_its_gstin()
    {
        var scope = new GstScope(Pharmacy, [Guid.NewGuid()], GstRegistrationKind.Pharmacy);
        scope.Holds(Pharmacy).ShouldBeTrue();
        scope.Holds(" 33aabcp5678g1zb ").ShouldBeTrue();
        scope.Holds(null).ShouldBeFalse();
        scope.Holds(Hospital).ShouldBeFalse();
    }
}
