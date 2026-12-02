using System.Security.Claims;
using HyFib.HealthCare360.Modules.VirtualCare.Hubs;
using HyFib.HealthCare360.Platform.Security;

namespace HyFib.HealthCare360.Modules.VirtualCare.Tests;

/// <summary>
/// What a staff or portal connection to the telehealth hub may still call once the sign-in session behind it has ended or
/// its screen is locked (review ID-5): before, a connection outlived its session with no limit, and could still join,
/// admit, decline and chat. Leaving is always allowed; a locked screen keeps the call it is in running.
/// </summary>
public sealed class TelehealthSessionGateTests
{
    private static readonly Guid SessionId = Guid.CreateVersion7();

    private static ClaimsPrincipal Staff(bool withSession = true) => new(new ClaimsIdentity(
        [
            new(HcClaims.UserId, Guid.CreateVersion7().ToString()),
            new(HcClaims.UserType, HcClaims.StaffType),
            .. withSession ? new[] { new Claim(HcClaims.Session, SessionId.ToString()) } : [],
        ],
        "test"));

    [Theory]
    [InlineData(nameof(TelehealthHub.JoinAsClinician))]
    [InlineData(nameof(TelehealthHub.Admit))]
    [InlineData(nameof(TelehealthHub.SendChat))]
    [InlineData(nameof(TelehealthHub.SendIceCandidate))]
    public async Task An_active_session_may_call_anything(string method) =>
        (await Gate(SessionState.Active).RefusalAsync(Staff(), method, CancellationToken.None)).ShouldBeNull();

    [Theory]
    [InlineData(nameof(TelehealthHub.JoinAsClinician))]
    [InlineData(nameof(TelehealthHub.JoinAsPatient))]
    [InlineData(nameof(TelehealthHub.Admit))]
    [InlineData(nameof(TelehealthHub.Decline))]
    [InlineData(nameof(TelehealthHub.SendChat))]
    [InlineData(nameof(TelehealthHub.Refresh))]
    public async Task A_locked_screen_takes_no_new_action(string method) =>
        (await Gate(SessionState.Locked).RefusalAsync(Staff(), method, CancellationToken.None)).ShouldBe(TelehealthSessionGate.Locked);

    [Theory]
    [InlineData(nameof(TelehealthHub.SendOffer))]
    [InlineData(nameof(TelehealthHub.SendAnswer))]
    [InlineData(nameof(TelehealthHub.SendIceCandidate))]
    [InlineData(nameof(TelehealthHub.ChangeMediaMode))]
    [InlineData(nameof(TelehealthHub.ReportQuality))]
    [InlineData(nameof(TelehealthHub.Leave))]
    public async Task A_locked_screen_keeps_its_call_running_and_may_leave(string method) =>
        (await Gate(SessionState.Locked).RefusalAsync(Staff(), method, CancellationToken.None)).ShouldBeNull();

    [Theory]
    [InlineData(nameof(TelehealthHub.SendIceCandidate))]
    [InlineData(nameof(TelehealthHub.SendChat))]
    [InlineData(nameof(TelehealthHub.JoinAsClinician))]
    public async Task An_ended_session_may_call_nothing_but_leave(string method)
    {
        (await Gate(SessionState.Ended).RefusalAsync(Staff(), method, CancellationToken.None)).ShouldBe(TelehealthSessionGate.Ended);
        (await Gate(SessionState.Ended).RefusalAsync(Staff(), nameof(TelehealthHub.Leave), CancellationToken.None)).ShouldBeNull();
    }

    [Fact]
    public async Task A_signed_in_connection_without_a_session_is_treated_as_ended() =>
        (await Gate(SessionState.Active).RefusalAsync(Staff(withSession: false), nameof(TelehealthHub.Admit), CancellationToken.None))
            .ShouldBe(TelehealthSessionGate.Ended);

    [Fact]
    public async Task A_guest_has_no_session_to_check() =>
        (await Gate(SessionState.Ended).RefusalAsync(new ClaimsPrincipal(new ClaimsIdentity()), nameof(TelehealthHub.JoinAsGuest), CancellationToken.None))
            .ShouldBeNull();

    private static TelehealthSessionGate Gate(SessionState state) => new(new FixedSessions(state));

    private sealed class FixedSessions(SessionState state) : ISessionValidator
    {
        public ValueTask<SessionState> GetStateAsync(Guid sessionId, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(sessionId == SessionId ? state : SessionState.Ended);

        public void Invalidate(Guid sessionId)
        {
        }
    }
}
