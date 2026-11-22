using HyFib.HealthCare360.Modules.VirtualCare.Domain;
using HyFib.HealthCare360.Modules.VirtualCare.Services;

namespace HyFib.HealthCare360.Modules.VirtualCare.Tests;

/// <summary>
/// The doctor's list of who is admitted to a running video consultation (TEL-03), from which the console warns that
/// whoever waits joined separately. It comes from the server's participants, not from the live video, so it stays when
/// the patient's connection drops: that is when a forwarded link's second person would otherwise look like her coming back.
/// </summary>
public sealed class AdmittedPeopleTests
{
    // 10:00 IST on 21 Nov 2026.
    private static readonly DateTimeOffset Start = new(2026, 11, 21, 4, 30, 0, TimeSpan.Zero);

    [Fact]
    public void A_guest_whose_connection_dropped_is_still_admitted_and_not_in_the_call()
    {
        var session = RunningSession();
        var (lakshmi, _) = AdmittedGuest(session, "Lakshmi", Start);
        lakshmi.Leave(Start.AddMinutes(9));

        var person = TelehealthQueries.AdmittedPeople(session, [lakshmi]).ShouldHaveSingleItem();

        person.DisplayName.ShouldBe("Lakshmi");
        person.InCall.ShouldBeFalse();
        person.LeftAt.ShouldBe(Start.AddMinutes(9));
        person.AdmittedAt.ShouldBe(Start.AddMinutes(1));
    }

    [Fact]
    public void Each_seat_a_guest_came_back_on_is_the_same_person()
    {
        // Her mobile data dropped twice; each time her browser came back in with its credential, on a seat of its own.
        var session = RunningSession();
        var (first, _) = AdmittedGuest(session, "Lakshmi", Start);
        first.Leave(Start.AddMinutes(4));
        var second = BackIn(first, Start.AddMinutes(5));
        second.Leave(Start.AddMinutes(8));
        var third = BackIn(first, Start.AddMinutes(9));

        var person = TelehealthQueries.AdmittedPeople(session, [first, second, third]).ShouldHaveSingleItem();

        person.ParticipantId.ShouldBe(third.Id, "the latest seat is the one to name");
        person.AdmittedAt.ShouldBe(Start.AddMinutes(1), "when the doctor first admitted her");
        person.InCall.ShouldBeTrue();
        person.LeftAt.ShouldBeNull();
    }

    [Fact]
    public void Two_browsers_with_the_same_name_are_two_people()
    {
        // The neighbour typed her name too: the doctor still sees two people admitted.
        var session = RunningSession();
        var (lakshmi, _) = AdmittedGuest(session, "Lakshmi", Start);
        var (neighbour, _) = AdmittedGuest(session, "Lakshmi", Start.AddMinutes(10));

        TelehealthQueries.AdmittedPeople(session, [lakshmi, neighbour]).Select(p => p.ParticipantId).ShouldBe([lakshmi.Id, neighbour.Id]);
    }

    [Fact]
    public void A_guest_removed_from_the_call_is_not_admitted_any_more()
    {
        var session = RunningSession();
        var (lakshmi, _) = AdmittedGuest(session, "Lakshmi", Start);
        var (neighbour, _) = AdmittedGuest(session, "Ravi", Start.AddMinutes(10));
        neighbour.Leave(Start.AddMinutes(12));
        neighbour.RejoinTokenHash = null;

        TelehealthQueries.AdmittedPeople(session, [lakshmi, neighbour]).ShouldHaveSingleItem().ParticipantId.ShouldBe(lakshmi.Id);
    }

    [Fact]
    public void A_portal_user_is_one_person_by_their_user_id()
    {
        var session = RunningSession();
        var user = Guid.CreateVersion7();
        var phone = new TelehealthParticipant
        {
            SessionId = session.Id,
            Role = TelehealthRole.Patient,
            UserId = user,
            DisplayName = "Lakshmi Devi",
            JoinedAt = Start,
            AdmittedAt = Start.AddMinutes(1),
        };
        phone.Leave(Start.AddMinutes(3));
        var again = new TelehealthParticipant
        {
            SessionId = session.Id,
            Role = TelehealthRole.Patient,
            UserId = user,
            DisplayName = "Lakshmi Devi",
            JoinedAt = Start.AddMinutes(4),
            AdmittedAt = Start.AddMinutes(4),
        };

        var person = TelehealthQueries.AdmittedPeople(session, [phone, again]).ShouldHaveSingleItem();

        (person.ParticipantId, person.Role, person.InCall).ShouldBe((again.Id, TelehealthRole.Patient, true));
    }

    [Fact]
    public void Nobody_waiting_or_turned_away_and_no_doctor_is_admitted()
    {
        var session = RunningSession();
        var doctor = new TelehealthParticipant { SessionId = session.Id, Role = TelehealthRole.Clinician, UserId = Guid.CreateVersion7(), JoinedAt = Start, AdmittedAt = Start };
        var waiting = new TelehealthParticipant { SessionId = session.Id, Role = TelehealthRole.Guest, DisplayName = "Ravi", JoinedAt = Start.AddMinutes(10) };
        waiting.GiveRejoinCredential();
        var declined = new TelehealthParticipant { SessionId = session.Id, Role = TelehealthRole.Guest, DisplayName = "Ravi", JoinedAt = Start.AddMinutes(11) };
        declined.GiveRejoinCredential();
        declined.Leave(Start.AddMinutes(12));

        TelehealthQueries.AdmittedPeople(session, [doctor, waiting, declined]).ShouldBeEmpty();
    }

    [Fact]
    public void Only_a_consultation_in_progress_has_anyone_to_come_back()
    {
        var session = RunningSession();
        var (lakshmi, _) = AdmittedGuest(session, "Lakshmi", Start);
        session.End(Start.AddMinutes(15), null);

        TelehealthQueries.AdmittedPeople(session, [lakshmi]).ShouldBeEmpty();
    }

    private static TelehealthSession RunningSession()
    {
        var session = TelehealthSession.Schedule(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), null, Start, Start.AddMinutes(15));
        session.IssueJoinToken();
        session.Start(Start);
        return session;
    }

    private static (TelehealthParticipant Guest, string Credential) AdmittedGuest(TelehealthSession session, string name, DateTimeOffset joinedAt)
    {
        var guest = new TelehealthParticipant { SessionId = session.Id, Role = TelehealthRole.Guest, DisplayName = name, JoinedAt = joinedAt };
        var credential = guest.GiveRejoinCredential();
        guest.Admit(joinedAt.AddMinutes(1));
        return (guest, credential);
    }

    private static TelehealthParticipant BackIn(TelehealthParticipant earlier, DateTimeOffset at)
    {
        var seat = new TelehealthParticipant { SessionId = earlier.SessionId, Role = earlier.Role, DisplayName = earlier.DisplayName, JoinedAt = at, AdmittedAt = at };
        seat.KeepRejoinCredential(earlier);
        return seat;
    }
}
