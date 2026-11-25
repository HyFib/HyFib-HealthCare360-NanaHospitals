using HyFib.HealthCare360.Modules.Interop.Domain;
using HyFib.HealthCare360.Modules.Interop.Services;

namespace HyFib.HealthCare360.Modules.Interop.Tests;

public sealed class AbdmConsentLifecycleTests
{
    [Theory]
    [InlineData("REVOKED")]
    [InlineData("expired")]
    [InlineData("Denied")]
    public void An_ended_consent_stays_ended_when_a_grant_arrives_late(string current) =>
        AbdmConsentLifecycle.MayChange(current, "GRANTED").ShouldBeFalse();

    [Theory]
    [InlineData("GRANTED", "GRANTED")]
    [InlineData("GRANTED", "REVOKED")]
    [InlineData("GRANTED", "EXPIRED")]
    [InlineData("REQUESTED", "GRANTED")]
    [InlineData(null, "GRANTED")]
    public void A_live_consent_may_change(string? current, string next) =>
        AbdmConsentLifecycle.MayChange(current, next).ShouldBeTrue();

    [Fact]
    public void An_ended_consent_may_be_ended_again_the_same_way() => AbdmConsentLifecycle.MayChange("REVOKED", "REVOKED").ShouldBeTrue();

    [Theory]
    [InlineData(AbdmConsentRequestStatus.Revoked)]
    [InlineData(AbdmConsentRequestStatus.Expired)]
    [InlineData(AbdmConsentRequestStatus.Denied)]
    public void An_ended_consent_request_is_not_reopened_by_a_grant(AbdmConsentRequestStatus current) =>
        AbdmConsentLifecycle.MayChange(current, AbdmConsentRequestStatus.Granted).ShouldBeFalse();

    [Theory]
    [InlineData(AbdmConsentRequestStatus.Sent)]
    [InlineData(AbdmConsentRequestStatus.Requested)]
    [InlineData(AbdmConsentRequestStatus.Granted)]
    public void A_live_consent_request_may_be_granted(AbdmConsentRequestStatus current) =>
        AbdmConsentLifecycle.MayChange(current, AbdmConsentRequestStatus.Granted).ShouldBeTrue();

    [Fact]
    public void A_consent_requests_days_are_the_hospitals_calendar_days()
    {
        // Data to be erased after 10 March is erased at the end of 10 March IST (18:29:59 UTC), not 05:29 IST on 11 March.
        var erase = AbdmConsentRequestService.EndOfDay(new DateOnly(2026, 3, 10));
        erase.UtcDateTime.ShouldBe(new DateTime(2026, 3, 10, 18, 29, 59, DateTimeKind.Utc), TimeSpan.FromSeconds(1));
        Inpatient.Domain.IndiaClock.LocalDate(erase).ShouldBe(new DateOnly(2026, 3, 10));

        // From 1 March means from 00:00 IST that day (18:30 UTC on 28 February), and reads back as 1 March.
        var from = AbdmConsentRequestService.StartOfDay(new DateOnly(2026, 3, 1));
        from.UtcDateTime.ShouldBe(new DateTime(2026, 2, 28, 18, 30, 0, DateTimeKind.Utc));
        Inpatient.Domain.IndiaClock.LocalDate(from).ShouldBe(new DateOnly(2026, 3, 1));
    }

}
