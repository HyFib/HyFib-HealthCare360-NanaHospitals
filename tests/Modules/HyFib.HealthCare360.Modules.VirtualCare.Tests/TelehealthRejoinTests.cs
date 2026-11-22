using HyFib.HealthCare360.Modules.VirtualCare.Domain;

namespace HyFib.HealthCare360.Modules.VirtualCare.Tests;

/// <summary>
/// Who goes straight back into a running video consultation without the waiting room (TEL-03). The patient joins by the
/// SMS link and the doctor admits her; her son forwards the link to a neighbour, who opens it ten minutes later: he must
/// wait for the doctor, who sees him as a new person. Only the same guest browser, holding the re-join credential it was
/// given, or the same signed-in portal user, goes back in.
/// </summary>
public sealed class TelehealthRejoinTests
{
    // 10:00 IST on 21 Nov 2026.
    private static readonly DateTimeOffset Start = new(2026, 11, 21, 4, 30, 0, TimeSpan.Zero);

    [Fact]
    public void The_admitted_guest_goes_straight_back_into_the_running_call_with_her_credential()
    {
        var session = RunningSession();
        var (patient, credential) = AdmittedGuest(session);

        TelehealthRejoin.ReturningAs(session, TelehealthRole.Guest, null, credential, [patient]).ShouldBe(patient);
    }

