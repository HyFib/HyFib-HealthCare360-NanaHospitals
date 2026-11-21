using HyFib.HealthCare360.Modules.Clinical.Domain.Emergency;
using HyFib.HealthCare360.Modules.Clinical.Features.Emergency;
using HyFib.HealthCare360.Modules.Clinical.Services;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.Modules.Clinical.Tests;

/// <summary>
/// An emergency patient who dies or absconds (wave 3): the case does not close on free-text notes alone. A death closes
/// at once only with the patient's death certificate a second doctor confirmed; without one, a medico-legal death whose
/// post-mortem is pending, or any other death through the emergency override (a clinical reason and a second doctor),
/// closes only when a second doctor approves. An abscondence closes only when a second person approves. A medico-legal
/// case that ends in a death or an abscondence needs the police told first (or the MLC register's intimation).
/// </summary>
public sealed class EmergencyDepartureTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 21, 4, 30, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Declared = Now.AddMinutes(-10);

    /// <summary>The version of the case (<see cref="Triaged"/>) the closing was asked for.</summary>
    private const uint AskedVersion = 7;

    private static readonly ErApproval SecondDoctor = new(Guid.NewGuid(), Guid.NewGuid(), "Dr. Iyer", AskedVersion);
    private static readonly ErPoliceIntimation Told = new(" Adyar ", Now.AddMinutes(-5), " Dr. Rao, by phone, to HC 1234 Ravi ", " GD 45/2026 ");

    [Fact]
    public void A_road_accident_victim_brought_in_dead_is_not_closed_as_died_on_one_users_notes()
    {
        var c = new EmergencyCase { ArrivedAt = Now.AddMinutes(-20) };

        var closed = c.Dispose(EmergencyDisposition.Died, "Brought in dead after a road accident; declared 10:00", null, "Dr. Rao", Now);

        closed.IsSuccess.ShouldBeFalse("a death needs its certificate, or a second doctor's approval");
        closed.Error!.Code.ShouldBe("er.death_certificate_required");
        c.IsOpen.ShouldBeTrue();
        (c.Disposition, c.DisposedAt).ShouldBe((null, null));
    }

    [Fact]
    public void An_absconded_patient_is_not_closed_on_one_users_notes()
    {
        var c = new EmergencyCase { ArrivedAt = Now.AddMinutes(-90) };

        var closed = c.Dispose(EmergencyDisposition.Absconded, "Not in the department at 10:00; security searched the grounds", null, "Dr. Rao", Now);

        closed.IsSuccess.ShouldBeFalse("a second person approves closing a case as absconded");
        closed.Error!.Code.ShouldBe("er.approval_required");
        c.IsOpen.ShouldBeTrue();
    }

    [Fact]
    public void A_death_closes_at_once_only_with_a_certificate_a_second_doctor_confirmed()
    {
        ErDeath.Check(null, medicoLegal: false, pendingPostMortem: false, overrideReason: null).Error!.Code.ShouldBe("er.death_certificate_required");

        var waiting = ErDeath.Check(Certificate(confirmed: false, waitingSince: Now.AddMinutes(-3)), false, false, null).Error!;
        (waiting.Code, waiting.Type).ShouldBe(("er.death_certificate_unconfirmed", ErrorType.BusinessRule));
        waiting.Message.ShouldContain("NHD2600042");
        waiting.Message.ShouldContain("asked for and waiting");

        // Not yet confirmed is not settled: the case waits for the confirmation, or closes through the emergency override; the
        // post-mortem path is for a medico-legal death with no certificate at all.
        ErDeath.Check(Certificate(confirmed: false), false, false, "Second doctor off site until morning; family waiting").Value.ShouldBe(ErDeathOutcome.AskOverride);
        ErDeath.Check(Certificate(confirmed: false), false, false, "too short").Error!.Fields!.Keys.ShouldContain("overrideReason");
        ErDeath.Check(Certificate(confirmed: false), true, true, null).Error!.Code.ShouldBe("er.death_certificate_unconfirmed");

        // A certificate made for a stay on the ward is that stay's, not this emergency visit's.
        ErDeath.Check(Certificate(confirmed: true) with { AdmissionId = Guid.NewGuid() }, false, false, null).Error!.Code.ShouldBe("er.death_certificate_other_stay");

        ErDeath.Check(Certificate(confirmed: true), false, false, null).Value.ShouldBe(ErDeathOutcome.Certified);
        ErDeath.Check(Certificate(confirmed: false) with { Reported = true }, false, false, null).Value.ShouldBe(ErDeathOutcome.Certified);
        ErDeath.Check(Certificate(confirmed: false) with { ConfirmationRequired = false }, false, false, null).Value
            .ShouldBe(ErDeathOutcome.Certified, "a facility with one doctor asks for no confirmation");

        // With a confirmed certificate nothing else is asked: neither the post-mortem nor the override applies.
        ErDeath.Check(Certificate(confirmed: true), true, true, "Cause not known; certificate later").Value.ShouldBe(ErDeathOutcome.Certified);
    }

    [Fact]
    public void Without_a_certificate_a_medico_legal_death_pending_post_mortem_or_the_emergency_override_asks_a_second_doctor()
    {
        ErDeath.Check(null, medicoLegal: true, pendingPostMortem: true, null).Value.ShouldBe(ErDeathOutcome.AskPendingPostMortem);
        ErDeath.Check(null, medicoLegal: false, pendingPostMortem: true, null).Error!.Code.ShouldBe("er.postmortem_not_mlc");

        // The override: a clinical reason of at least ten characters.
        ErDeath.Check(null, false, false, "  short  ").Error!.Fields!.Keys.ShouldContain("overrideReason");
        ErDeath.Check(null, false, false, "Cardiac arrest in triage; MCCD by the treating physician tomorrow").Value.ShouldBe(ErDeathOutcome.AskOverride);
        ErDeath.Check(null, true, false, "Inquest waived by the police; family to take the body").Value
            .ShouldBe(ErDeathOutcome.AskOverride, "a medico-legal death whose post-mortem is not pending goes through the override");
    }

    [Fact]
    public void A_death_closed_with_its_certificate_keeps_the_declared_time_and_the_certificate()
    {
        var c = Triaged();

        c.Dispose(EmergencyDisposition.Died, "Asystole after 30 min of CPR; declared 09:50", null, "Dr. Rao", Now, departure: Certified()).IsSuccess.ShouldBeTrue();

        (c.Disposition, c.DisposedAt, c.DiedAt).ShouldBe((EmergencyDisposition.Died, Now, Declared));
        (c.DeathCertificateNumber, c.DeathCertificatePending, c.CertificatePendingPostMortem, c.CertificateOverrideReason).ShouldBe(("NHD2600042", false, false, null));
        (c.DispositionApprovalId, c.PoliceStation).ShouldBe((null, null), "a certified death of a case that is not medico-legal needs neither");
    }

    [Fact]
    public void The_time_of_death_is_declared_and_neither_in_the_future_nor_long_before_the_arrival()
    {
        var c = Triaged();

        Lacks(c, Certified() with { DiedAt = null }).ShouldBe("diedAt");
        Lacks(c, Certified() with { DiedAt = Now.AddMinutes(6) }).ShouldBe("diedAt");
        Lacks(c, Certified() with { DiedAt = c.ArrivedAt.AddDays(-2) }).ShouldBe("diedAt");
        c.Dispose(EmergencyDisposition.Died, "Brought in dead; rigor mortis present", null, "Dr. Rao", Now, departure: Certified() with { DiedAt = c.ArrivedAt.AddHours(-6) })
            .IsSuccess.ShouldBeTrue("a body brought in dead may have died hours before it arrived");
    }

    [Fact]
    public void A_medico_legal_death_pending_post_mortem_closes_only_when_a_second_doctor_approves()
    {
        var c = Triaged();
        var pending = new ErDeparture(Declared, CertificatePendingPostMortem: true, MedicoLegal: true, PoliceIntimation: Told);

        ErDepartureRules.WaitsForSecondPerson(EmergencyDisposition.Died, pending).ShouldBeTrue();
        c.Lacks(EmergencyDisposition.Died, "Brought in after a fall from height; body to the mortuary for post-mortem", null, Now, pending).ShouldBeNull();
        c.Dispose(EmergencyDisposition.Died, "Brought in after a fall from height; body to the mortuary for post-mortem", null, "Dr. Rao", Now, departure: pending)
            .Error!.Code.ShouldBe("er.approval_required");
        c.IsOpen.ShouldBeTrue();

        c.Dispose(EmergencyDisposition.Died, "Brought in after a fall from height; body to the mortuary for post-mortem", null, "Dr. Rao", Now,
            departure: pending with { Approval = SecondDoctor }).IsSuccess.ShouldBeTrue();
        (c.DiedAt, c.DeathCertificateNumber, c.CertificatePendingPostMortem, c.DeathCertificatePending).ShouldBe((Declared, null, true, true));
        (c.DispositionApprovalId, c.DispositionApprovedByUserId, c.DispositionApprovedByName).ShouldBe((SecondDoctor.ApprovalId, SecondDoctor.ApprovedByUserId, "Dr. Iyer"));
        (c.PoliceStation, c.PoliceIntimatedAt, c.PoliceInformedBy, c.PoliceReference).ShouldBe(("Adyar", Told.IntimatedAt, "Dr. Rao, by phone, to HC 1234 Ravi", "GD 45/2026"));
    }

    [Fact]
    public void The_emergency_override_closes_a_death_without_its_certificate_only_with_a_reason_and_a_second_doctor()
    {
        var c = Triaged();
        var overridden = new ErDeparture(Declared, OverrideReason: " Cardiac arrest in triage; MCCD by the treating physician tomorrow ");

        Lacks(c, overridden with { OverrideReason = "too short" }).ShouldBe("overrideReason");
        c.Dispose(EmergencyDisposition.Died, "Collapsed in the waiting area; CPR 40 min; declared 09:50", null, "Dr. Rao", Now, departure: overridden)
            .Error!.Code.ShouldBe("er.approval_required");

        c.Dispose(EmergencyDisposition.Died, "Collapsed in the waiting area; CPR 40 min; declared 09:50", null, "Dr. Rao", Now,
            departure: overridden with { Approval = SecondDoctor }).IsSuccess.ShouldBeTrue();
        (c.DeathCertificatePending, c.CertificatePendingPostMortem, c.CertificateOverrideReason)
            .ShouldBe((true, false, "Cardiac arrest in triage; MCCD by the treating physician tomorrow"));
        c.DispositionApprovedByName.ShouldBe("Dr. Iyer");
    }

    [Fact]
    public void An_abscondence_closes_only_after_a_second_person_approves()
    {
        var c = Triaged();

        ErDepartureRules.WaitsForSecondPerson(EmergencyDisposition.Absconded, null).ShouldBeTrue();
        ErDepartureRules.WaitsForSecondPerson(EmergencyDisposition.Died, Certified()).ShouldBeFalse();
        ErDepartureRules.WaitsForSecondPerson(EmergencyDisposition.Discharged, null).ShouldBeFalse();
        c.Dispose(EmergencyDisposition.Absconded, null, null, "Dr. Rao", Now, departure: new ErDeparture(Approval: SecondDoctor)).Error!.Fields!.Keys.ShouldContain("notes");
        c.Dispose(EmergencyDisposition.Absconded, "Last seen 09:40 in bay A2; security searched", null, "Dr. Rao", Now, departure: new ErDeparture())
            .Error!.Code.ShouldBe("er.approval_required");

        c.Dispose(EmergencyDisposition.Absconded, "Last seen 09:40 in bay A2; security searched", null, "Dr. Rao", Now, departure: new ErDeparture(Approval: SecondDoctor))
            .IsSuccess.ShouldBeTrue();
        (c.Disposition, c.DispositionApprovedByName, c.DiedAt, c.DeathCertificatePending).ShouldBe((EmergencyDisposition.Absconded, "Dr. Iyer", null, false));
    }

    [Fact]
    public void A_medico_legal_death_or_abscondence_needs_the_police_told_first_or_the_mlc_registers_intimation()
    {
        // A certified medico-legal death: the police intimation is still needed.
        var dead = Triaged();
        var certified = Certified() with { MedicoLegal = true };
        dead.Dispose(EmergencyDisposition.Died, "Road accident; declared 09:50", null, "Dr. Rao", Now, departure: certified).Error!.Code.ShouldBe("er.police_intimation_required");
        Lacks(dead, certified with { PoliceIntimation = Told with { PoliceStation = " " } }).ShouldBe("policeIntimation.policeStation");
        Lacks(dead, certified with { PoliceIntimation = Told with { InformedBy = "" } }).ShouldBe("policeIntimation.informedBy");
        Lacks(dead, certified with { PoliceIntimation = Told with { IntimatedAt = Now.AddMinutes(10) } }).ShouldBe("policeIntimation.intimatedAt");

        // The MLC register already records the police intimation: it stands for this one, and nothing is copied.
        dead.Dispose(EmergencyDisposition.Died, "Road accident; declared 09:50", null, "Dr. Rao", Now, departure: certified with { IntimatedInMlcRegister = true })
            .IsSuccess.ShouldBeTrue();
        dead.PoliceStation.ShouldBeNull();

        // One recorded with the closing (asked for before the register had its own) is checked and kept all the same.
        var toldOfTheDeath = Triaged();
        var both = certified with { IntimatedInMlcRegister = true, PoliceIntimation = Told };
        Lacks(toldOfTheDeath, both with { PoliceIntimation = Told with { InformedBy = " " } }).ShouldBe("policeIntimation.informedBy");
        toldOfTheDeath.Dispose(EmergencyDisposition.Died, "Road accident; declared 09:50", null, "Dr. Rao", Now, departure: both).IsSuccess.ShouldBeTrue();
        (toldOfTheDeath.PoliceStation, toldOfTheDeath.PoliceInformedBy).ShouldBe(("Adyar", "Dr. Rao, by phone, to HC 1234 Ravi"));

        // A medico-legal abscondence: approved, it still needs the police told; with the intimation, it is kept on the case.
        var gone = Triaged();
        var absconded = new ErDeparture(MedicoLegal: true, Approval: SecondDoctor);
        gone.Dispose(EmergencyDisposition.Absconded, "Left while the police guard was away", null, "Dr. Rao", Now, departure: absconded)
            .Error!.Code.ShouldBe("er.police_intimation_required");
        gone.Dispose(EmergencyDisposition.Absconded, "Left while the police guard was away", null, "Dr. Rao", Now, departure: absconded with { PoliceIntimation = Told })
            .IsSuccess.ShouldBeTrue();
        (gone.PoliceStation, gone.PoliceReference).ShouldBe(("Adyar", "GD 45/2026"));
    }

    [Fact]
    public void An_approval_closes_only_the_case_as_it_was_asked_for()
    {
        // Asked to close as absconded at version 7; the patient came back from the outside pharmacy and was put in bay A2
        // (version 8) before another doctor approved from the inbox: the case stays open, on the board, in its bay.
        var back = Triaged();
        back.Version = AskedVersion + 1;
        var stale = back.Dispose(EmergencyDisposition.Absconded, "Last seen 21:30 in bay A2; security searched", null, "Dr. Rao", Now,
            departure: new ErDeparture(Approval: SecondDoctor)).Error!;
        (stale.Code, stale.Type).ShouldBe(("approval.stale", ErrorType.BusinessRule));
        stale.Message.ShouldContain("If the patient is still gone, ask again");
        (back.IsOpen, back.Disposition, back.DispositionApprovalId).ShouldBe((true, null, null));

        // A death asked for against a case that changed since: the same, and nothing of the death is kept.
        var changed = Triaged();
        changed.Version = AskedVersion + 1;
        var death = new ErDeparture(Declared, OverrideReason: "Cardiac arrest in triage; MCCD by the treating physician tomorrow", Approval: SecondDoctor);
        changed.Dispose(EmergencyDisposition.Died, "Asystole after 30 min of CPR; declared 09:50", null, "Dr. Rao", Now, departure: death)
            .Error!.Message.ShouldContain("Look at the case as it is now");
        (changed.IsOpen, changed.DiedAt, changed.CertificateOverrideReason).ShouldBe((true, null, null));

        // An approval that names no version closes nothing; one given for the case as it is closes it.
        Triaged().StaleApproval(SecondDoctor with { AskedVersion = null }, EmergencyDisposition.Absconded)!.Code.ShouldBe("approval.stale");
        Triaged().StaleApproval(SecondDoctor, EmergencyDisposition.Absconded).ShouldBeNull();
        Triaged().Dispose(EmergencyDisposition.Died, "Asystole after 30 min of CPR; declared 09:50", null, "Dr. Rao", Now, departure: death).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void An_abscondence_is_stale_when_the_patient_was_seen_after_it_was_asked_for_and_nothing_else_is()
    {
        var asked = Now;

        // Vitals, an order, a note or a triage after the ask (the latest of them is given): the patient did not leave.
        EmergencyCase.SeenSinceAsked(EmergencyDisposition.Absconded, asked, asked.AddMinutes(20))!.Code.ShouldBe("approval.stale");
        EmergencyCase.SeenSinceAsked(EmergencyDisposition.Absconded, asked, asked.AddTicks(1))!.Code.ShouldBe("approval.stale");

        // Nobody saw the patient since, or the latest entry is no later than the ask.
        EmergencyCase.SeenSinceAsked(EmergencyDisposition.Absconded, asked, null).ShouldBeNull();
        EmergencyCase.SeenSinceAsked(EmergencyDisposition.Absconded, asked, asked).ShouldBeNull();
        EmergencyCase.SeenSinceAsked(EmergencyDisposition.Absconded, asked, asked.AddMinutes(-5)).ShouldBeNull();

        // A death is decided on the certificate, not on whether the body was examined after the ask.
        EmergencyCase.SeenSinceAsked(EmergencyDisposition.Died, asked, asked.AddMinutes(20)).ShouldBeNull();
    }

    [Fact]
    public void The_police_are_told_after_the_patient_arrived_and_not_in_the_future()
    {
        var c = Triaged();
        var certified = Certified() with { MedicoLegal = true };

        Lacks(c, certified with { PoliceIntimation = Told with { IntimatedAt = c.ArrivedAt.AddYears(-3) } })
            .ShouldBe("policeIntimation.intimatedAt", "an intimation years old is another case's");
        Lacks(c, certified with { PoliceIntimation = Told with { IntimatedAt = c.ArrivedAt.AddMinutes(-6) } }).ShouldBe("policeIntimation.intimatedAt");
        Lacks(c, certified with { PoliceIntimation = Told with { IntimatedAt = Now.AddMinutes(6) } }).ShouldBe("policeIntimation.intimatedAt");
        c.Lacks(EmergencyDisposition.Died, "Road accident; declared 09:50", null, Now, certified with { PoliceIntimation = Told with { IntimatedAt = c.ArrivedAt.AddMinutes(-5) } })
            .ShouldBeNull("a time typed to the minute may fall a little before the arrival, as the MLC register's intimation");

        // An abscondence's intimation, the same; the doctor is told when the patient arrived.
        var before = c.Lacks(EmergencyDisposition.Absconded, "Left while the police guard was away", null, Now,
            new ErDeparture(MedicoLegal: true, PoliceIntimation: Told with { IntimatedAt = c.ArrivedAt.AddHours(-2) }))!;
        before.Fields!.Keys.Single().ShouldBe("policeIntimation.intimatedAt");
        before.Message.ShouldContain("after they arrived (21 Nov 2026, 9:20 am)");
    }

    [Fact]
    public void With_a_certificate_the_time_of_death_declared_agrees_with_the_certificates_within_ten_minutes()
    {
        var certificate = Certificate(confirmed: true);

        ErDeath.Check(certificate, false, false, null, declaredDiedAt: Declared.AddMinutes(10)).Value.ShouldBe(ErDeathOutcome.Certified);
        ErDeath.Check(certificate, false, false, null, declaredDiedAt: Declared.AddMinutes(-10)).Value.ShouldBe(ErDeathOutcome.Certified);
        var disagrees = ErDeath.Check(certificate, false, false, null, declaredDiedAt: Declared.AddMinutes(11)).Error!;
        disagrees.Fields!.Keys.Single().ShouldBe("diedAt");
        disagrees.Message.ShouldContain("declared, 21 Nov 2026, 10:01 am,");
        disagrees.Message.ShouldContain("death certificate NHD2600042, 21 Nov 2026, 9:50 am");

        // The same for a certificate not yet confirmed that the emergency override closes without; a certificate naming a
        // ward stay is said first, as no time makes it this visit's.
        ErDeath.Check(Certificate(confirmed: false), false, false, "Second doctor off site until morning; family waiting", Declared.AddHours(-3))
            .Error!.Fields!.Keys.Single().ShouldBe("diedAt");
        ErDeath.Check(Certificate(confirmed: true) with { AdmissionId = Guid.NewGuid() }, false, false, null, Declared.AddHours(-3))
            .Error!.Code.ShouldBe("er.death_certificate_other_stay");

        // Without a declared time (the certificate as the open case shows it), or without a certificate, there is nothing to agree with.
        ErDeath.Check(certificate, false, false, null).Value.ShouldBe(ErDeathOutcome.Certified);
        ErDeath.Check(null, medicoLegal: true, pendingPostMortem: true, null, Declared.AddHours(-3)).Value.ShouldBe(ErDeathOutcome.AskPendingPostMortem);
        ErDeath.Disagrees(Declared.AddMinutes(3), certificate).ShouldBeNull();
    }

    [Fact]
    public void The_request_carries_the_time_of_death_and_keeps_the_post_mortem_and_the_override_to_a_death()
    {
        var died = new DispositionRequest(EmergencyDisposition.Died, "Declared dead at 09:50", null, 3, DiedAt: Declared);

        Valid(died).ShouldBeTrue();
        Valid(died with { DiedAt = null }).ShouldBeFalse("a death is closed with its declared time");
        Valid(died with { OverrideReason = "Too short" }).ShouldBeFalse("the override's reason is at least ten characters");
        Valid(died with { OverrideReason = "Cardiac arrest in triage; MCCD tomorrow" }).ShouldBeTrue();
        Valid(died with { OverrideReason = "Cardiac arrest in triage; MCCD tomorrow", CertificatePendingPostMortem = true })
            .ShouldBeFalse("a death pending the post-mortem needs no override");
        Valid(died with { PoliceIntimation = Told }).ShouldBeTrue();
        Valid(died with { PoliceIntimation = Told with { PoliceStation = "" } }).ShouldBeFalse();
        Valid(died with { PoliceIntimation = Told with { InformedBy = " " } }).ShouldBeFalse();

        var absconded = new DispositionRequest(EmergencyDisposition.Absconded, "Last seen 09:40", null, 3);
        Valid(absconded).ShouldBeTrue();
        Valid(absconded with { CertificatePendingPostMortem = true }).ShouldBeFalse("only a death waits for the post-mortem");
        Valid(absconded with { OverrideReason = "Cardiac arrest in triage; MCCD tomorrow" }).ShouldBeFalse("the override is a death's");
    }

    [Fact]
    public void What_any_closing_needs_is_said_before_what_a_death_or_an_abscondence_rests_on()
    {
        var c = Triaged();

        // The notes first: the doctor is not sent to find a certificate for a request that would still be refused.
        c.ClosingLacks(EmergencyDisposition.Died, " ", null)!.Fields!.Keys.ShouldContain("notes");
        c.Lacks(EmergencyDisposition.Died, null, null, Now)!.Fields!.Keys.ShouldContain("notes");
        c.ClosingLacks(EmergencyDisposition.Absconded, null, null)!.Fields!.Keys.ShouldContain("notes");
        c.ClosingLacks(EmergencyDisposition.Died, "Declared dead at 09:50", null).ShouldBeNull("the certificate is looked at afterwards (ErDeath)");

        // A case closed meanwhile says so, whatever the closing asked for would rest on.
        c.Dispose(EmergencyDisposition.Discharged, "Sutured; review in five days", null, "Dr. Rao", Now).IsSuccess.ShouldBeTrue();
        c.ClosingLacks(EmergencyDisposition.Died, "Declared dead at 09:50", null)!.Code.ShouldBe("er.closed");
        c.ClosingLacks(EmergencyDisposition.Absconded, "Last seen 09:40 in bay A2", null)!.Code.ShouldBe("er.closed");
    }

    [Fact]
    public void Other_dispositions_are_unchanged_and_ask_for_nothing_new()
    {
        var c = Triaged();

        c.Lacks(EmergencyDisposition.Discharged, null, null, Now).ShouldBeNull();
        c.Dispose(EmergencyDisposition.Discharged, "Sutured; review in five days", null, "Dr. Rao", Now).IsSuccess.ShouldBeTrue();
        (c.DiedAt, c.DispositionApprovalId, c.DeathCertificatePending).ShouldBe((null, null, false));
        c.Lacks(EmergencyDisposition.Died, "Too late", null, Now, Certified())!.Code.ShouldBe("er.closed");
    }

    private static EmergencyCase Triaged()
    {
        var c = new EmergencyCase { ArrivedAt = Now.AddMinutes(-40), Version = AskedVersion };
        var triage = EsiTriage.Assess(c.Id, "Road traffic accident", new EsiAnswers(true, false, false, false, 2), new TriageVitals(null, null, null, null, null, null, 3, null),
            40 * 365, null, null, "Sr. Asha", Now.AddMinutes(-38)).Value;
        c.Triage(triage, ArrivalMode.GovernmentAmbulance).IsSuccess.ShouldBeTrue();
        return c;
    }

    private static ErDeparture Certified() => new(Declared, new ErDeathCertificate(Guid.NewGuid(), "NHD2600042"));

    private static bool Valid(DispositionRequest request) => new DispositionRequestValidator().Validate(request).IsValid;

    /// <summary>The field the case's disposition as died refuses with <paramref name="departure"/>.</summary>
    private static string? Lacks(EmergencyCase c, ErDeparture departure) =>
        c.Lacks(EmergencyDisposition.Died, "Declared dead in the department", null, Now, departure)?.Fields?.Keys.Single();

    private static DeathCertificateStanding Certificate(bool confirmed, DateTimeOffset? waitingSince = null) => new(
        Guid.NewGuid(), "NHD2600042", null, Declared, false, "Dr. Rao", ConfirmationRequired: true, confirmed ? "Dr. Iyer" : null, confirmed ? Now.AddMinutes(-1) : null,
        waitingSince, Reported: false);
}
