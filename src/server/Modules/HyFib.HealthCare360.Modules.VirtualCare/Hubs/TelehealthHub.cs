using HyFib.HealthCare360.Modules.Patients;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.VirtualCare.Domain;
using HyFib.HealthCare360.Modules.VirtualCare.Features.Telehealth;
using HyFib.HealthCare360.Modules.VirtualCare.Services;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Realtime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;

namespace HyFib.HealthCare360.Modules.VirtualCare.Hubs;

/// <summary>
/// WebRTC signalling for 1:1 video consultations at <c>/hubs/telehealth</c> (TEL-02/03/05). Three ways in:
/// staff with a JWT and <c>telehealth.consult</c>; portal patients with a JWT whose <c>PortalPatientScope</c> covers
/// the session's patient on the account's own number (a family member it reaches only through a family link, from a number
/// of their own, joins as a guest under their own name: <see cref="JoinAsPatient"/>); and guests holding the time-limited
/// join token from the SMS/WhatsApp link, who give their own
/// name (<see cref="TelehealthGuestName"/>). Patients wait in a virtual waiting room until a clinician admits them; only
/// participants in the call may exchange offers, answers, ICE candidates and chat, a patient-side connection's offers,
/// answers and ICE candidates go only to the doctor's connections, and the doctor can turn away anyone waiting and remove
/// a guest from the call. A patient whose connection dropped goes straight back into a running call
/// only as the same patient: the same portal user, or the same guest browser holding the re-join credential it was given
/// (<see cref="TelehealthRejoin"/>), which the lock on failed joins never keeps out. Anyone else the link reaches waits,
/// and the doctor admits or declines them. Failed guest joins are limited per link and per client address, whichever
/// connection or server they come to (<see cref="GuestJoinLimiter"/>). Admitting and declining change a person only while
/// they are still where the doctor's screen showed them, so the two never both apply to one person, and each is audited
/// with who did it. The hub itself allows
/// anonymous connections (guests have no JWT) and authorises every call. Each method says who may call it, as SignalR
/// reads only a method's own attributes (the class's <c>[AllowAnonymous]</c> lets guests connect, not call): the methods a
/// guest calls are <see cref="AnyCallerAttribute"/>, and each finds its caller itself, by the link's token or by the seat
/// its connection joined with; the joins for staff and portal users, and admitting and declining, are <c>[Authorize]</c>,
/// so SignalR refuses them to anyone not signed in before they run. Media never passes through the server. Presence
/// is kept in the database (with connection ids) so any API node behind the Redis backplane can admit a patient who is
/// connected to another node. While video consultations are switched off for the consultation's facility nobody can join
/// it (every join checks), so nobody can signal, admit or chat in it either; a call already running is not cut off.
/// </summary>
[AllowAnonymous]
public sealed class TelehealthHub(
    HospitalDbContext db,
    IPermissionService permissions,
    VirtualCareSettings settings,
    TelehealthBroadcaster broadcaster,
    GuestJoinLimiter joinLimits,
    ClientAddresses addresses,
    IFeatureFlags features,
    IAuditLogger audit,
    INotificationService notifications,
    TimeProvider time,
    ILogger<TelehealthHub> logger) : Hub
{
    public const string Path = "/hubs/telehealth";

    /// <summary>
    /// The refusal while a link (or an address) is at its limit of failed joins; the portal recognises "too many attempts".
    /// </summary>
    public static readonly string TooManyJoins =
        $"Too many attempts to join with this link. Please try again in {(int)GuestJoinLimiter.Lockout.TotalMinutes} minutes, "
        + "or ask the hospital to send a new link.";

    private const int MaxSdpLength = 30_000;
    private const int MaxCandidateLength = 2_000;

    /// <summary>
    /// Guest joins one connection may have refused before it is closed, as tries on an open WebSocket are not requests the
    /// per-address rate limit sees. The limit on failed joins itself is the link's and the address's
    /// (<see cref="GuestJoinLimiter"/>).
    /// </summary>
    private const int MaxRefusedJoinsPerConnection = 5;

    private const int RecentMessages = 50;
    private const string SeatPrefix = "tele-seat:";
    private const string QualityPrefix = "tele-quality:";
    private const string RefusedJoinsKey = "tele-refused-joins";
    private static readonly TimeSpan QualityWriteInterval = TimeSpan.FromSeconds(15);

    private CancellationToken Aborted => Context.ConnectionAborted;

    // ------------------------------------------------------------------ joining

    /// <summary>A doctor opens the consultation: joins the room directly and sees the waiting room.</summary>
    [Authorize]
    public async Task<TelehealthJoinResult> JoinAsClinician(Guid sessionId)
    {
        var caller = new HubCallerUser(Context.User);
        if (caller.UserId is not { } userId || caller.IsPatient || caller.IsRestricted
            || !await permissions.HasPermissionAsync(userId, VirtualCarePermissions.TelehealthConsult, Aborted))
        {
            throw new HubException("You are not allowed to run video consultations.");
        }

        var session = await FindAsync(sessionId) ?? throw new HubException("Consultation not found.");
        if (caller.FacilityId is { } facilityId && facilityId != session.FacilityId)
        {
            throw new HubException("This consultation belongs to another branch. Switch facility first.");
        }

        if (session.IsClosed)
        {
            throw new HubException("This consultation is closed.");
        }

        // The consultation shows the patient and their chat: the same rule as opening their chart (restricted records,
        // sensitive categories, break-the-glass), judged for the hub caller as the REST endpoints judge their caller.
        var chart = await new PatientAccessGuard(db, caller, permissions, audit, notifications, time).EnsureCanOpenChartAsync(session.PatientId, Aborted);
        if (chart.IsFailure)
        {
            throw new HubException(chart.Error!.Message);
        }

        await EnsureVideoOnAsync(session, forPatients: false);
        var now = time.GetUtcNow();
        var participant = new TelehealthParticipant
        {
            SessionId = sessionId,
            Role = TelehealthRole.Clinician,
            UserId = userId,
            DisplayName = caller.DisplayName ?? "Doctor",
            ConnectionId = Context.ConnectionId,
            JoinedAt = now,
            AdmittedAt = now,
        };
        db.Add(participant);
        await db.SaveChangesAsync(Aborted);

        await Groups.JoinAsync(Context.ConnectionId, TelehealthGroups.Room(sessionId), Aborted);
        await Groups.JoinAsync(Context.ConnectionId, TelehealthGroups.Clinicians(sessionId), Aborted);
        Remember(sessionId, new Seat(participant.Id, TelehealthRole.Clinician, participant.DisplayName, userId, Admitted: true));
        await Clients.OthersInGroup(TelehealthGroups.Room(sessionId)).SendAsync(
            "participantJoined", new { participantId = participant.Id, role = participant.Role, name = participant.DisplayName }, Aborted);

        await audit.WriteAsync(
            new AuditEntry(AuditCategories.PhiAccess, "patient.accessed", "Joined a telehealth consultation")
            {
                PatientId = session.PatientId,
                EntityType = nameof(TelehealthSession),
                EntityId = sessionId.ToString(),
                UserId = userId,
                UserName = caller.UserName,
            },
            Aborted);

        return await JoinResultAsync(session, participant, inCall: true);
    }

    /// <summary>
    /// A signed-in portal patient (or a family member sharing the verified mobile number) enters the waiting room as the
    /// patient. A family member who reaches the patient through a family link, from a mobile number of their own, is not the
    /// patient: they join as a guest under their own name (<see cref="FamilyMemberName"/>), wait for the doctor as anyone the
    /// link reaches does, and the doctor can remove them from the call, which a portal patient never is.
    /// </summary>
    [Authorize]
    public async Task<TelehealthJoinResult> JoinAsPatient(Guid sessionId)
    {
        var caller = new HubCallerUser(Context.User);
        if (caller.UserId is not { } userId || !caller.IsPatient || caller.IsRestricted
            || !await permissions.HasPermissionAsync(userId, PatientsPermissions.Portal, Aborted))
        {
            throw new HubException("Please sign in to the patient portal first.");
        }

        // The hub is open to guests, so the portal switch is checked here rather than by the gate on signed-in requests.
        if (!await features.IsEnabledAsync(FeatureKeys.PatientPortal, null, Aborted))
        {
            throw new HubException("The patient portal is not available right now. Please join with the link sent to you by SMS.");
        }

        var session = await FindAsync(sessionId);
        var scope = new PortalPatientScope(db, caller);
        if (session is null || !await scope.CanAccessAsync(session.PatientId, Aborted))
        {
            throw new HubException("This consultation is not linked to your mobile number.");
        }

        if (!(await scope.OwnNumberPatientIdsAsync(Aborted)).Contains(session.PatientId))
        {
            return await JoinPatientSideAsync(session, TelehealthRole.Guest, userId, FamilyMemberName(caller.DisplayName), returning: null, waitingAs: null, credential: null);
        }

        var name = await db.Set<Patient>().Where(p => p.Id == session.PatientId).Select(p => p.FullName).FirstOrDefaultAsync(Aborted);

        // A portal user whose connection dropped goes straight back into a running call, as the same user.
        IReadOnlyList<TelehealthParticipant> earlier = session.Status == TelehealthStatus.InProgress
            ? await db.Set<TelehealthParticipant>().AsNoTracking()
                .Where(p => p.SessionId == session.Id && p.Role == TelehealthRole.Patient && p.AdmittedAt != null && p.UserId == userId)
                .ToListAsync(Aborted)
            : [];
        var returning = TelehealthRejoin.ReturningAs(session, TelehealthRole.Patient, userId, null, earlier);
        return await JoinPatientSideAsync(session, TelehealthRole.Patient, userId, name ?? "Patient", returning, waitingAs: null, credential: null);
    }

    /// <summary>
    /// Whoever holds the SMS/WhatsApp link joins with its token, without signing in, giving their own <paramref name="name"/>
    /// (<see cref="TelehealthGuestName"/>): the doctor sees them by it. A link reaches anyone it is forwarded to, so a guest
    /// waits for the doctor, unless <paramref name="rejoinToken"/> is the re-join credential this browser was given when it
    /// joined before and the doctor admitted it (<see cref="TelehealthRejoin"/>). That join goes straight back into the
    /// running call whatever link token it brings (the front desk may have sent a new link since, which replaces the token),
    /// and is checked before the lock on failed joins, which never refuses it: the credential is 256 random bits handed only
    /// to a join whose token was right, never in a link, so nobody gets past the lock by guessing one, and neither a new link
    /// nor somebody else holding the session id can keep the admitted patient out after a drop (the doctor removes a guest
    /// admitted by mistake, which voids the credential). The same browser joining again while
    /// it still waits takes over its waiting entry. The answer carries the credential to keep. Every other join is a new
    /// one: a link that does not work counts against the link and the client's address, and while either is at its limit
    /// every new guest join of it is refused, from any connection (<see cref="GuestJoinLimiter"/>); a connection refused
    /// <see cref="MaxRefusedJoinsPerConnection"/> times is closed.
    /// </summary>
    [AnyCaller]
    public async Task<TelehealthJoinResult> JoinAsGuest(Guid sessionId, string token, string? rejoinToken, string? name)
    {
        var refused = Context.Items.TryGetValue(RefusedJoinsKey, out var count) && count is int n ? n : 0;
        if (refused >= MaxRefusedJoinsPerConnection)
        {
            Context.Abort();
            throw new HubException(TooManyJoins);
        }

        var now = time.GetUtcNow();
        var session = await FindAsync(sessionId);
        if (session is null)
        {
            throw await NewGuestJoinRefusalAsync(sessionId, null, token, now, refused) ?? new HubException("Consultation not found.");
        }

        // An admitted guest's credential proves the browser on its own, so its join is not judged by the link's token: a link
        // sent again since replaced that token, and the browser still holds the one it joined with. Every other join is.
        IReadOnlyList<TelehealthParticipant> seats = TelehealthRejoin.IsCredential(rejoinToken) ? await GuestSeatsWithCredentialsAsync(session.Id) : [];
        var returning = TelehealthRejoin.ReturningAs(session, TelehealthRole.Guest, null, rejoinToken, seats);
        if (returning is null && await NewGuestJoinRefusalAsync(sessionId, session, token, now, refused) is { } refusal)
        {
            throw refusal;
        }

        var guest = TelehealthGuestName.Clean(name);
        if (guest.IsFailure)
        {
            throw new HubException(guest.Error!.Message);
        }

        var waitingAs = returning is null ? TelehealthRejoin.StillWaitingAs(session, rejoinToken, seats) : null;
        return await JoinPatientSideAsync(session, TelehealthRole.Guest, null, guest.Value, returning, waitingAs, rejoinToken);
    }

    /// <summary>
    /// Admits one waiting participant (or everyone waiting) and starts the consultation clock. A consultation not yet under
    /// way starts only with the patient's consent to be seen by video on record (<see cref="TelehealthConsents"/>). Each
    /// person is admitted by a conditional update that changes their entry only while it still waits, so one the doctor
    /// declined, who left, or whom another screen admitted at the same moment is left as it is. Each person admitted is
    /// audited (<c>telehealth.participant_admitted</c>, warning), as turning away and removing are.
    /// </summary>
    [Authorize]
    public async Task Admit(Guid sessionId, Guid? participantId)
    {
        RequireSeat(sessionId, clinicianOnly: true);
        var session = await FindAsync(sessionId) ?? throw new HubException("Consultation not found.");
        if (session.IsClosed)
        {
            throw new HubException("This consultation is closed.");
        }

        if (session.Status != TelehealthStatus.InProgress && !await TelehealthConsents.OnRecordAsync(db, session.PatientId, Aborted))
        {
            throw new HubException(TelehealthConsents.RequiredMessage);
        }

        var now = time.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(Aborted);
        var chosen = await Waiting(sessionId)
            .Where(p => participantId == null || p.Id == participantId)
            .OrderBy(p => p.JoinedAt)
            .Select(p => p.Id)
            .ToListAsync(Aborted);
        var admitted = new List<Guid>();
        foreach (var id in chosen)
        {
            if (await Waiting(sessionId).Where(p => p.Id == id).ExecuteUpdateAsync(s => s.SetProperty(p => p.AdmittedAt, now), Aborted) == 1)
            {
                admitted.Add(id);
            }
        }

        if (admitted.Count == 0)
        {
            throw new HubException("Nobody is waiting to be admitted.");
        }

        var seats = await db.Set<TelehealthParticipant>().AsNoTracking().Where(p => admitted.Contains(p.Id)).OrderBy(p => p.JoinedAt).ToListAsync(Aborted);
        await AuditAdmittedAsync(session, seats, now);
        session.Start(now);
        await SaveAsync();
        await transaction.CommitAsync(Aborted);

        var room = TelehealthGroups.Room(sessionId);
        foreach (var participant in seats)
        {
            if (!await EnterRoomAsync(sessionId, participant.Id, participant.ConnectionId))
            {
                continue;
            }

            await Clients.Client(participant.ConnectionId).SendAsync("admitted", new { sessionId, participantId = participant.Id }, Aborted);
            await Clients.GroupExcept(room, [participant.ConnectionId]).SendAsync(
                "participantJoined", new { participantId = participant.Id, role = participant.Role, name = participant.DisplayName }, Aborted);
        }

        await broadcaster.SessionChangedAsync(session, Aborted);
    }

    /// <summary>
    /// The doctor turns a person away (TEL-03); <paramref name="admitted"/> says where the doctor's screen showed them. A
    /// person in the waiting room (false), such as one a forwarded link reached, leaves it and their screen is told; joining
    /// again puts them back in the waiting room, as a new person (audited <c>telehealth.participant_declined</c>). A guest
    /// already in the call (true, "Remove from call"), such as one admitted by mistake, leaves it: every connection of
    /// theirs leaves the room and is told, and their re-join credential stops working, so only the doctor admitting them
    /// again brings them back (audited <c>telehealth.participant_removed</c>). Each changes the person only while they are
    /// still there (a conditional update): a Decline of someone waiting never removes someone another screen admitted at
    /// the same moment, and an Admit and a Decline of one person never both apply.
    /// </summary>
    [Authorize]
    public async Task Decline(Guid sessionId, Guid participantId, bool admitted)
    {
        RequireSeat(sessionId, clinicianOnly: true);
        var session = await FindAsync(sessionId) ?? throw new HubException("Consultation not found.");
        if (session.IsClosed)
        {
            throw new HubException("This consultation is closed.");
        }

        if (admitted)
        {
            await RemoveFromCallAsync(session, participantId);
        }
        else
        {
            await TurnAwayAsync(session, participantId);
        }
    }

    /// <summary>
    /// The consultation as joining shows it (its status, the waiting room, recent messages, whether this participant is
    /// admitted), for a screen that may have missed what the hub sent it though its connection stayed open: with several
    /// servers, Redis was away (SCAL-02), and the server sent it <c>resync</c>. It puts the connection back in the groups its
    /// seat belongs in, in case adding it failed meanwhile (every join here is undone when it fails,
    /// <see cref="RealtimeGroups.JoinAsync"/>, so that this one joins), takes it out of the room when its seat is not in the
    /// call (in case a removal could not reach it), and changes nothing else: it is not a new participant. A connection
    /// whose entry the same browser took over from a new connection has no seat any more.
    /// </summary>
    [AnyCaller]
    public async Task<TelehealthJoinResult> Refresh(Guid sessionId)
    {
        var seat = RequireSeat(sessionId, clinicianOnly: false);
        var session = await FindAsync(sessionId) ?? throw new HubException("Consultation not found.");
        var connection = Context.ConnectionId;
        var participant = await db.Set<TelehealthParticipant>().AsNoTracking()
                              .FirstOrDefaultAsync(p => p.Id == seat.ParticipantId && p.ConnectionId == connection, Aborted)
                          ?? throw new HubException("Join the consultation first.");

        // In the call, with its chat, only as the database has it once the connection is back in the room: a doctor
        // removing the guest between the read above and that moment keeps it out.
        var inCall = false;
        if (participant.AdmittedAt is not null && participant.LeftAt is null)
        {
            inCall = await EnterRoomAsync(sessionId, participant.Id, connection);
            if (inCall)
            {
                Remember(sessionId, seat with { Admitted = true });
            }
        }
        else
        {
            // Not in the call (waiting, turned away, or removed by a doctor whose removal could not reach this server at the
            // time): never in the room, where the call's chat and signalling go.
            await Groups.RemoveFromGroupAsync(connection, TelehealthGroups.Room(sessionId), Aborted);
        }

        if (seat.Role == TelehealthRole.Clinician)
        {
            await Groups.JoinAsync(connection, TelehealthGroups.Clinicians(sessionId), Aborted);
        }

        return await JoinResultAsync(session, participant, inCall);
    }

    // ------------------------------------------------------------------ signalling (participants in the call only)

    [AnyCaller]
    public Task SendOffer(Guid sessionId, string sdp) => RelayAsync(sessionId, "offer", sdp, MaxSdpLength);

    [AnyCaller]
    public Task SendAnswer(Guid sessionId, string sdp) => RelayAsync(sessionId, "answer", sdp, MaxSdpLength);

    [AnyCaller]
    public Task SendIceCandidate(Guid sessionId, string candidate) => RelayAsync(sessionId, "iceCandidate", candidate, MaxCandidateLength);

    /// <summary>
    /// Saves a chat message and shows it to the call. Returns it too, so the sender sees it even when it could not be pushed
    /// (with several servers, while Redis is away).
    /// </summary>
    [AnyCaller]
    public async Task<TelehealthMessageDto> SendChat(Guid sessionId, string text)
    {
        var seat = await RequireAdmittedAsync(sessionId);
        var created = TelehealthMessage.Create(sessionId, seat.Role, seat.UserId, seat.DisplayName, text, time.GetUtcNow());
        if (created.IsFailure)
        {
            throw new HubException(created.Error!.Message);
        }

        db.Add(created.Value);
        await db.SaveChangesAsync(Aborted);
        var message = TelehealthMessageDto.From(created.Value);
        await broadcaster.ChatAsync(sessionId, message, Aborted);
        return message;
    }

    /// <summary>Audio-only fallback (TEL-02): tells the other side and records it for the session metadata.</summary>
    [AnyCaller]
    public async Task ChangeMediaMode(Guid sessionId, bool audioOnly)
    {
        var seat = await RequireAdmittedAsync(sessionId);
        if (audioOnly)
        {
            await RecordQualityAsync(sessionId, seat, new ConnectionQualitySample(null, null, null, AudioOnly: true));
        }

        await Clients.OthersInGroup(TelehealthGroups.Room(sessionId)).SendAsync("mediaModeChanged", new { from = seat.ParticipantId, audioOnly }, Aborted);
    }

    /// <summary>Connection statistics from the client (TEL-05); stored at most every 15 seconds per connection.</summary>
    [AnyCaller]
    public async Task ReportQuality(Guid sessionId, ConnectionQualitySample sample)
    {
        var seat = RequireSeat(sessionId, clinicianOnly: false);
        var now = time.GetUtcNow();
        var key = QualityPrefix + sessionId.ToString("N");
        if (!sample.AudioOnly && Context.Items.TryGetValue(key, out var last) && last is DateTimeOffset previous && now - previous < QualityWriteInterval)
        {
            return;
        }

        await RecordQualityAsync(sessionId, seat, sample);
        Context.Items[key] = now;
    }

    [AnyCaller]
    public async Task Leave(Guid sessionId)
    {
        if (Context.Items.TryGetValue(SeatKey(sessionId), out var value) && value is Seat seat)
        {
            await LeaveAsync(sessionId, seat, Aborted);
        }
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        var seats = Context.Items
            .Where(kv => kv.Key is string key && key.StartsWith(SeatPrefix, StringComparison.Ordinal) && kv.Value is Seat)
            .Select(kv => (SessionId: Guid.Parse(((string)kv.Key)[SeatPrefix.Length..]), Seat: (Seat)kv.Value!))
            .ToList();

        foreach (var (sessionId, seat) in seats)
        {
            try
            {
                await LeaveAsync(sessionId, seat, CancellationToken.None);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Could not record that a participant left telehealth session {SessionId}", sessionId);
            }
        }

        await base.OnDisconnectedAsync(exception);
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>
    /// Whether a new guest join, one not coming straight back into the call, may go ahead: refused while the link or the
    /// client's address is at its limit of failed joins, and when the link does not work, which counts against both. The
    /// refusal to throw, or null when the join goes ahead.
    /// </summary>
    private async Task<HubException?> NewGuestJoinRefusalAsync(Guid sessionId, TelehealthSession? session, string token, DateTimeOffset now, int refused)
    {
        var address = addresses.Key(Context.GetHttpContext()?.Connection.RemoteIpAddress);
        if (await joinLimits.IsLockedAsync(session?.Id, session?.JoinTokenHash, address, Aborted))
        {
            Context.Items[RefusedJoinsKey] = refused + 1;
            return new HubException(TooManyJoins);
        }

        var verified = session?.VerifyJoinToken(token, now);
        if (verified is { IsSuccess: true })
        {
            return null;
        }

        Context.Items[RefusedJoinsKey] = refused + 1;

        // Counted whether or not the client is still there to read the answer.
        await joinLimits.RecordFailureAsync(session?.Id, session?.JoinTokenHash, address, CancellationToken.None);
        logger.LogWarning("Rejected a telehealth guest join for session {SessionId}", sessionId);
        return new HubException(verified?.Error?.Code == "telehealth.link_expired"
            ? "This consultation link has expired."
            : "This consultation link is not valid. Please use the latest link sent to you.");
    }

    /// <summary>
    /// A patient-side join: straight back into the running call as <paramref name="returning"/> (the same patient, under the
    /// name the doctor admitted), into the waiting entry <paramref name="waitingAs"/> of the same guest browser, or into the
    /// waiting room as a new person, whom the doctor admits or declines. A guest coming back in takes turns with the doctor
    /// removing guests from the call, and stays out when the doctor removed them at that moment. A browser whose waiting
    /// entry the doctor admitted at the very moment it joined again goes into the call as that guest, with the credential
    /// it holds. A join back into the call is answered as in the call, with the call's chat, only while the database still
    /// has the seat there once the join is saved; otherwise it waits.
    /// </summary>
    private async Task<TelehealthJoinResult> JoinPatientSideAsync(
        TelehealthSession session, TelehealthRole role, Guid? userId, string displayName, TelehealthParticipant? returning,
        TelehealthParticipant? waitingAs, string? credential)
    {
        await EnsureVideoOnAsync(session, forPatients: true);
        var now = time.GetUtcNow();
        var joinable = session.EnsureJoinable(now, await settings.EarlyJoinAsync(session.FacilityId, Aborted));
        if (joinable.IsFailure)
        {
            throw new HubException(joinable.Error!.Message);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(Aborted);
        if (returning is { Role: TelehealthRole.Guest } guest)
        {
            returning = await StillAdmittedAsync(guest);
        }

        // The same browser joining again while it waits takes over its entry. When that changes nothing, the doctor admitted
        // or declined the entry at this very moment (or it left): admitted, the browser goes into the call as that guest,
        // rather than waiting on a new entry with a new credential while the admitted one keeps a credential nobody holds.
        var tookOver = false;
        if (returning is null && waitingAs is not null)
        {
            tookOver = await TakeOverAsync(waitingAs, displayName);
            if (!tookOver)
            {
                returning = await StillAdmittedAsync(waitingAs);
            }
        }

        // A guest keeps the credential it came back with, and so does a browser taking over its waiting entry; any other
        // guest join gets one of its own, which lets that browser back in once the doctor has admitted it.
        TelehealthParticipant participant;
        string? keep = null;
        if (returning is not null)
        {
            participant = NewSeat(session, role, userId, returning.DisplayName, now, admittedAt: now);
            if (role == TelehealthRole.Guest)
            {
                participant.KeepRejoinCredential(returning);
                keep = credential;
            }

            db.Add(participant);
        }
        else if (tookOver)
        {
            participant = waitingAs!;
            keep = credential;
        }
        else
        {
            participant = NewSeat(session, role, userId, displayName, now, admittedAt: null);
            if (role == TelehealthRole.Guest)
            {
                keep = participant.GiveRejoinCredential();
            }

            db.Add(participant);
        }

        var readmit = returning is not null;
        if (!readmit)
        {
            session.EnterWaitingRoom(now);
        }

        await SaveAsync();
        await transaction.CommitAsync(Aborted);
        Remember(session.Id, new Seat(participant.Id, role, participant.DisplayName, userId, readmit));

        // In the call only as the database has it once the join is saved: a doctor removing the guest at that moment, from
        // another screen, keeps this connection out of the room, and the answer then says it waits, with none of the chat.
        var inCall = false;
        if (readmit)
        {
            inCall = await EnterRoomAsync(session.Id, participant.Id, Context.ConnectionId);
            if (inCall)
            {
                await Clients.OthersInGroup(TelehealthGroups.Room(session.Id)).SendAsync(
                    "participantJoined", new { participantId = participant.Id, role, name = participant.DisplayName }, Aborted);
            }
        }
        else
        {
            await Clients.Group(TelehealthGroups.Clinicians(session.Id)).SendAsync(
                "waitingRoomChanged", new WaitingParticipant(participant.Id, role, participant.DisplayName, participant.JoinedAt), Aborted);
            await broadcaster.SessionChangedAsync(session, Aborted);
        }

        return await JoinResultAsync(session, participant, inCall, keep);
    }

    /// <summary>
    /// How the doctor sees a family member who joined from the portal through a family link: by the name of their own portal
    /// account (the patient their own number belongs to, else their masked number), marked as a family member, never by the
    /// patient's name.
    /// </summary>
    internal static string FamilyMemberName(string? accountName)
    {
        const string Marker = " (family member)";
        var own = string.Join(' ', (accountName ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return own.Length == 0 ? "Family member" : (own.Length > 100 ? own[..100] : own) + Marker;
    }

    private TelehealthParticipant NewSeat(TelehealthSession session, TelehealthRole role, Guid? userId, string displayName, DateTimeOffset now, DateTimeOffset? admittedAt) =>
        new()
        {
            SessionId = session.Id,
            Role = role,
            UserId = userId,
            DisplayName = displayName,
            ConnectionId = Context.ConnectionId,
            JoinedAt = now,
            AdmittedAt = admittedAt,
        };

    /// <summary>
    /// The same guest browser joining again while it still waits (its connection dropped before the server noticed, or the
    /// page was reloaded) takes over its entry: this connection and the name given now, with the time it first joined. Only
    /// while the entry still waits, so one the doctor admitted or declined at that moment is left as it is (and the browser
    /// goes into the call when it was admitted, <see cref="JoinPatientSideAsync"/>).
    /// </summary>
    private async Task<bool> TakeOverAsync(TelehealthParticipant waiting, string displayName)
    {
        var connection = Context.ConnectionId;
        var changed = await Waiting(waiting.SessionId).Where(p => p.Id == waiting.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.ConnectionId, connection).SetProperty(p => p.DisplayName, displayName), Aborted);
        if (changed == 0)
        {
            return false;
        }

        waiting.ConnectionId = connection;
        waiting.DisplayName = displayName;
        return true;
    }

    /// <summary>
    /// A guest's <paramref name="seat"/> as it is now, when the doctor has admitted it and it still has the re-join
    /// credential it was read with, or null. Read under this consultation's lock on its guests' seats
    /// (<see cref="LockGuestSeatsAsync"/>), held until the join is saved: a guest the doctor removed from the call at that
    /// moment has lost its credential and stays out, and a removal that comes after sees the seat this join adds.
    /// </summary>
    private async Task<TelehealthParticipant?> StillAdmittedAsync(TelehealthParticipant seat)
    {
        var (seatId, held) = (seat.Id, seat.RejoinTokenHash);
        await LockGuestSeatsAsync(seat.SessionId);
        return held is null
            ? null
            : await db.Set<TelehealthParticipant>().AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == seatId && p.AdmittedAt != null && p.RejoinTokenHash == held, Aborted);
    }

    /// <summary>
    /// Records who admitted whom (<see cref="Admit"/>), one entry per person, at warning: admitting is what lets a person
    /// see and hear the patient, a person a forwarded link reached among them, so the trail names the doctor and, for each
    /// person, the name they gave, their role, when they joined and were admitted, and whether anyone else on the patient's
    /// side is in the call with them. Saved with the admission.
    /// </summary>
    private async Task AuditAdmittedAsync(TelehealthSession session, IReadOnlyList<TelehealthParticipant> admitted, DateTimeOffset now)
    {
        var inCall = await db.Set<TelehealthParticipant>().AsNoTracking()
            .Where(p => p.SessionId == session.Id && p.Role != TelehealthRole.Clinician && p.AdmittedAt != null && p.LeftAt == null)
            .Select(p => p.Id)
            .ToListAsync(Aborted);
        var caller = new HubCallerUser(Context.User);
        foreach (var participant in admitted)
        {
            audit.Add(new AuditEntry(AuditCategories.Security, "telehealth.participant_admitted", "Admitted a person waiting to join a video consultation")
            {
                PatientId = session.PatientId,
                EntityType = nameof(TelehealthSession),
                EntityId = session.Id.ToString(),
                UserId = caller.UserId,
                UserName = caller.UserName,
                Severity = AuditSeverity.Warning,
                Details = new
                {
                    participantId = participant.Id,
                    role = participant.Role.ToString(),
                    name = participant.DisplayName,
                    joinedAt = participant.JoinedAt,
                    admittedAt = now,
                    othersInCall = inCall.Exists(id => id != participant.Id),
                },
            });
        }
    }

    /// <summary>Turns away a person still in the waiting room (<see cref="Decline"/>).</summary>
    private async Task TurnAwayAsync(TelehealthSession session, Guid participantId)
    {
        var now = time.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(Aborted);
        if (await Waiting(session.Id).Where(p => p.Id == participantId).ExecuteUpdateAsync(s => s.SetProperty(p => p.LeftAt, now), Aborted) == 0)
        {
            throw new HubException("This person is no longer waiting.");
        }

        var declined = await db.Set<TelehealthParticipant>().AsNoTracking().FirstAsync(p => p.Id == participantId, Aborted);
        if (!await Waiting(session.Id).AnyAsync(Aborted))
        {
            session.LeaveWaitingRoom();
        }

        var caller = new HubCallerUser(Context.User);
        audit.Add(new AuditEntry(AuditCategories.Security, "telehealth.participant_declined", "Turned away a person waiting to join a video consultation")
        {
            PatientId = session.PatientId,
            EntityType = nameof(TelehealthSession),
            EntityId = session.Id.ToString(),
            UserId = caller.UserId,
            UserName = caller.UserName,
            Details = new { participantId, role = declined.Role.ToString(), joinedAt = declined.JoinedAt },
        });
        await SaveAsync();
        await transaction.CommitAsync(Aborted);

        await Clients.Client(declined.ConnectionId).SendAsync("declined", new { sessionId = session.Id, removed = false }, Aborted);
        await Clients.Group(TelehealthGroups.Clinicians(session.Id)).SendAsync(
            "waitingRoomLeft", new { participantId, role = declined.Role }, Aborted);
        await broadcaster.SessionChangedAsync(session, Aborted);
    }

    /// <summary>
    /// Removes a guest the doctor admitted from the call (<see cref="Decline"/>): every seat their browser has, the one named
    /// and each it came back on with the same credential, is marked left and loses the credential, and every connection of
    /// theirs leaves the room and is told. A portal user comes back as the same user whatever is done here, so only a guest
    /// can be removed; the doctor ends the consultation otherwise.
    /// </summary>
    private async Task RemoveFromCallAsync(TelehealthSession session, Guid participantId)
    {
        var now = time.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(Aborted);
        await LockGuestSeatsAsync(session.Id);
        var removed = await db.Set<TelehealthParticipant>().AsNoTracking()
                          .FirstOrDefaultAsync(p => p.Id == participantId && p.SessionId == session.Id && p.AdmittedAt != null, Aborted)
                      ?? throw new HubException("This person is not in the call.");
        if (removed.Role != TelehealthRole.Guest)
        {
            throw new HubException(removed.Role == TelehealthRole.Patient
                ? "A patient signed in to the portal comes back into the call by themselves, so they cannot be removed from it. End the consultation instead."
                : "Only a guest who joined with the link can be removed from the call.");
        }

        var credential = removed.RejoinTokenHash;
        var theirs = db.Set<TelehealthParticipant>().Where(p => p.SessionId == session.Id && p.Role == TelehealthRole.Guest
                                                                 && (p.Id == removed.Id || (credential != null && p.RejoinTokenHash == credential)));
        var connected = await theirs.Where(p => p.LeftAt == null).Select(p => new { p.Id, p.ConnectionId }).ToListAsync(Aborted);
        if (connected.Count == 0 && credential is null)
        {
            throw new HubException("This person is no longer in the call.");
        }

        await theirs.Where(p => p.LeftAt == null).ExecuteUpdateAsync(s => s.SetProperty(p => p.LeftAt, now), Aborted);
        await theirs.ExecuteUpdateAsync(s => s.SetProperty(p => p.RejoinTokenHash, (string?)null), Aborted);

        var caller = new HubCallerUser(Context.User);
        audit.Add(new AuditEntry(AuditCategories.Security, "telehealth.participant_removed", "Removed a guest from a video consultation")
        {
            PatientId = session.PatientId,
            EntityType = nameof(TelehealthSession),
            EntityId = session.Id.ToString(),
            UserId = caller.UserId,
            UserName = caller.UserName,
            Severity = AuditSeverity.Warning,
            Details = new { participantId, joinedAt = removed.JoinedAt, admittedAt = removed.AdmittedAt, connections = connected.Count },
        });
        await SaveAsync();
        await transaction.CommitAsync(Aborted);

        foreach (var seat in connected)
        {
            await SendAwayAsync(session.Id, seat.Id, seat.ConnectionId);
        }

        await broadcaster.SessionChangedAsync(session, Aborted);
    }

    /// <summary>
    /// Takes a removed guest's connection out of the room, tells it, and tells the call. Done once the removal is saved, and
    /// whether or not the doctor's own connection is still there; a connection that is gone, or on a server that does not
    /// answer (with several servers, Redis away, SCAL-02), does not fail the removal, which holds already: the seat is left,
    /// its credential void, every call from it refused, and a screen told to catch up (<see cref="Refresh"/>) leaves the room.
    /// </summary>
    private async Task SendAwayAsync(Guid sessionId, Guid participantId, string connectionId)
    {
        var room = TelehealthGroups.Room(sessionId);
        try
        {
            await Groups.RemoveFromGroupAsync(connectionId, room, CancellationToken.None);
            await Clients.Client(connectionId).SendAsync("declined", new { sessionId, removed = true }, CancellationToken.None);
            await Clients.Group(room).SendAsync("participantLeft", new { participantId, role = TelehealthRole.Guest }, CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "Could not take a removed guest's connection out of telehealth session {SessionId}", sessionId);
        }
    }

    /// <summary>
    /// Puts a participant's connection in the room, then checks the participant is still in the call: one the doctor
    /// declined or removed at that moment, from another screen, is taken out again, so it never stays where the call's chat
    /// and signalling go.
    /// </summary>
    private async Task<bool> EnterRoomAsync(Guid sessionId, Guid participantId, string connectionId)
    {
        var room = TelehealthGroups.Room(sessionId);
        await Groups.JoinAsync(connectionId, room, Aborted);
        if (await db.Set<TelehealthParticipant>().AsNoTracking()
                .AnyAsync(p => p.Id == participantId && p.AdmittedAt != null && p.LeftAt == null && p.ConnectionId == connectionId, Aborted))
        {
            return true;
        }

        await Groups.RemoveFromGroupAsync(connectionId, room, CancellationToken.None);
        return false;
    }

    /// <summary>This consultation's waiting room: patient-side participants neither admitted nor gone.</summary>
    private IQueryable<TelehealthParticipant> Waiting(Guid sessionId) =>
        db.Set<TelehealthParticipant>().Where(p => p.SessionId == sessionId && p.Role != TelehealthRole.Clinician && p.AdmittedAt == null && p.LeftAt == null);

    /// <summary>The seats of this consultation's guests that a re-join credential still opens: admitted, or still waiting.</summary>
    private async Task<IReadOnlyList<TelehealthParticipant>> GuestSeatsWithCredentialsAsync(Guid sessionId) =>
        await db.Set<TelehealthParticipant>().AsNoTracking()
            .Where(p => p.SessionId == sessionId && p.Role == TelehealthRole.Guest && p.RejoinTokenHash != null && (p.AdmittedAt != null || p.LeftAt == null))
            .ToListAsync(Aborted);

    /// <summary>
    /// Holds this consultation's lock on its guests' seats until the transaction ends (<c>pg_advisory_xact_lock</c>): a guest
    /// coming back in on its credential and the doctor removing that guest take turns, so a removal never misses a seat made
    /// at the same moment, and a guest removed meanwhile does not come back in.
    /// </summary>
    private Task LockGuestSeatsAsync(Guid sessionId) =>
        db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"telehealth.guest_seats:" + sessionId.ToString("N")}, 0))", Aborted);

    /// <summary>
    /// The answer to a join or a <see cref="Refresh"/>. <paramref name="inCall"/> is whether the participant is in the call
    /// now, as the caller found it in the database once the connection was in the room (a doctor is from joining); only
    /// then are they answered as admitted and given the call's recent chat.
    /// </summary>
    private async Task<TelehealthJoinResult> JoinResultAsync(TelehealthSession session, TelehealthParticipant participant, bool inCall, string? rejoinToken = null)
    {
        var iceServers = await settings.IceServersAsync(session.FacilityId, Aborted);
        var doctor = await db.Set<Practitioner>().Where(p => p.Id == session.PractitionerId).Select(p => p.DisplayName).FirstOrDefaultAsync(Aborted);

        // A guest sees the name they gave, never the patient's: a forwarded link must not reveal who the patient is.
        var patient = participant.Role == TelehealthRole.Guest
            ? participant.DisplayName
            : await db.Set<Patient>().Where(p => p.Id == session.PatientId).Select(p => p.FullName).FirstOrDefaultAsync(Aborted);

        IReadOnlyList<WaitingParticipant> waiting = participant.Role == TelehealthRole.Clinician
            ? await db.Set<TelehealthParticipant>().AsNoTracking()
                .Where(p => p.SessionId == session.Id && p.Role != TelehealthRole.Clinician && p.AdmittedAt == null && p.LeftAt == null)
                .OrderBy(p => p.JoinedAt)
                .Select(p => new WaitingParticipant(p.Id, p.Role, p.DisplayName, p.JoinedAt))
                .ToListAsync(Aborted)
            : [];

        // Only a participant in the call reads its chat: not one waiting, declined or removed from it.
        IReadOnlyList<TelehealthMessageDto> messages = !inCall
            ? []
            : (await db.Set<TelehealthMessage>().AsNoTracking()
                .Where(m => m.SessionId == session.Id)
                .OrderByDescending(m => m.SentAt)
                .Take(RecentMessages)
                .ToListAsync(Aborted))
                .OrderBy(m => m.SentAt)
                .Select(TelehealthMessageDto.From)
                .ToList();

        return new TelehealthJoinResult(
            session.Id, participant.Id, participant.Role, session.Status, inCall, session.ScheduledStartAt,
            doctor ?? "Doctor", patient ?? "Patient", iceServers.Select(IceServerDto.From).ToList(), waiting, messages, rejoinToken);
    }

    /// <summary>
    /// Passes an offer, answer or ICE candidate from a participant in the call on, with the sender's participant id and role
    /// (the seat's, never what the client says). A patient-side connection's goes only to the doctor's connections (the
    /// clinicians' group), never to anyone else on the patient's side: a person admitted by mistake must not be able to
    /// negotiate a link of their own with the patient's browser and see or hear her. The doctor's goes to the others in the
    /// room, and the patient's page takes an offer only from a clinician.
    /// </summary>
    private async Task RelayAsync(Guid sessionId, string method, string payload, int maxLength)
    {
        if (string.IsNullOrEmpty(payload) || payload.Length > maxLength)
        {
            throw new HubException("Invalid signalling message.");
        }

        var seat = await RequireAdmittedAsync(sessionId);
        var to = seat.Role == TelehealthRole.Clinician
            ? Clients.OthersInGroup(TelehealthGroups.Room(sessionId))
            : Clients.Group(TelehealthGroups.Clinicians(sessionId));
        await to.SendAsync(method, new { from = seat.ParticipantId, role = seat.Role, data = payload }, Aborted);
    }

    private async Task RecordQualityAsync(Guid sessionId, Seat seat, ConnectionQualitySample sample)
    {
        var connection = Context.ConnectionId;
        var participant = await db.Set<TelehealthParticipant>().FirstOrDefaultAsync(p => p.Id == seat.ParticipantId && p.ConnectionId == connection, Aborted);
        if (participant is null)
        {
            return;
        }

        participant.RecordQuality(sample.RoundTripMs, sample.PacketLossPercent, sample.BitrateKbps, sample.AudioOnly, time.GetUtcNow());
        if (sample.AudioOnly && await FindAsync(sessionId) is { } session)
        {
            session.NoteAudioOnly();
        }

        await SaveAsync();
    }

    /// <summary>
    /// This connection's seat leaves (<see cref="Leave"/>, or the connection closed). Only the entry as this connection holds
    /// it is marked left, by one conditional update (the seat, this connection, not left yet): the same browser may have
    /// joined again on a new connection and taken a waiting entry over at this very moment, and that entry has not left. A
    /// connection whose entry was taken over has no seat any more, and nobody is told anything.
    /// </summary>
    private async Task LeaveAsync(Guid sessionId, Seat seat, CancellationToken ct)
    {
        Context.Items.Remove(SeatKey(sessionId));
        var now = time.GetUtcNow();
        var connection = Context.ConnectionId;
        var mine = db.Set<TelehealthParticipant>().Where(p => p.Id == seat.ParticipantId && p.ConnectionId == connection);
        await mine.Where(p => p.LeftAt == null).ExecuteUpdateAsync(s => s.SetProperty(p => p.LeftAt, now), ct);
        var entry = await mine.AsNoTracking().Select(p => new { p.AdmittedAt }).FirstOrDefaultAsync(ct);
        if (entry is null)
        {
            // The same browser joined again on a new connection and took this entry over: the entry has not left.
            return;
        }

        TelehealthSession? session = null;
        var admitted = seat.Admitted || entry.AdmittedAt is not null;
        if (seat.Role != TelehealthRole.Clinician && !admitted)
        {
            session = await FindAsync(sessionId, ct);
            var othersWaiting = await db.Set<TelehealthParticipant>().AnyAsync(
                p => p.SessionId == sessionId && p.Id != seat.ParticipantId && p.Role != TelehealthRole.Clinician && p.AdmittedAt == null && p.LeftAt == null, ct);
            if (!othersWaiting)
            {
                session?.LeaveWaitingRoom();
            }
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            logger.LogInformation("Telehealth session {SessionId} changed while a participant was leaving", sessionId);
        }

        await Groups.RemoveFromGroupAsync(Context.ConnectionId, TelehealthGroups.Room(sessionId), ct);
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, TelehealthGroups.Clinicians(sessionId), ct);
        var notice = new { participantId = seat.ParticipantId, role = seat.Role };
        if (admitted)
        {
            await Clients.Group(TelehealthGroups.Room(sessionId)).SendAsync("participantLeft", notice, ct);
        }
        else
        {
            await Clients.Group(TelehealthGroups.Clinicians(sessionId)).SendAsync("waitingRoomLeft", notice, ct);
            if (session is not null)
            {
                await broadcaster.SessionChangedAsync(session, ct);
            }
        }
    }

    /// <summary>Nobody joins while video consultations are off for the session's facility (else hospital-wide).</summary>
    private async Task EnsureVideoOnAsync(TelehealthSession session, bool forPatients)
    {
        if (!await features.IsEnabledAsync(FeatureKeys.Telehealth, session.FacilityId, Aborted))
        {
            var feature = FeatureCatalog.Telehealth;
            throw new HubException(forPatients ? feature.OffDetailForPatients : $"{feature.OffTitle}. {feature.OffDetailForStaff}");
        }
    }

    private Task<TelehealthSession?> FindAsync(Guid sessionId) => FindAsync(sessionId, Aborted);

    /// <summary>Hub calls may run without the HTTP facility scope, so the facility is checked explicitly by the callers.</summary>
    private Task<TelehealthSession?> FindAsync(Guid sessionId, CancellationToken ct) =>
        db.Set<TelehealthSession>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).FirstOrDefaultAsync(s => s.Id == sessionId, ct);

    private async Task SaveAsync()
    {
        try
        {
            await db.SaveChangesAsync(Aborted);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new HubException("The consultation changed at the same moment. Please try again.");
        }
    }

    private Seat RequireSeat(Guid sessionId, bool clinicianOnly)
    {
        if (!Context.Items.TryGetValue(SeatKey(sessionId), out var value) || value is not Seat seat)
        {
            throw new HubException("Join the consultation first.");
        }

        return clinicianOnly && seat.Role != TelehealthRole.Clinician ? throw new HubException("Only the doctor can do this.") : seat;
    }

    /// <summary>
    /// The caller's seat, when it is in the call. The doctor's seat is in the call from the moment they join, and nobody
    /// takes it out. A patient-side seat is checked in the database at every call: the doctor admits it from another
    /// connection (even another node), and may turn it away or remove it from the call from there, after which it must not
    /// reach the room again although its client may ignore being told; and the same browser joining again from a new
    /// connection takes its entry over.
    /// </summary>
    private async Task<Seat> RequireAdmittedAsync(Guid sessionId)
    {
        var seat = RequireSeat(sessionId, clinicianOnly: false);
        if (seat.Role == TelehealthRole.Clinician)
        {
            return seat;
        }

        var row = await db.Set<TelehealthParticipant>().AsNoTracking()
            .Where(p => p.Id == seat.ParticipantId)
            .Select(p => new { p.ConnectionId, p.AdmittedAt, p.LeftAt })
            .FirstOrDefaultAsync(Aborted);
        if (row is null || row.ConnectionId != Context.ConnectionId)
        {
            throw new HubException("Join the consultation first.");
        }

        if (row.AdmittedAt is null)
        {
            throw new HubException("Please wait until the doctor admits you.");
        }

        if (row.LeftAt is not null)
        {
            throw new HubException("You are no longer in this consultation.");
        }

        if (seat.Admitted)
        {
            return seat;
        }

        var updated = seat with { Admitted = true };
        Remember(sessionId, updated);
        return updated;
    }

    private void Remember(Guid sessionId, Seat seat) => Context.Items[SeatKey(sessionId)] = seat;

    private static string SeatKey(Guid sessionId) => SeatPrefix + sessionId.ToString("N");

    /// <summary>What this connection is in a session (kept in the connection's items for the life of the connection).</summary>
    private sealed record Seat(Guid ParticipantId, TelehealthRole Role, string DisplayName, Guid? UserId, bool Admitted);
}