    [Fact]
    public void A_second_person_opening_the_forwarded_link_waits_for_the_doctor()
    {
        var session = RunningSession();
        var (patient, _) = AdmittedGuest(session);

        // The neighbour has the link, which got him past the hub's token check, but not her browser's credential.
        TelehealthRejoin.ReturningAs(session, TelehealthRole.Guest, null, null, [patient])
            .ShouldBeNull("another guest with the same link went straight into the consultation without the doctor admitting him");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void The_same_guest_without_her_credential_waits(string? credential)
    {
        // She closed the tab and opened the SMS link again: to the server she is a new person, whom the doctor admits again.
        var session = RunningSession();
        var (patient, _) = AdmittedGuest(session);

        TelehealthRejoin.ReturningAs(session, TelehealthRole.Guest, null, credential, [patient]).ShouldBeNull();
    }

    [Fact]
    public void A_wrong_credential_waits()
    {
        var session = RunningSession();
        var (patient, credential) = AdmittedGuest(session);
        var altered = (credential[0] == 'A' ? 'B' : 'A') + credential[1..];

        TelehealthRejoin.ReturningAs(session, TelehealthRole.Guest, null, TelehealthRejoin.NewCredential(), [patient]).ShouldBeNull();
        TelehealthRejoin.ReturningAs(session, TelehealthRole.Guest, null, altered, [patient]).ShouldBeNull();
        TelehealthRejoin.ReturningAs(session, TelehealthRole.Guest, null, credential + "x", [patient]).ShouldBeNull();
    }

    [Fact]
    public void The_credential_of_a_guest_the_doctor_never_admitted_waits()
    {
        // The neighbour got a credential of his own when he joined the waiting room; it opens nothing until he is admitted.
        var session = RunningSession();
        var (patient, _) = AdmittedGuest(session);
        var neighbour = new TelehealthParticipant { SessionId = session.Id, Role = TelehealthRole.Guest, JoinedAt = Start.AddMinutes(10) };
        var his = neighbour.GiveRejoinCredential();

        TelehealthRejoin.ReturningAs(session, TelehealthRole.Guest, null, his, [patient, neighbour]).ShouldBeNull();

        neighbour.Admit(Start.AddMinutes(12));
        TelehealthRejoin.ReturningAs(session, TelehealthRole.Guest, null, his, [patient, neighbour]).ShouldBe(neighbour);
    }

    [Fact]
    public void A_credential_opens_only_its_own_consultation()
    {
        var first = RunningSession();
        var (patient, credential) = AdmittedGuest(first);
        var second = RunningSession();
        var copied = new TelehealthParticipant
        {
            SessionId = second.Id,
            Role = TelehealthRole.Guest,
            JoinedAt = Start,
            AdmittedAt = Start,
            RejoinTokenHash = patient.RejoinTokenHash,
        };

        TelehealthRejoin.ReturningAs(second, TelehealthRole.Guest, null, credential, [patient, copied]).ShouldBeNull();
    }

    [Fact]
    public void Nobody_goes_straight_in_unless_the_call_is_in_progress()
    {
        var session = RunningSession();
        var (patient, credential) = AdmittedGuest(session);
        session.End(Start.AddMinutes(14), null);

        TelehealthRejoin.ReturningAs(session, TelehealthRole.Guest, null, credential, [patient]).ShouldBeNull();
    }

    [Fact]
    public void A_guest_back_in_the_call_keeps_her_credential_for_the_next_drop()
    {
        var session = RunningSession();
        var (patient, credential) = AdmittedGuest(session);
        var back = new TelehealthParticipant { SessionId = session.Id, Role = TelehealthRole.Guest, JoinedAt = Start.AddMinutes(5), AdmittedAt = Start.AddMinutes(5) };

        back.KeepRejoinCredential(patient);

        back.RejoinTokenHash.ShouldBe(patient.RejoinTokenHash);
        TelehealthRejoin.ReturningAs(session, TelehealthRole.Guest, null, credential, [back]).ShouldBe(back);
    }

    [Fact]
    public void A_signed_in_patient_goes_back_by_her_user_id()
    {
        var session = RunningSession();
        var user = Guid.CreateVersion7();
        var portal = new TelehealthParticipant { SessionId = session.Id, Role = TelehealthRole.Patient, UserId = user, JoinedAt = Start, AdmittedAt = Start };

        TelehealthRejoin.ReturningAs(session, TelehealthRole.Patient, user, null, [portal]).ShouldBe(portal);
        TelehealthRejoin.ReturningAs(session, TelehealthRole.Patient, Guid.CreateVersion7(), null, [portal]).ShouldBeNull();
        TelehealthRejoin.ReturningAs(session, TelehealthRole.Patient, null, null, [portal]).ShouldBeNull();
    }

    [Fact]
    public void A_guest_and_a_signed_in_patient_never_stand_in_for_each_other()
    {
        var session = RunningSession();
        var (guest, credential) = AdmittedGuest(session);
        var user = Guid.CreateVersion7();
        var portal = new TelehealthParticipant { SessionId = session.Id, Role = TelehealthRole.Patient, UserId = user, JoinedAt = Start, AdmittedAt = Start };

        TelehealthRejoin.ReturningAs(session, TelehealthRole.Guest, null, null, [portal]).ShouldBeNull();
        TelehealthRejoin.ReturningAs(session, TelehealthRole.Patient, Guid.CreateVersion7(), credential, [guest]).ShouldBeNull();
    }

    [Fact]
    public void A_guest_the_doctor_removed_from_the_call_does_not_come_straight_back()
    {
        // The neighbour was admitted by mistake and removed: his seats lose the credential, so his browser waits again.
        var session = RunningSession();
        var (neighbour, his) = AdmittedGuest(session);
        var back = new TelehealthParticipant { SessionId = session.Id, Role = TelehealthRole.Guest, JoinedAt = Start.AddMinutes(5), AdmittedAt = Start.AddMinutes(5) };
        back.KeepRejoinCredential(neighbour);

        neighbour.RejoinTokenHash = null;
        back.RejoinTokenHash = null;

        TelehealthRejoin.ReturningAs(session, TelehealthRole.Guest, null, his, [neighbour, back]).ShouldBeNull();
    }

    [Fact]
    public void The_same_browser_joining_again_while_it_waits_takes_over_its_entry()
    {
        // Her connection dropped in the waiting room before the server noticed: one browser, one entry for the doctor.
        var session = RunningSession();
        var waiting = new TelehealthParticipant { SessionId = session.Id, Role = TelehealthRole.Guest, DisplayName = "Lakshmi", JoinedAt = Start };
        var credential = waiting.GiveRejoinCredential();

        TelehealthRejoin.StillWaitingAs(session, credential, [waiting]).ShouldBe(waiting);
        TelehealthRejoin.ReturningAs(session, TelehealthRole.Guest, null, credential, [waiting]).ShouldBeNull("she is not admitted yet");
    }

    [Fact]
    public void Only_an_entry_still_waiting_is_taken_over()
    {
        var session = RunningSession();
        var waiting = new TelehealthParticipant { SessionId = session.Id, Role = TelehealthRole.Guest, JoinedAt = Start };
        var credential = waiting.GiveRejoinCredential();

        TelehealthRejoin.StillWaitingAs(session, null, [waiting]).ShouldBeNull();
        TelehealthRejoin.StillWaitingAs(session, TelehealthRejoin.NewCredential(), [waiting]).ShouldBeNull("another browser's entry is not taken over");

        waiting.Admit(Start.AddMinutes(1));
        TelehealthRejoin.StillWaitingAs(session, credential, [waiting]).ShouldBeNull("an admitted entry goes back into the call instead");

        var declined = new TelehealthParticipant { SessionId = session.Id, Role = TelehealthRole.Guest, JoinedAt = Start };
        var his = declined.GiveRejoinCredential();
        declined.Leave(Start.AddMinutes(2));
        TelehealthRejoin.StillWaitingAs(session, his, [declined]).ShouldBeNull("a declined entry is gone: joining again is a new person");
    }

    [Fact]
    public void A_closed_consultation_has_no_waiting_entry_to_take_over()
    {
        var session = TelehealthSession.Schedule(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), null, Start, Start.AddMinutes(15));
        session.IssueJoinToken();
        var waiting = new TelehealthParticipant { SessionId = session.Id, Role = TelehealthRole.Guest, JoinedAt = Start };
        var credential = waiting.GiveRejoinCredential();
        session.Cancel("Doctor unwell", Start);

        TelehealthRejoin.StillWaitingAs(session, credential, [waiting]).ShouldBeNull();
    }

