using System.Globalization;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.FrontOffice;
using HyFib.HealthCare360.Modules.VirtualCare.Domain;
using HyFib.HealthCare360.Modules.VirtualCare.Features.Telehealth;
using HyFib.HealthCare360.Modules.VirtualCare.Hubs;
using HyFib.HealthCare360.Modules.VirtualCare.Services;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A video consultation's SMS link works for whoever it reaches, so it only lets a person ask to join (TEL-03). The patient
/// joins by the link, saying who she is, and the doctor admits her; her son forwards the link to a neighbour, who opens it
/// ten minutes later: he waits in the waiting room, sent nothing of the call, where the doctor sees him as a new person by
/// the name he gave and turns him away. Her own browser, whose connection dropped, goes straight back in with the re-join
/// credential it was given, even while somebody else's guessing has locked the link. A guest admitted by mistake is
/// removed from the call and loses the credential, and can set up video only with the doctor, never with her browser; one
/// removed just as his browser comes back, or as his screen catches up, is told he is out of the call and given none of
/// its chat; every admission is audited with who let whom in; an Admit and a Decline of one person never both apply; and
/// the same browser joining again while it waits keeps its one entry, which the connection it left behind never takes out
/// of the waiting room, and goes into the call with its credential when the doctor admits the entry at that moment. Failed
/// joins with the link are counted for the link, not for the connection, so trying from new connections soon locks it,
/// until a new link is sent. The link gives a guest the calls a guest's page makes and nothing more: once he has joined, the
/// hub still refuses him the joins for staff and portal users, admitting and declining.
/// </summary>
public sealed class TelehealthGuestRejoinTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_second_guest_with_the_same_link_waits_sent_nothing_of_the_call_while_the_first_is_admitted_and_only_she_comes_straight_back()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var (sessionId, token) = await VideoConsultationNowAsync(frontOffice, doctor);

        await using var doctorHub = await LongPollingHub.ConnectAsync(doctor, TelehealthHub.Path);
        (await doctorHub.InvokeAsync("JoinAsClinician", sessionId)).ShouldBeNull();

        // The patient opens the SMS link and says who she is: she waits, holding a re-join credential of her own, and the
        // doctor admits her. Without a name she could not have joined.
        var herBrowser = server.AnonymousOnPortal(ownAddress: true);
        await using var her = await LongPollingHub.ConnectAsync(herBrowser, TelehealthHub.Path);
        (await her.InvokeAsync("JoinAsGuest", sessionId, token, null, " ")).ShouldNotBeNull().ShouldContain("enter your name");
        var joined = await her.InvokeForResultAsync("JoinAsGuest", sessionId, token, null, "Lakshmi");
        joined.GetProperty("admitted").GetBoolean().ShouldBeFalse();
        joined.GetProperty("patientName").GetString().ShouldBe("Lakshmi", "a guest sees the name she gave, not the patient's");
        var herSeat = joined.GetProperty("participantId").GetGuid();
        var credential = joined.GetProperty("rejoinToken").GetString().ShouldNotBeNull();
        (await doctorHub.InvokeAsync("Admit", sessionId, herSeat)).ShouldBeNull();

        // The neighbour opens the forwarded link: the token is right, but he waits for the doctor.
        var hisBrowser = server.AnonymousOnPortal(ownAddress: true);
        await using var him = await LongPollingHub.ConnectAsync(hisBrowser, TelehealthHub.Path);
        var waiting = await him.InvokeForResultAsync("JoinAsGuest", sessionId, token, null, "Ravi");
        waiting.GetProperty("admitted").GetBoolean().ShouldBeFalse("a second guest with the same link must wait for the doctor");
        waiting.GetProperty("status").GetString().ShouldBe(nameof(TelehealthStatus.InProgress));
        waiting.GetProperty("recentMessages").GetArrayLength().ShouldBe(0);
        var hisSeat = waiting.GetProperty("participantId").GetGuid();
        waiting.GetProperty("rejoinToken").GetString().ShouldNotBe(credential);

        // While he waits, the consultation goes on: the doctor and the patient talk by chat, video is negotiated between
        // them and she switches to audio only. None of it reaches him.
        (await doctorHub.InvokeAsync("SendChat", sessionId, "How is the cough today?")).ShouldBeNull();
        (await her.InvokeAsync("SendChat", sessionId, "Better, but the fever comes back at night.")).ShouldBeNull();
        (await her.InvokeAsync("SendOffer", sessionId, "v=0 her offer")).ShouldBeNull();
        (await her.InvokeAsync("SendIceCandidate", sessionId, """{"candidate":"candidate:1 1 udp 1 192.0.2.10 50000 typ host"}""")).ShouldBeNull();
        (await doctorHub.InvokeAsync("SendAnswer", sessionId, "v=0 the doctor's answer")).ShouldBeNull();
        (await her.InvokeAsync("ChangeMediaMode", sessionId, true)).ShouldBeNull();
        await doctorHub.EventAsync("chatMessage");
        await doctorHub.EventAsync("offer");
        await doctorHub.EventAsync("mediaModeChanged");

        // His own calls are refused, and their answers come after anything the call sent him before: there was nothing.
        (await him.InvokeAsync("SendChat", sessionId, "Hello")).ShouldNotBeNull().ShouldContain("wait until the doctor admits you");
        (await him.InvokeAsync("SendOffer", sessionId, "v=0")).ShouldNotBeNull().ShouldContain("wait until the doctor admits you");
        him.EventsReceived.ShouldBeEmpty("a guest in the waiting room must be sent nothing of the consultation: no chat, no signalling");

        // A credential he makes up does not let him in either.
        await using var guessing = await LongPollingHub.ConnectAsync(hisBrowser, TelehealthHub.Path);
        var guessed = await guessing.InvokeForResultAsync("JoinAsGuest", sessionId, token, TelehealthRejoin.NewCredential(), "Ravi");
        guessed.GetProperty("admitted").GetBoolean().ShouldBeFalse();

        // The doctor sees each of his joins waiting, as a new person, by the name he gave and the time he joined.
        var room = await doctorHub.InvokeForResultAsync("Refresh", sessionId);
        var seen = room.GetProperty("waiting").EnumerateArray()
            .Select(w => (Id: w.GetProperty("participantId").GetGuid(), Name: w.GetProperty("displayName").GetString(), JoinedAt: w.GetProperty("joinedAt").GetDateTimeOffset()))
            .ToList();
        seen.Select(w => w.Id).ShouldBe([hisSeat, guessed.GetProperty("participantId").GetGuid()], ignoreOrder: true);
        seen.ShouldAllBe(w => w.Name == "Ravi" && w.JoinedAt > DateTimeOffset.UtcNow.AddMinutes(-5));

        // The server's list of who is admitted names her, whatever the video does: the console's warning comes from it.
        var detail = await doctor.GetAsync<TelehealthSessionDetail>($"/api/v1/telehealth/sessions/{sessionId}");
        var admitted = detail.Admitted.ShouldHaveSingleItem();
        (admitted.DisplayName, admitted.Role, admitted.InCall).ShouldBe(("Lakshmi", TelehealthRole.Guest, true));

        // Her connection drops; her browser joins again with its credential and goes straight back into the call. She is
        // still the one person admitted, under the name the doctor admitted.
        await her.DisposeAsync();
        await using var back = await LongPollingHub.ConnectAsync(herBrowser, TelehealthHub.Path);
        var rejoined = await back.InvokeForResultAsync("JoinAsGuest", sessionId, token, credential, "Lakshmi");
        rejoined.GetProperty("admitted").GetBoolean().ShouldBeTrue("the same guest with her credential goes straight back in");
        rejoined.GetProperty("rejoinToken").GetString().ShouldBe(credential);
        rejoined.GetProperty("recentMessages").EnumerateArray().Select(m => m.GetProperty("text").GetString()).ShouldContain("How is the cough today?");
        (await doctor.GetAsync<TelehealthSessionDetail>($"/api/v1/telehealth/sessions/{sessionId}")).Admitted.ShouldHaveSingleItem()
            .ParticipantId.ShouldBe(rejoined.GetProperty("participantId").GetGuid());

        // The doctor turns him away: his screen is told, he leaves the waiting room, and it is audited.
        (await doctorHub.InvokeAsync("Decline", sessionId, hisSeat, false)).ShouldBeNull();
        (await him.EventAsync("declined")).GetProperty("arguments")[0].GetProperty("removed").GetBoolean().ShouldBeFalse();
        (await doctorHub.InvokeAsync("Admit", sessionId, hisSeat)).ShouldNotBeNull().ShouldContain("Nobody is waiting");
        (await doctorHub.InvokeForResultAsync("Refresh", sessionId)).GetProperty("waiting").EnumerateArray()
            .Select(w => w.GetProperty("participantId").GetGuid()).ShouldNotContain(hisSeat);

        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var seats = await db.Set<TelehealthParticipant>().AsNoTracking().Where(p => p.SessionId == sessionId).ToListAsync(Ct);
            var declined = seats.Single(p => p.Id == hisSeat);
            (declined.AdmittedAt, declined.LeftAt is not null).ShouldBe((null, true));
            seats.Where(p => p.Role == TelehealthRole.Guest && p.AdmittedAt is not null).Select(p => p.Id).ShouldBe([herSeat, rejoined.GetProperty("participantId").GetGuid()], ignoreOrder: true);

            // Only hashes are kept, never the credential itself.
            seats.Where(p => p.Role == TelehealthRole.Guest).ShouldAllBe(p => p.RejoinTokenHash != null && p.RejoinTokenHash.Length == 64);
            seats.ShouldAllBe(p => p.RejoinTokenHash != credential);

            var audited = await db.Set<AuditEvent>().AsNoTracking()
                .Where(a => a.Action == "telehealth.participant_declined" && a.EntityId == sessionId.ToString())
                .ToListAsync(Ct);
            audited.ShouldHaveSingleItem().UserName.ShouldNotBeNullOrWhiteSpace();
        }

        await doctor.PostAsync<TelehealthSessionDetail>($"/api/v1/telehealth/sessions/{sessionId}/end", new EndTelehealthSessionRequest(QualityNotes: null));
    }

    [Fact]
    public async Task A_guest_admitted_by_mistake_is_removed_from_the_call_and_does_not_come_straight_back()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var (sessionId, token) = await VideoConsultationNowAsync(frontOffice, doctor);
        await using var doctorHub = await LongPollingHub.ConnectAsync(doctor, TelehealthHub.Path);
        (await doctorHub.InvokeAsync("JoinAsClinician", sessionId)).ShouldBeNull();

        var herBrowser = server.AnonymousOnPortal(ownAddress: true);
        await using var her = await LongPollingHub.ConnectAsync(herBrowser, TelehealthHub.Path);
        var hers = await her.InvokeForResultAsync("JoinAsGuest", sessionId, token, null, "Lakshmi");
        (await doctorHub.InvokeAsync("Admit", sessionId, hers.GetProperty("participantId").GetGuid())).ShouldBeNull();

        // The neighbour gives her name too, and the doctor admits him by mistake.
        var hisBrowser = server.AnonymousOnPortal(ownAddress: true);
        await using var him = await LongPollingHub.ConnectAsync(hisBrowser, TelehealthHub.Path);
        var his = await him.InvokeForResultAsync("JoinAsGuest", sessionId, token, null, "Lakshmi");
        var hisSeat = his.GetProperty("participantId").GetGuid();
        var hisCredential = his.GetProperty("rejoinToken").GetString().ShouldNotBeNull();
        (await doctorHub.InvokeAsync("Admit", sessionId, hisSeat)).ShouldBeNull();
        await him.EventAsync("admitted");
        (await him.InvokeAsync("SendChat", sessionId, "Namaste doctor")).ShouldBeNull();
        (await doctor.GetAsync<TelehealthSessionDetail>($"/api/v1/telehealth/sessions/{sessionId}")).Admitted.Count
            .ShouldBe(2, "two browsers admitted under one name are two people");

        // The doctor removes him from the call: his screen is told, and he can no longer write to it.
        (await doctorHub.InvokeAsync("Decline", sessionId, hisSeat, true)).ShouldBeNull();
        (await him.EventAsync("declined")).GetProperty("arguments")[0].GetProperty("removed").GetBoolean().ShouldBeTrue();
        await doctorHub.EventAsync("participantLeft");
        (await him.InvokeAsync("SendChat", sessionId, "Still here")).ShouldNotBeNull().ShouldContain("no longer in this consultation");
        (await him.InvokeAsync("SendOffer", sessionId, "v=0")).ShouldNotBeNull().ShouldContain("no longer in this consultation");

        // What the call says from now on does not reach him, though his client ignored being told.
        var before = him.EventsReceived.Count;
        (await doctorHub.InvokeAsync("SendChat", sessionId, "Only for Lakshmi")).ShouldBeNull();
        var refreshed = await him.InvokeForResultAsync("Refresh", sessionId);
        him.EventsReceived.Skip(before).ShouldNotContain("chatMessage");
        refreshed.GetProperty("admitted").GetBoolean().ShouldBeFalse();
        refreshed.GetProperty("recentMessages").GetArrayLength().ShouldBe(0, "a guest removed from the call reads none of its chat");

        // His credential no longer opens the call: his browser waits again, as a new person the doctor sees.
        await using var hisAgain = await LongPollingHub.ConnectAsync(hisBrowser, TelehealthHub.Path);
        var again = await hisAgain.InvokeForResultAsync("JoinAsGuest", sessionId, token, hisCredential, "Lakshmi");
        again.GetProperty("admitted").GetBoolean().ShouldBeFalse("a guest removed from the call must not come straight back");
        (await doctorHub.InvokeForResultAsync("Refresh", sessionId)).GetProperty("waiting").EnumerateArray()
            .Select(w => w.GetProperty("participantId").GetGuid()).ShouldBe([again.GetProperty("participantId").GetGuid()]);

        // She is still the one person in the call, and only she comes back with her credential.
        var detail = await doctor.GetAsync<TelehealthSessionDetail>($"/api/v1/telehealth/sessions/{sessionId}");
        detail.Admitted.ShouldHaveSingleItem().ParticipantId.ShouldBe(hers.GetProperty("participantId").GetGuid());
        await using var herBack = await LongPollingHub.ConnectAsync(herBrowser, TelehealthHub.Path);
        (await herBack.InvokeForResultAsync("JoinAsGuest", sessionId, token, hers.GetProperty("rejoinToken").GetString(), "Lakshmi"))
            .GetProperty("admitted").GetBoolean().ShouldBeTrue();

        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var removed = await db.Set<TelehealthParticipant>().AsNoTracking().SingleAsync(p => p.Id == hisSeat, Ct);
            (removed.LeftAt is not null, removed.RejoinTokenHash).ShouldBe((true, null));

            var audited = await db.Set<AuditEvent>().AsNoTracking()
                .Where(a => a.Action == "telehealth.participant_removed" && a.EntityId == sessionId.ToString())
                .ToListAsync(Ct);
            var entry = audited.ShouldHaveSingleItem();
            entry.Severity.ShouldBe(AuditSeverity.Warning);
            entry.UserName.ShouldNotBeNullOrWhiteSpace();
        }

        await doctor.PostAsync<TelehealthSessionDetail>($"/api/v1/telehealth/sessions/{sessionId}/end", new EndTelehealthSessionRequest(QualityNotes: null));
    }

    [Fact]
    public async Task An_admit_and_a_decline_of_one_waiting_person_never_both_apply()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var (sessionId, token) = await VideoConsultationNowAsync(frontOffice, doctor);

        // The doctor has the consultation open on two screens.
        await using var screen = await LongPollingHub.ConnectAsync(doctor, TelehealthHub.Path);
        await using var otherScreen = await LongPollingHub.ConnectAsync(doctor, TelehealthHub.Path);
        (await screen.InvokeAsync("JoinAsClinician", sessionId)).ShouldBeNull();
        (await otherScreen.InvokeAsync("JoinAsClinician", sessionId)).ShouldBeNull();

        var browser = server.AnonymousOnPortal(ownAddress: true);
        await using var guest = await LongPollingHub.ConnectAsync(browser, TelehealthHub.Path);
        var entry = (await guest.InvokeForResultAsync("JoinAsGuest", sessionId, token, null, "Ravi")).GetProperty("participantId").GetGuid();

        // One screen admits him as the other turns him away, at the same moment: only one of them happens.
        var answers = await Task.WhenAll(screen.InvokeAsync("Admit", sessionId, entry), otherScreen.InvokeAsync("Decline", sessionId, entry, false));
        answers.Count(answer => answer is null).ShouldBe(1, $"exactly one of Admit and Decline applies (answers: {string.Join(" | ", answers)})");

        TelehealthParticipant seat;
        await using (var scope = server.Services.CreateAsyncScope())
        {
            seat = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<TelehealthParticipant>().AsNoTracking().SingleAsync(p => p.Id == entry, Ct);
        }

        (seat.AdmittedAt is not null).ShouldNotBe(seat.LeftAt is not null, "the entry is admitted or declined, never both");
        if (seat.AdmittedAt is not null)
        {
            await guest.EventAsync("admitted");
            (await guest.InvokeAsync("SendChat", sessionId, "Hello doctor")).ShouldBeNull();
        }
        else
        {
            await guest.EventAsync("declined");
            (await screen.InvokeAsync("SendChat", sessionId, "Not for him")).ShouldBeNull();
            (await guest.InvokeAsync("SendChat", sessionId, "Hello")).ShouldNotBeNull().ShouldContain("wait until the doctor admits you");
            guest.EventsReceived.ShouldNotContain("admitted");
            guest.EventsReceived.ShouldNotContain("chatMessage");
        }

        // One after the other the same holds: a Decline of someone waiting does not remove a person admitted meanwhile.
        var nextBrowser = server.AnonymousOnPortal(ownAddress: true);
        await using var next = await LongPollingHub.ConnectAsync(nextBrowser, TelehealthHub.Path);
        var nextEntry = (await next.InvokeForResultAsync("JoinAsGuest", sessionId, token, null, "Meena")).GetProperty("participantId").GetGuid();
        (await screen.InvokeAsync("Admit", sessionId, nextEntry)).ShouldBeNull();
        (await otherScreen.InvokeAsync("Decline", sessionId, nextEntry, false)).ShouldNotBeNull().ShouldContain("no longer waiting");
        await next.EventAsync("admitted");
        (await next.InvokeAsync("SendChat", sessionId, "Thank you")).ShouldBeNull();

        await doctor.PostAsync<TelehealthSessionDetail>($"/api/v1/telehealth/sessions/{sessionId}/end", new EndTelehealthSessionRequest(QualityNotes: null));
    }

    [Fact]
    public async Task The_same_browser_joining_again_while_it_waits_keeps_its_one_entry()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var (sessionId, token) = await VideoConsultationNowAsync(frontOffice, doctor);
        await using var doctorHub = await LongPollingHub.ConnectAsync(doctor, TelehealthHub.Path);
        (await doctorHub.InvokeAsync("JoinAsClinician", sessionId)).ShouldBeNull();

        var herBrowser = server.AnonymousOnPortal(ownAddress: true);
        await using var first = await LongPollingHub.ConnectAsync(herBrowser, TelehealthHub.Path);
        var joined = await first.InvokeForResultAsync("JoinAsGuest", sessionId, token, null, "Lakshmi");
        var entry = joined.GetProperty("participantId").GetGuid();
        var credential = joined.GetProperty("rejoinToken").GetString().ShouldNotBeNull();
        DateTimeOffset joinedAt;
        await using (var scope = server.Services.CreateAsyncScope())
        {
            joinedAt = (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<TelehealthParticipant>().AsNoTracking().SingleAsync(p => p.Id == entry, Ct)).JoinedAt;
        }

        // Her mobile data drops in the waiting room, and her browser joins again on a new connection before the server
        // has noticed the first one is gone: it takes over her entry, keeping its credential and the time she joined.
        await using var second = await LongPollingHub.ConnectAsync(herBrowser, TelehealthHub.Path);
        var again = await second.InvokeForResultAsync("JoinAsGuest", sessionId, token, credential, "Lakshmi");
        again.GetProperty("participantId").GetGuid().ShouldBe(entry, "one browser, one entry");
        again.GetProperty("rejoinToken").GetString().ShouldBe(credential);
        again.GetProperty("admitted").GetBoolean().ShouldBeFalse();

        var waiting = (await doctorHub.InvokeForResultAsync("Refresh", sessionId)).GetProperty("waiting").EnumerateArray().ToList();
        waiting.Select(w => w.GetProperty("participantId").GetGuid()).ShouldBe([entry], "the doctor sees her once");
        waiting[0].GetProperty("joinedAt").GetDateTimeOffset().ShouldBe(joinedAt, "still the time she first joined");

        // The doctor admits her entry: the new connection goes into the call, the old one does not.
        (await doctorHub.InvokeAsync("Admit", sessionId, entry)).ShouldBeNull();
        await second.EventAsync("admitted");
        (await second.InvokeAsync("SendChat", sessionId, "Can you hear me?")).ShouldBeNull();
        (await first.InvokeAsync("SendChat", sessionId, "Me too")).ShouldNotBeNull().ShouldContain("Join the consultation first");
        first.EventsReceived.ShouldBeEmpty("the connection she left behind is sent nothing of the call");

        // The old connection going away does not take her out of the call.
        (await first.InvokeAsync("Leave", sessionId)).ShouldBeNull();
        (await second.InvokeAsync("SendChat", sessionId, "Still here")).ShouldBeNull();
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var seat = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<TelehealthParticipant>().AsNoTracking().SingleAsync(p => p.Id == entry, Ct);
            (seat.ConnectionId, seat.AdmittedAt is not null, seat.LeftAt).ShouldBe((second.ConnectionId, true, null));
        }

        await doctor.PostAsync<TelehealthSessionDetail>($"/api/v1/telehealth/sessions/{sessionId}/end", new EndTelehealthSessionRequest(QualityNotes: null));
    }

    [Fact]
    public async Task Failed_joins_lock_the_link_whatever_connection_they_come_from_until_a_new_link_is_sent()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var (sessionId, token) = await VideoConsultationNowAsync(frontOffice, doctor);

        await LockTheLinkAsync(sessionId);

        // The link now refuses every new guest for a while, the patient with the right token included, and says so.
        await using (var patient = await LongPollingHub.ConnectAsync(server.AnonymousOnPortal(ownAddress: true), TelehealthHub.Path))
        {
            (await patient.InvokeAsync("JoinAsGuest", sessionId, token, null, "Lakshmi")).ShouldNotBeNull().ShouldContain("Too many attempts");
        }

        // The front desk sends a new link, which has a count of its own: the patient joins the waiting room with it.
        var resent = await frontOffice.PostAsync<TelehealthLinkIssued>($"/api/v1/telehealth/sessions/{sessionId}/resend-link");
        await using (var patient = await LongPollingHub.ConnectAsync(server.AnonymousOnPortal(ownAddress: true), TelehealthHub.Path))
        {
            var joined = await patient.InvokeForResultAsync("JoinAsGuest", sessionId, TokenOf(resent.JoinUrl), null, "Lakshmi");
            joined.GetProperty("admitted").GetBoolean().ShouldBeFalse();
            joined.GetProperty("status").GetString().ShouldBe(nameof(TelehealthStatus.WaitingRoom));
        }

        // Her page closed: the server takes her out of the waiting room, which changes the consultation. The desk cancels it
        // once that is done, as a cancel racing it would be refused as a change to a record changed meanwhile (409).
        (await SecondNode.EventuallyAsync(
                async () => (await frontOffice.GetAsync<TelehealthSessionDetail>($"/api/v1/telehealth/sessions/{sessionId}")).PatientWaitingSince is null,
                TimeSpan.FromSeconds(15), Ct))
            .ShouldBeTrue("her leaving the waiting room is recorded");
        await frontOffice.PostAsync<TelehealthSessionDetail>($"/api/v1/telehealth/sessions/{sessionId}/cancel", new CancelTelehealthSessionRequest("Test over"));
    }

    [Fact]
    public async Task A_locked_link_still_lets_the_admitted_patient_back_in_with_her_credential()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var (sessionId, token) = await VideoConsultationNowAsync(frontOffice, doctor);
        await using var doctorHub = await LongPollingHub.ConnectAsync(doctor, TelehealthHub.Path);
        (await doctorHub.InvokeAsync("JoinAsClinician", sessionId)).ShouldBeNull();

        var herBrowser = server.AnonymousOnPortal(ownAddress: true);
        string credential;
        await using (var her = await LongPollingHub.ConnectAsync(herBrowser, TelehealthHub.Path))
        {
            var joined = await her.InvokeForResultAsync("JoinAsGuest", sessionId, token, null, "Lakshmi");
            credential = joined.GetProperty("rejoinToken").GetString().ShouldNotBeNull();
            (await doctorHub.InvokeAsync("Admit", sessionId, joined.GetProperty("participantId").GetGuid())).ShouldBeNull();
        }

        // Somebody holding the session id locks the link with wrong tokens while her connection is down.
        await LockTheLinkAsync(sessionId);

        // Anyone joining as a new person is refused, a made-up credential included; she, with hers, goes straight back in.
        await using (var stranger = await LongPollingHub.ConnectAsync(server.AnonymousOnPortal(ownAddress: true), TelehealthHub.Path))
        {
            (await stranger.InvokeAsync("JoinAsGuest", sessionId, token, null, "Ravi")).ShouldNotBeNull().ShouldContain("Too many attempts");
        }

        await using (var stranger = await LongPollingHub.ConnectAsync(server.AnonymousOnPortal(ownAddress: true), TelehealthHub.Path))
        {
            (await stranger.InvokeAsync("JoinAsGuest", sessionId, token, TelehealthRejoin.NewCredential(), "Ravi")).ShouldNotBeNull().ShouldContain("Too many attempts");
        }

        await using var back = await LongPollingHub.ConnectAsync(herBrowser, TelehealthHub.Path);
        var rejoined = await back.InvokeForResultAsync("JoinAsGuest", sessionId, token, credential, "Lakshmi");
        rejoined.GetProperty("admitted").GetBoolean().ShouldBeTrue("the link's lock must not keep the admitted patient out after a drop");

        await doctor.PostAsync<TelehealthSessionDetail>($"/api/v1/telehealth/sessions/{sessionId}/end", new EndTelehealthSessionRequest(QualityNotes: null));
    }

    [Fact]
    public async Task A_new_link_sent_during_the_call_does_not_keep_the_admitted_patient_out_after_a_drop()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var (sessionId, token) = await VideoConsultationNowAsync(frontOffice, doctor);
        await using var doctorHub = await LongPollingHub.ConnectAsync(doctor, TelehealthHub.Path);
        (await doctorHub.InvokeAsync("JoinAsClinician", sessionId)).ShouldBeNull();

        var herBrowser = server.AnonymousOnPortal(ownAddress: true);
        string credential;
        await using (var her = await LongPollingHub.ConnectAsync(herBrowser, TelehealthHub.Path))
        {
            var joined = await her.InvokeForResultAsync("JoinAsGuest", sessionId, token, null, "Lakshmi");
            credential = joined.GetProperty("rejoinToken").GetString().ShouldNotBeNull();
            (await doctorHub.InvokeAsync("Admit", sessionId, joined.GetProperty("participantId").GetGuid())).ShouldBeNull();
        }

        // While her connection is down, the front desk sends the link again: the old link's token lets nobody new in.
        var resent = await frontOffice.PostAsync<TelehealthLinkIssued>($"/api/v1/telehealth/sessions/{sessionId}/resend-link");
        TokenOf(resent.JoinUrl).ShouldNotBe(token);
        await using (var stranger = await LongPollingHub.ConnectAsync(server.AnonymousOnPortal(ownAddress: true), TelehealthHub.Path))
        {
            (await stranger.InvokeAsync("JoinAsGuest", sessionId, token, null, "Ravi")).ShouldNotBeNull("the replaced link lets nobody new in");
        }

        // Her tab still holds the old token, with her credential: she goes straight back into the call.
        await using var back = await LongPollingHub.ConnectAsync(herBrowser, TelehealthHub.Path);
        var rejoined = await back.InvokeForResultAsync("JoinAsGuest", sessionId, token, credential, "Lakshmi");
        rejoined.GetProperty("admitted").GetBoolean().ShouldBeTrue("a new link must not keep the admitted patient out after a drop");

        await doctor.PostAsync<TelehealthSessionDetail>($"/api/v1/telehealth/sessions/{sessionId}/end", new EndTelehealthSessionRequest(QualityNotes: null));
    }

    [Fact]
    public async Task A_guest_admitted_by_mistake_signals_only_with_the_doctor_and_each_admission_names_who_let_whom_in()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var (sessionId, token) = await VideoConsultationNowAsync(frontOffice, doctor);
        await using var doctorHub = await LongPollingHub.ConnectAsync(doctor, TelehealthHub.Path);
        var doctorSeat = (await doctorHub.InvokeForResultAsync("JoinAsClinician", sessionId)).GetProperty("participantId").GetGuid();

        var herBrowser = server.AnonymousOnPortal(ownAddress: true);
        await using var her = await LongPollingHub.ConnectAsync(herBrowser, TelehealthHub.Path);
        var herSeat = (await her.InvokeForResultAsync("JoinAsGuest", sessionId, token, null, "Lakshmi")).GetProperty("participantId").GetGuid();
        (await doctorHub.InvokeAsync("Admit", sessionId, herSeat)).ShouldBeNull();
        await her.EventAsync("admitted");

        // The neighbour opens the forwarded link, and the doctor admits him by mistake.
        var hisBrowser = server.AnonymousOnPortal(ownAddress: true);
        await using var him = await LongPollingHub.ConnectAsync(hisBrowser, TelehealthHub.Path);
        var hisSeat = (await him.InvokeForResultAsync("JoinAsGuest", sessionId, token, null, "Ravi")).GetProperty("participantId").GetGuid();
        (await doctorHub.InvokeAsync("Admit", sessionId, hisSeat)).ShouldBeNull();
        await him.EventAsync("admitted");

        // He tries to set up a video link of his own with her browser, to see and hear her: his offer, answer and ICE
        // candidate reach the doctor, marked as a guest's, and never her.
        (await him.InvokeAsync("SendOffer", sessionId, "v=0 his offer")).ShouldBeNull();
        (await him.InvokeAsync("SendAnswer", sessionId, "v=0 his answer")).ShouldBeNull();
        (await him.InvokeAsync("SendIceCandidate", sessionId, """{"candidate":"candidate:1 1 udp 1 192.0.2.20 50000 typ host"}""")).ShouldBeNull();
        var offer = (await doctorHub.EventAsync("offer")).GetProperty("arguments")[0];
        (offer.GetProperty("from").GetGuid(), offer.GetProperty("role").GetString()).ShouldBe((hisSeat, nameof(TelehealthRole.Guest)));
        await doctorHub.EventAsync("answer");
        await doctorHub.EventAsync("iceCandidate");
        (await her.InvokeAsync("SendChat", sessionId, "Doctor, can you see me?")).ShouldBeNull();
        her.EventsReceived.ShouldNotContain("offer", "another person on the patient's side must not reach her browser");
        her.EventsReceived.ShouldNotContain("answer");
        her.EventsReceived.ShouldNotContain("iceCandidate");

        // The doctor's offer reaches her, marked as a clinician's, which is the only kind her page takes.
        (await doctorHub.InvokeAsync("SendOffer", sessionId, "v=0 the doctor's offer")).ShouldBeNull();
        var doctors = (await her.EventAsync("offer")).GetProperty("arguments")[0];
        (doctors.GetProperty("from").GetGuid(), doctors.GetProperty("role").GetString()).ShouldBe((doctorSeat, nameof(TelehealthRole.Clinician)));

        // Each admission is in the audit trail as a warning: who admitted whom, by the name they gave, and that he joined
        // her in the call.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var admissions = await db.Set<AuditEvent>().AsNoTracking()
                .Where(a => a.Action == "telehealth.participant_admitted" && a.EntityId == sessionId.ToString())
                .OrderBy(a => a.Id)
                .ToListAsync(Ct);
            admissions.Count.ShouldBe(2, "each person the doctor admitted");
            admissions.ShouldAllBe(a => a.Severity == AuditSeverity.Warning && a.Category == AuditCategories.Security && a.PatientId != null);
            admissions.ShouldAllBe(a => !string.IsNullOrWhiteSpace(a.UserName), "who admitted them");
            admissions.Select(a => JsonSerializer.Deserialize<JsonElement>(a.Details.ShouldNotBeNull()))
                .Select(d => (d.GetProperty("participantId").GetGuid(), d.GetProperty("name").GetString(), d.GetProperty("role").GetString(), d.GetProperty("othersInCall").GetBoolean()))
                .ShouldBe([(herSeat, "Lakshmi", nameof(TelehealthRole.Guest), false), (hisSeat, "Ravi", nameof(TelehealthRole.Guest), true)], ignoreOrder: true);
        }

        await doctor.PostAsync<TelehealthSessionDetail>($"/api/v1/telehealth/sessions/{sessionId}/end", new EndTelehealthSessionRequest(QualityNotes: null));
    }

    [Fact]
    public async Task A_guest_the_doctor_removes_as_his_browser_comes_back_waits_and_is_given_none_of_the_chat()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var (sessionId, token) = await VideoConsultationNowAsync(frontOffice, doctor);
        await using var doctorHub = await LongPollingHub.ConnectAsync(doctor, TelehealthHub.Path);
        (await doctorHub.InvokeAsync("JoinAsClinician", sessionId)).ShouldBeNull();

        // The doctor admitted the neighbour by mistake, and talks to the patient by chat.
        var hisBrowser = server.AnonymousOnPortal(ownAddress: true);
        await using var him = await LongPollingHub.ConnectAsync(hisBrowser, TelehealthHub.Path);
        var his = await him.InvokeForResultAsync("JoinAsGuest", sessionId, token, null, "Ravi");
        var hisSeat = his.GetProperty("participantId").GetGuid();
        var credential = his.GetProperty("rejoinToken").GetString().ShouldNotBeNull();
        (await doctorHub.InvokeAsync("Admit", sessionId, hisSeat)).ShouldBeNull();
        (await doctorHub.InvokeAsync("SendChat", sessionId, "Your sugar reports are back")).ShouldBeNull();

        // His connection drops, and his browser comes back with its credential. The doctor removes him at that very
        // moment: after the hub saved his new seat, before it found the seat still in the call.
        await him.DisposeAsync();
        await using var back = await LongPollingHub.ConnectAsync(hisBrowser, TelehealthHub.Path);
        var hold = server.TelehealthGroupJoins.HoldNext(back.ConnectionId, TelehealthGroups.Room(sessionId));
        var joining = back.InvokeForResultAsync("JoinAsGuest", sessionId, token, credential, "Ravi");
        await ReachedAsync(hold, joining);
        (await doctorHub.InvokeAsync("Decline", sessionId, hisSeat, true)).ShouldBeNull();
        hold.Release();
        var rejoined = await joining;

        // His browser is told it waits, with none of the chat, and that the doctor removed it.
        rejoined.GetProperty("admitted").GetBoolean().ShouldBeFalse("a guest removed as he came back is not in the call");
        rejoined.GetProperty("recentMessages").GetArrayLength().ShouldBe(0, "only a participant in the call reads its chat");
        (await back.EventAsync("declined")).GetProperty("arguments")[0].GetProperty("removed").GetBoolean().ShouldBeTrue();
        back.EventsReceived.ShouldNotContain("chatMessage");

        // Nothing the call says reaches him, and he can say nothing in it.
        (await doctorHub.InvokeAsync("SendChat", sessionId, "Take the tablets after food")).ShouldBeNull();
        (await back.InvokeAsync("SendChat", sessionId, "Hello?")).ShouldNotBeNull().ShouldContain("no longer in this consultation");
        back.EventsReceived.ShouldNotContain("chatMessage");

        await doctor.PostAsync<TelehealthSessionDetail>($"/api/v1/telehealth/sessions/{sessionId}/end", new EndTelehealthSessionRequest(QualityNotes: null));
    }

    [Fact]
    public async Task A_screen_catching_up_as_the_doctor_removes_its_guest_is_answered_as_out_of_the_call()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var (sessionId, token) = await VideoConsultationNowAsync(frontOffice, doctor);
        await using var doctorHub = await LongPollingHub.ConnectAsync(doctor, TelehealthHub.Path);
        (await doctorHub.InvokeAsync("JoinAsClinician", sessionId)).ShouldBeNull();

        var hisBrowser = server.AnonymousOnPortal(ownAddress: true);
        await using var him = await LongPollingHub.ConnectAsync(hisBrowser, TelehealthHub.Path);
        var hisSeat = (await him.InvokeForResultAsync("JoinAsGuest", sessionId, token, null, "Ravi")).GetProperty("participantId").GetGuid();
        (await doctorHub.InvokeAsync("Admit", sessionId, hisSeat)).ShouldBeNull();
        await him.EventAsync("admitted");
        (await doctorHub.InvokeAsync("SendChat", sessionId, "Your sugar reports are back")).ShouldBeNull();

        // With several servers, Redis was away: his screen asks for the consultation again (resync) just as the doctor
        // removes him, after the hub read his seat in the call and before it found it still there.
        var hold = server.TelehealthGroupJoins.HoldNext(him.ConnectionId, TelehealthGroups.Room(sessionId));
        var refreshing = him.InvokeForResultAsync("Refresh", sessionId);
        await ReachedAsync(hold, refreshing);
        (await doctorHub.InvokeAsync("Decline", sessionId, hisSeat, true)).ShouldBeNull();
        hold.Release();
        var refreshed = await refreshing;

        refreshed.GetProperty("admitted").GetBoolean().ShouldBeFalse("a guest removed meanwhile is not in the call");
        refreshed.GetProperty("recentMessages").GetArrayLength().ShouldBe(0, "only a participant in the call reads its chat");

        // His connection is out of the room: what the call says next does not reach him.
        var before = him.EventsReceived.Count;
        (await doctorHub.InvokeAsync("SendChat", sessionId, "Take the tablets after food")).ShouldBeNull();
        (await him.InvokeAsync("SendChat", sessionId, "Hello?")).ShouldNotBeNull().ShouldContain("no longer in this consultation");
        him.EventsReceived.Skip(before).ShouldNotContain("chatMessage");

        await doctor.PostAsync<TelehealthSessionDetail>($"/api/v1/telehealth/sessions/{sessionId}/end", new EndTelehealthSessionRequest(QualityNotes: null));
    }

    [Fact]
    public async Task The_connection_a_waiting_browser_left_behind_never_takes_its_entry_out_of_the_waiting_room()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var (sessionId, token) = await VideoConsultationNowAsync(frontOffice, doctor);
        await using var doctorHub = await LongPollingHub.ConnectAsync(doctor, TelehealthHub.Path);
        (await doctorHub.InvokeAsync("JoinAsClinician", sessionId)).ShouldBeNull();

        var herBrowser = server.AnonymousOnPortal(ownAddress: true);
        await using var first = await LongPollingHub.ConnectAsync(herBrowser, TelehealthHub.Path);
        var credential = (await first.InvokeForResultAsync("JoinAsGuest", sessionId, token, null, "Lakshmi")).GetProperty("rejoinToken").GetString();

        // Her browser joins again on a new connection while the old one goes away, at the same moment.
        await using var second = await LongPollingHub.ConnectAsync(herBrowser, TelehealthHub.Path);
        var joining = second.InvokeForResultAsync("JoinAsGuest", sessionId, token, credential, "Lakshmi");
        var leaving = first.InvokeAsync("Leave", sessionId);
        await Task.WhenAll(joining, leaving);
        var again = await joining;

        // Whichever came first, the doctor sees her waiting once, on the connection she has now, and can admit her.
        var waiting = (await doctorHub.InvokeForResultAsync("Refresh", sessionId)).GetProperty("waiting").EnumerateArray()
            .Select(w => w.GetProperty("participantId").GetGuid()).ToList();
        waiting.ShouldBe([again.GetProperty("participantId").GetGuid()], "the entry her browser holds is the one the doctor sees");
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var seat = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<TelehealthParticipant>().AsNoTracking().SingleAsync(p => p.Id == waiting[0], Ct);
            (seat.ConnectionId, seat.LeftAt).ShouldBe((second.ConnectionId, null), "the old connection leaving does not mark her entry left");
        }

        (await doctorHub.InvokeAsync("Admit", sessionId, waiting[0])).ShouldBeNull();
        await second.EventAsync("admitted");
        (await second.InvokeAsync("SendChat", sessionId, "Can you hear me?")).ShouldBeNull();

        await doctor.PostAsync<TelehealthSessionDetail>($"/api/v1/telehealth/sessions/{sessionId}/end", new EndTelehealthSessionRequest(QualityNotes: null));
    }

    [Fact]
    public async Task A_browser_joining_again_as_the_doctor_admits_its_entry_goes_into_the_call_keeping_its_credential()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var (sessionId, token) = await VideoConsultationNowAsync(frontOffice, doctor);
        await using var doctorHub = await LongPollingHub.ConnectAsync(doctor, TelehealthHub.Path);
        (await doctorHub.InvokeAsync("JoinAsClinician", sessionId)).ShouldBeNull();

        var herBrowser = server.AnonymousOnPortal(ownAddress: true);
        await using var first = await LongPollingHub.ConnectAsync(herBrowser, TelehealthHub.Path);
        var joined = await first.InvokeForResultAsync("JoinAsGuest", sessionId, token, null, "Lakshmi");
        var entry = joined.GetProperty("participantId").GetGuid();
        var credential = joined.GetProperty("rejoinToken").GetString().ShouldNotBeNull();

        // Her browser joins again on a new connection as the doctor admits her entry, at the same moment.
        await using var second = await LongPollingHub.ConnectAsync(herBrowser, TelehealthHub.Path);
        var joining = second.InvokeForResultAsync("JoinAsGuest", sessionId, token, credential, "Lakshmi");
        var admitting = doctorHub.InvokeAsync("Admit", sessionId, entry);
        await Task.WhenAll(joining, admitting);
        (await admitting).ShouldBeNull();
        var again = await joining;

        // Whichever came first, her browser keeps its credential and is in the call on its new connection: straight away,
        // or once the admission of the entry it took over reaches it. Nobody is left waiting.
        again.GetProperty("rejoinToken").GetString().ShouldBe(credential, "the admitted entry's credential is the one her browser holds");
        if (!again.GetProperty("admitted").GetBoolean())
        {
            again.GetProperty("participantId").GetGuid().ShouldBe(entry, "she took her entry over before the doctor admitted it");
            await second.EventAsync("admitted");
        }

        (await second.InvokeAsync("SendChat", sessionId, "Can you hear me?")).ShouldBeNull();
        (await doctorHub.InvokeForResultAsync("Refresh", sessionId)).GetProperty("waiting").GetArrayLength().ShouldBe(0, "nobody is left waiting");

        await doctor.PostAsync<TelehealthSessionDetail>($"/api/v1/telehealth/sessions/{sessionId}/end", new EndTelehealthSessionRequest(QualityNotes: null));
    }

    /// <summary>
    /// Waits until the hub comes to <paramref name="hold"/> during <paramref name="call"/>, and fails with the reason when the
    /// call ends without coming to it.
    /// </summary>
    private static async Task ReachedAsync(TelehealthGroupJoins.Hold hold, Task call)
    {
        await Task.WhenAny(hold.Reached, call).WaitAsync(TimeSpan.FromSeconds(30), Ct);
        if (!hold.Reached.IsCompleted)
        {
            await call;
            throw new InvalidOperationException("The hub answered without coming to the held join.");
        }
    }

    /// <summary>Five wrong tokens, each on a new connection from an address of its own: only the link's count can stop them.</summary>
    private async Task LockTheLinkAsync(Guid sessionId)
    {
        for (var attempt = 0; attempt < GuestJoinLimiter.MaxFailuresPerLink; attempt++)
        {
            await using var guesser = await LongPollingHub.ConnectAsync(server.AnonymousFrom(OtherAddress(attempt)), TelehealthHub.Path);
            (await guesser.InvokeAsync("JoinAsGuest", sessionId, JoinTokens.NewToken(), null, "Guess")).ShouldNotBeNull().ShouldContain("link is not valid");
        }
    }

    [Fact]
    public async Task A_guest_who_joined_with_the_link_is_refused_the_calls_of_staff_and_portal_users_and_may_make_every_call_of_the_guest_page()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var (sessionId, token) = await VideoConsultationNowAsync(frontOffice, doctor);
        await using var doctorHub = await LongPollingHub.ConnectAsync(doctor, TelehealthHub.Path);
        var doctorSeat = (await doctorHub.InvokeForResultAsync("JoinAsClinician", sessionId)).GetProperty("participantId").GetGuid();

        // Waiting with the link's seat, he may not join as the doctor or as a portal patient, nor admit or turn anyone away.
        // Any caller reaches these methods, so each refuses him itself (TelehealthHubAuthorizationTests does so before a
        // join), whichever runtime runs it.
        await using var guest = await LongPollingHub.ConnectAsync(server.AnonymousOnPortal(ownAddress: true), TelehealthHub.Path);
        var seat = (await guest.InvokeForResultAsync("JoinAsGuest", sessionId, token, null, "Ravi")).GetProperty("participantId").GetGuid();
        await ShouldBeRefusedByTheHubAsync(guest, sessionId, seat, doctorSeat);
        (await doctorHub.InvokeForResultAsync("Refresh", sessionId)).GetProperty("waiting").EnumerateArray()
            .Select(w => w.GetProperty("participantId").GetGuid()).ShouldBe([seat], "he is still waiting: none of his calls changed anything");

        // Admitted, he may make every call the guest's page makes, and send an offer, which a patient-side connection may.
        (await doctorHub.InvokeAsync("Admit", sessionId, seat)).ShouldBeNull();
        (await guest.InvokeForResultAsync("Refresh", sessionId)).GetProperty("admitted").GetBoolean().ShouldBeTrue();
        (await guest.InvokeAsync("SendChat", sessionId, "Hello doctor")).ShouldBeNull();
        (await guest.InvokeAsync("SendOffer", sessionId, "v=0 his offer")).ShouldBeNull();
        (await guest.InvokeAsync("SendAnswer", sessionId, "v=0 his answer")).ShouldBeNull();
        (await guest.InvokeAsync("SendIceCandidate", sessionId, """{"candidate":"candidate:1 1 udp 1 192.0.2.20 50000 typ host"}""")).ShouldBeNull();
        (await guest.InvokeAsync("ChangeMediaMode", sessionId, true)).ShouldBeNull();
        (await guest.InvokeAsync("ReportQuality", sessionId, new ConnectionQualitySample(180, 1.5m, 600, AudioOnly: false))).ShouldBeNull();
        (await guest.InvokeAsync("Leave", sessionId)).ShouldBeNull();

        await doctor.PostAsync<TelehealthSessionDetail>($"/api/v1/telehealth/sessions/{sessionId}/end", new EndTelehealthSessionRequest(QualityNotes: null));
    }

    /// <summary>
    /// The hub's own refusal of each call that is not a guest's, to a <paramref name="guest"/> waiting with
    /// <paramref name="seat"/>: the joins for staff and portal users check the caller's sign-in and permissions, and
    /// admitting and declining check that the caller's seat is the doctor's.
    /// </summary>
    private static async Task ShouldBeRefusedByTheHubAsync(LongPollingHub guest, Guid sessionId, Guid seat, Guid doctorSeat)
    {
        const string OnlyTheDoctor = "Only the doctor can do this.";
        (string Method, object?[] Arguments, string Refusal)[] notForAGuest =
        [
            ("JoinAsClinician", [sessionId], "You are not allowed to run video consultations."),
            ("JoinAsPatient", [sessionId], "Please sign in to the patient portal first."),
            ("Admit", [sessionId, seat], OnlyTheDoctor),
            ("Admit", [sessionId, null], OnlyTheDoctor),
            ("Decline", [sessionId, seat, false], OnlyTheDoctor),
            ("Decline", [sessionId, doctorSeat, true], OnlyTheDoctor),
        ];
        foreach (var (method, arguments, refusal) in notForAGuest)
        {
            (await guest.InvokeAsync(method, arguments))
                .ShouldBe($"An unexpected error occurred invoking '{method}' on the server. HubException: {refusal}", $"{method} is not a guest's call");
        }
    }

    [Fact]
    public async Task Consent_to_record_keeps_the_patients_words_and_every_answer_is_in_the_audit_trail()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var (sessionId, _) = await VideoConsultationNowAsync(frontOffice, doctor);
        var path = $"/api/v1/telehealth/sessions/{sessionId}/recording-consent";

        // Agreeing needs what the patient was asked and agreed to: a tick alone is not their consent.
        using (var bare = await doctor.SendRawAsync(HttpMethod.Post, path, new RecordingConsentRequest(true)))
        {
            bare.StatusCode.ShouldBe(System.Net.HttpStatusCode.BadRequest);
            (await bare.Content.ReadAsStringAsync(Ct)).ShouldContain("statement");
        }

        // Agreed with their words, then withdrawn: each answer is audited, the withdrawal at Warning.
        await doctor.PostAsync(path, new RecordingConsentRequest(true, "Asked whether she agrees to the consultation being recorded; she agreed."));
        await doctor.PostAsync(path, new RecordingConsentRequest(false));
        await using var scope = server.Services.CreateAsyncScope();
        var id = sessionId.ToString();
        var trail = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .Where(e => e.EntityId == id && e.Action.StartsWith("telehealth.recording"))
            .OrderBy(e => e.Id)
            .Select(e => new { e.Action, e.Severity, e.Summary })
            .ToListAsync(Ct);
        trail.Select(e => (e.Action, e.Severity)).ShouldBe([
            ("telehealth.recording_consent_given", AuditSeverity.Info),
            ("telehealth.recording_consent_withdrawn", AuditSeverity.Warning),
        ]);
        trail[0].Summary.ShouldNotBeNull().ShouldContain("she agreed");

        // The longest statement allowed is kept whole in the details; the summary is cut to fit its column.
        var longest = "Asked whether she agrees to being recorded. " + new string('a', 1000 - 44);
        await doctor.PostAsync(path, new RecordingConsentRequest(true, longest));
        var given = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .Where(e => e.EntityId == id && e.Action == "telehealth.recording_consent_given")
            .OrderByDescending(e => e.Id).FirstAsync(Ct);
        given.Summary.ShouldNotBeNull().Length.ShouldBe(1000);
        given.Summary.ShouldEndWith("…");
        given.Details.ShouldNotBeNull().ShouldContain(longest);
    }

    /// <summary>
    /// A video consultation with the doctor starting now, made at the desk without sending the link, with the patient's
    /// consent to be seen by video on record (so the doctor may admit her), and the token of its link.
    /// </summary>
    private static async Task<(Guid SessionId, string Token)> VideoConsultationNowAsync(ApiClient frontOffice, ApiClient doctor)
    {
        var practitionerId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var patient = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        await frontOffice.PostAsync<JsonElement>($"/api/v1/patients/{patient.Id}/consents",
            new CaptureConsentRequest(ConsentType.Telehealth, null, true, null, null, null, null, "Agreed on the phone"));
        var link = await frontOffice.PostAsync<TelehealthLinkIssued>("/api/v1/telehealth/sessions", new CreateTelehealthSessionRequest(
            AppointmentId: null, patient.Id, practitionerId, DateTimeOffset.UtcNow, DurationMinutes: 15, SendLink: false));
        return (link.SessionId, TokenOf(link.JoinUrl));
    }

    /// <summary>The token of a join link (<c>…/portal/telehealth/{sessionId}?t={token}</c>).</summary>
    private static string TokenOf(string joinUrl) => Uri.UnescapeDataString(joinUrl[(joinUrl.IndexOf("?t=", StringComparison.Ordinal) + 3)..]);

    /// <summary>A documentation address (TEST-NET-3) for one guess, apart from the test's own address and the others'.</summary>
    private static string OtherAddress(int attempt) =>
        string.Create(CultureInfo.InvariantCulture, $"203.0.113.{(Random.Shared.Next(40) * 5) + attempt + 1}");
}