    [Fact]
    public void Credentials_are_random_long_and_kept_only_as_a_hash()
    {
        var session = RunningSession();
        var participant = new TelehealthParticipant { SessionId = session.Id, Role = TelehealthRole.Guest, JoinedAt = Start };

        var credential = participant.GiveRejoinCredential();

        credential.Length.ShouldBeGreaterThanOrEqualTo(43);
        credential.ShouldAllBe(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_');
        credential.ShouldNotBe(TelehealthRejoin.NewCredential());
        participant.RejoinTokenHash.ShouldBe(TelehealthRejoin.Hash(session.Id, credential));
        participant.RejoinTokenHash!.ShouldNotContain(credential);
    }

    [Fact]
    public void An_oversized_credential_is_refused_before_hashing()
    {
        var session = RunningSession();
        var huge = new string('a', TelehealthRejoin.MaxCredentialLength + 1);
        var guest = new TelehealthParticipant
        {
            SessionId = session.Id,
            Role = TelehealthRole.Guest,
            JoinedAt = Start,
            AdmittedAt = Start,
            RejoinTokenHash = TelehealthRejoin.Hash(session.Id, huge),
        };

        TelehealthRejoin.ReturningAs(session, TelehealthRole.Guest, null, huge, [guest]).ShouldBeNull();
    }

    private static TelehealthSession RunningSession()
    {
        var session = TelehealthSession.Schedule(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), null, Start, Start.AddMinutes(15));
        session.IssueJoinToken();
        session.Start(Start);
        return session;
    }

    /// <summary>The patient, joined by the SMS link and admitted by the doctor, and the credential her browser holds.</summary>
    private static (TelehealthParticipant Patient, string Credential) AdmittedGuest(TelehealthSession session)
    {
        var patient = new TelehealthParticipant { SessionId = session.Id, Role = TelehealthRole.Guest, DisplayName = "Lakshmi", JoinedAt = Start };
        var credential = patient.GiveRejoinCredential();
        patient.Admit(Start.AddMinutes(1));
        return (patient, credential);
    }
}
