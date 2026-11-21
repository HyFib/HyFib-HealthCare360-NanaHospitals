namespace HyFib.HealthCare360.Modules.Clinical.Domain.Emergency;

public enum ArrivalMode
{
    WalkIn = 0,
    GovernmentAmbulance,
    PrivateAmbulance,
    Police,
    ReferredIn,
}

/// <summary>How a patient leaves the emergency department.</summary>
public enum EmergencyDisposition
{
    Discharged = 0,
    Admitted,
    ReferredOut,

    /// <summary>Left against medical advice.</summary>
    Lama,
    Absconded,
    Died,
}

/// <summary>
/// A patient's stay in the emergency department, opened with their emergency visit: the arrival, each triage, when a
/// doctor first saw them and how they left. The times are the department's measures (door to triage, door to doctor,
/// length of stay).
/// </summary>
public sealed class EmergencyCase : AuditableEntity, IFacilityScoped
{
    public Guid FacilityId { get; set; }
    public Guid PatientId { get; set; }
    public Guid VisitId { get; set; }
    public DateTimeOffset ArrivedAt { get; set; }
    public ArrivalMode ArrivalMode { get; set; }

    /// <summary>The level of the latest triage, 1 (resuscitation) to 5; null until triaged.</summary>
    public int? Level { get; private set; }

    public DateTimeOffset? TriagedAt { get; private set; }
    public DateTimeOffset? DoctorSeenAt { get; private set; }
    public string? DoctorName { get; private set; }
    public EmergencyDisposition? Disposition { get; private set; }
    public DateTimeOffset? DisposedAt { get; private set; }
    public string? DisposedByName { get; private set; }
    public string? DispositionNotes { get; private set; }

    /// <summary>The hospital a referred patient goes to.</summary>
    public string? ReferredTo { get; private set; }

    /// <summary>
    /// A patient who left against medical advice (LAMA): who signed the form, or that nobody would; the doctor who explained
    /// the risks; and the witness, another member of staff who confirmed with their own credentials (maker-checker, slice 8).
    /// </summary>
    public AgainstAdviceSignatory? LamaSignedBy { get; private set; }

    public string? LamaSignatoryName { get; private set; }
    public string? LamaRelationship { get; private set; }
    public Guid? LamaDoctorUserId { get; private set; }
    public string? LamaDoctorName { get; private set; }
    public Guid? LamaWitnessUserId { get; private set; }
    public string? LamaWitnessName { get; private set; }

    /// <summary>The scanned LAMA form, a file of the document store.</summary>
    public Guid? LamaSignedFormFileId { get; private set; }

    /// <summary>A patient who died: the time of death as the doctor declared it (the patient is marked deceased from it).</summary>
    public DateTimeOffset? DiedAt { get; private set; }

    /// <summary>The patient's death certificate (MCCD) the case closed with, confirmed by a second doctor.</summary>
    public Guid? DeathCertificateId { get; private set; }

    public string? DeathCertificateNumber { get; private set; }

    /// <summary>A medico-legal death closed before its certificate, which waits for the post-mortem (a second doctor approved).</summary>
    public bool CertificatePendingPostMortem { get; private set; }

    /// <summary>
    /// A death closed without its certificate through the emergency override: the doctor's clinical reason (a second doctor
    /// approved). The certificate is still to be made.
    /// </summary>
    public string? CertificateOverrideReason { get; private set; }

    /// <summary>
    /// A medico-legal patient who died or absconded: the police told of it, as recorded at the disposition (station, when, who
    /// informed it, the station's reference). Empty when none was recorded and the MLC register's own intimation stood for it.
    /// </summary>
    public string? PoliceStation { get; private set; }

    public DateTimeOffset? PoliceIntimatedAt { get; private set; }
    public string? PoliceInformedBy { get; private set; }
    public string? PoliceReference { get; private set; }

    /// <summary>The second person's approval, for the closings that wait for one (absconded; died without its certificate).</summary>
    public Guid? DispositionApprovalId { get; private set; }

    public Guid? DispositionApprovedByUserId { get; private set; }
    public string? DispositionApprovedByName { get; private set; }

    /// <summary>A death closed without its certificate (pending the post-mortem, or through the emergency override).</summary>
    public bool DeathCertificatePending => Disposition == EmergencyDisposition.Died && DeathCertificateNumber is null;

    /// <summary>The bay the patient is in now, if any (<see cref="ErBay"/>); freed when they move or leave.</summary>
    public Guid? BayId { get; private set; }

    public DateTimeOffset? BayAssignedAt { get; private set; }

    public bool IsOpen => Disposition is null;

    /// <summary>
    /// Puts the patient in <paramref name="bay"/>, or moves them there from the bay they were in. The service checks that no
    /// other open case holds the bay; the database's unique index on an open case's bay is the last word.
    /// </summary>
    public Result PutInBay(ErBay bay, DateTimeOffset now)
    {
        if (!IsOpen)
        {
            return Error.Rule("er.closed", "The patient has left the emergency department.");
        }

        if (!bay.IsActive)
        {
            return Error.Rule("er.bay_inactive", $"Bay {bay.Code} is out of use.");
        }

        if (bay.FacilityId != FacilityId)
        {
            return Error.Field("bayId", "Choose a bay of this emergency department.");
        }

        if (BayId == bay.Id)
        {
            return Result.Success();
        }

        BayId = bay.Id;
        BayAssignedAt = now;
        return Result.Success();
    }

    /// <summary>Frees the patient's bay (they went for a scan, to a chair, or the bay is needed for someone sicker).</summary>
    public Result ReleaseBay()
    {
        if (BayId is null)
        {
            return Error.Rule("er.no_bay", "The patient is not in a bay.");
        }

        BayId = null;
        BayAssignedAt = null;
        return Result.Success();
    }

    public Result Triage(EsiTriage triage, ArrivalMode arrivalMode)
    {
        if (!IsOpen)
        {
            return Error.Rule("er.closed", "The patient has left the emergency department.");
        }

        Level = triage.Level;
        TriagedAt ??= triage.AssessedAt;
        ArrivalMode = arrivalMode;
        return Result.Success();
    }

    /// <summary>The first doctor to see the patient; later doctors do not change the time.</summary>
    public Result SeenBy(string doctorName, DateTimeOffset now)
    {
        if (!IsOpen)
        {
            return Error.Rule("er.closed", "The patient has left the emergency department.");
        }

        if (DoctorSeenAt is null)
        {
            DoctorSeenAt = now;
            DoctorName = doctorName;
        }

        return Result.Success();
    }

    /// <summary>
    /// What closing the case as <paramref name="disposition"/> lacks, checked before anything is asked for or changed: what
    /// any closing needs (<see cref="ClosingLacks"/>), then what a death or an abscondence must say
    /// (<see cref="ErDepartureRules.Lacks"/>). Null when nothing. The second person's approval is not asked for here:
    /// <see cref="Dispose"/> needs it.
    /// </summary>
    public Error? Lacks(EmergencyDisposition disposition, string? notes, string? referredTo, DateTimeOffset now, ErDeparture? departure = null) =>
        ClosingLacks(disposition, notes, referredTo) ?? ErDepartureRules.Lacks(disposition, departure, ArrivedAt, now);

    /// <summary>
    /// What any closing as <paramref name="disposition"/> needs, whatever it rests on: the case still open, triaged (unless
    /// the patient died or absconded), the referral's hospital and the notes. Null when nothing.
    /// </summary>
    public Error? ClosingLacks(EmergencyDisposition disposition, string? notes, string? referredTo)
    {
        if (!IsOpen)
        {
            return Error.Rule("er.closed", "The patient has already left the emergency department.");
        }

        if (Level is null && disposition is not (EmergencyDisposition.Absconded or EmergencyDisposition.Died))
        {
            return Error.Rule("er.not_triaged", "Triage the patient before deciding where they go.");
        }

        if (disposition == EmergencyDisposition.ReferredOut && string.IsNullOrWhiteSpace(referredTo))
        {
            return Error.Field("referredTo", "Name the hospital the patient is referred to.");
        }

        if (disposition is (EmergencyDisposition.Lama or EmergencyDisposition.Absconded or EmergencyDisposition.Died) && string.IsNullOrWhiteSpace(notes))
        {
            return Error.Field("notes", disposition switch
            {
                EmergencyDisposition.Lama => "Note the risks explained and who signed the LAMA form.",
                EmergencyDisposition.Absconded => "Note when the patient was last seen and who was informed.",
                _ => "Note the time and cause of death as declared.",
            });
        }

        return null;
    }

    /// <summary>
    /// Where the patient goes. A patient leaving against medical advice goes with the declaration: who signed, the doctor who
    /// explained the risks and a witness (<paramref name="againstAdvice"/>). A death or an abscondence goes with what it rests
    /// on (<paramref name="departure"/>, wave 3): a death closes at once only with the patient's death certificate a second
    /// doctor confirmed; a death without its certificate, and an abscondence, only with a second person's approval, given
    /// for the case as it is (<see cref="StaleApproval"/>); and a medico-legal case only once the police are told.
    /// </summary>
    public Result Dispose(
        EmergencyDisposition disposition, string? notes, string? referredTo, string byName, DateTimeOffset now, AgainstAdviceRecord? againstAdvice = null,
        ErDeparture? departure = null)
    {
        if (Lacks(disposition, notes, referredTo, now, departure) is { } lacks)
        {
            return lacks;
        }

        if (departure?.Approval is { } approval && StaleApproval(approval, disposition) is { } stale)
        {
            return stale;
        }

        if (disposition == EmergencyDisposition.Lama && againstAdvice is null)
        {
            return Error.Rule("er.lama_witness_required",
                "Record who signed the LAMA form (or that the patient refused to sign), the doctor who explained the risks and a witness who confirms with their own user name and password.");
        }

        if (ErDepartureRules.WaitsForSecondPerson(disposition, departure) && departure?.Approval is null)
        {
            return Error.Rule("er.approval_required", disposition == EmergencyDisposition.Absconded
                ? "A second person approves closing a case as absconded: ask for it, and the patient stays on the board until it is approved."
                : "A death closed without its certificate waits for a second doctor's approval: ask for it, and the patient stays on the board until it is approved.");
        }

        if (disposition == EmergencyDisposition.Lama)
        {
            (LamaSignedBy, LamaSignatoryName, LamaRelationship) = (againstAdvice!.SignedBy, againstAdvice.SignatoryName, againstAdvice.Relationship);
            (LamaDoctorUserId, LamaDoctorName) = (againstAdvice.DoctorUserId, againstAdvice.DoctorName);
            (LamaWitnessUserId, LamaWitnessName, LamaSignedFormFileId) = (againstAdvice.WitnessUserId, againstAdvice.WitnessName, againstAdvice.SignedFormFileId);
        }

        if (disposition is EmergencyDisposition.Died or EmergencyDisposition.Absconded)
        {
            Depart(disposition, departure);
        }

        Disposition = disposition;
        DisposedAt = now;

        // Leaving the department frees the bay for the next patient.
        BayId = null;
        BayAssignedAt = null;
        DisposedByName = byName;
        DispositionNotes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        ReferredTo = disposition == EmergencyDisposition.ReferredOut ? referredTo!.Trim() : null;
        return Result.Success();
    }

    /// <summary>
    /// Whether the second person's <paramref name="approval"/> was given for the case as it is now: one moved to a bay,
    /// triaged again or seen since the closing was asked for is not closed on the strength of it (a patient thought gone
    /// who came back and was put in a bay stays on the board), as every approved change is made only on the version it was
    /// asked for (<c>approval.stale</c>). Null when it was.
    /// </summary>
    public Error? StaleApproval(ErApproval approval, EmergencyDisposition disposition) =>
        approval.AskedVersion == Version
            ? null
            : Error.Rule("approval.stale",
                "The emergency case changed after this was asked for (the patient was moved, triaged again or seen), so nothing was changed. "
                + (disposition == EmergencyDisposition.Absconded ? "If the patient is still gone, ask again." : "Look at the case as it is now, and ask again."));

    /// <summary>
    /// An abscondence approved after the patient was seen again: a vital sign, order, note or triage recorded on the visit
    /// after <paramref name="askedAt"/> (<paramref name="lastSeenAt"/>, the latest of them) means the patient did not leave
    /// as the request said, so nothing is closed. Null when nobody has seen the patient since, or for any other closing.
    /// </summary>
    public static Error? SeenSinceAsked(EmergencyDisposition disposition, DateTimeOffset askedAt, DateTimeOffset? lastSeenAt) =>
        disposition == EmergencyDisposition.Absconded && lastSeenAt is { } seen && seen > askedAt
            ? Error.Rule("approval.stale",
                "The patient was seen again after this was asked for (vital signs, orders, notes or triage recorded since), so nothing was changed. If the patient is still gone, ask again.")
            : null;

    /// <summary>
    /// Keeps what a death or an abscondence closed with: the time of death and the certificate, or that it is pending (the
    /// post-mortem, or the override's reason); the police intimation recorded with it; and who approved.
    /// </summary>
    private void Depart(EmergencyDisposition disposition, ErDeparture? departure)
    {
        if (disposition == EmergencyDisposition.Died && departure is not null)
        {
            DiedAt = departure.DiedAt;
            (DeathCertificateId, DeathCertificateNumber) = (departure.Certificate?.Id, departure.Certificate?.SerialNumber);
            CertificatePendingPostMortem = departure.Certificate is null && departure.CertificatePendingPostMortem;
            CertificateOverrideReason = departure.Certificate is null && !departure.CertificatePendingPostMortem ? departure.OverrideReason?.Trim() : null;
        }

        if (departure is { MedicoLegal: true, PoliceIntimation: { } told })
        {
            var police = told.Cleaned();
            (PoliceStation, PoliceIntimatedAt, PoliceInformedBy, PoliceReference) = (police.PoliceStation, police.IntimatedAt, police.InformedBy, police.Reference);
        }

        if (departure?.Approval is { } approval)
        {
            (DispositionApprovalId, DispositionApprovedByUserId, DispositionApprovedByName) = (approval.ApprovalId, approval.ApprovedByUserId, approval.ApprovedByName);
        }
    }
}

/// <summary>One triage of an emergency patient: the answers, the vitals, the level the algorithm gave and the one assigned.</summary>
public sealed class EsiTriage : AuditableEntity
{
    public Guid CaseId { get; set; }
    public DateTimeOffset AssessedAt { get; set; }
    public string AssessedByName { get; set; } = string.Empty;
    public string ChiefComplaint { get; set; } = string.Empty;
    public bool NeedsLifeSavingIntervention { get; set; }
    public bool HighRiskSituation { get; set; }
    public bool ConfusedLethargicOrDisoriented { get; set; }
    public bool SevereDistress { get; set; }
    public int ExpectedResources { get; set; }
    public int? Pulse { get; set; }
    public int? RespiratoryRate { get; set; }
    public int? SpO2 { get; set; }
    public int? SystolicBp { get; set; }
    public int? DiastolicBp { get; set; }
    public decimal? TemperatureCelsius { get; set; }
    public int? Gcs { get; set; }
    public int? PainScore { get; set; }

    /// <summary>What the algorithm gave.</summary>
    public int ComputedLevel { get; set; }

    /// <summary>The algorithm's reasons, one per line.</summary>
    public string Reasons { get; set; } = string.Empty;

    /// <summary>The level the nurse assigned: the computed one, or another with <see cref="OverrideReason"/>.</summary>
    public int Level { get; set; }

    public string? OverrideReason { get; set; }

    /// <summary>The vitals the triage wrote to the patient's vitals chart.</summary>
    public Guid? VitalSignsId { get; set; }

    /// <summary>Assesses the answers and vitals and assigns the level; a level other than the computed one needs a reason.</summary>
    public static Result<EsiTriage> Assess(
        Guid caseId, string chiefComplaint, EsiAnswers answers, TriageVitals vitals, int? ageInDays, int? assignedLevel, string? overrideReason,
        string byName, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(chiefComplaint))
        {
            return Error.Field("chiefComplaint", "Enter the chief complaint.");
        }

        var assessment = EmergencySeverityIndex.Assess(answers, vitals, ageInDays);
        var level = assignedLevel ?? assessment.Level;
        if (level is < 1 or > 5)
        {
            return Error.Field("level", "The ESI level is 1 to 5.");
        }

        if (level != assessment.Level && string.IsNullOrWhiteSpace(overrideReason))
        {
            return Error.Field("overrideReason", $"The algorithm gives level {assessment.Level}. Say why the patient is level {level}.");
        }

        return new EsiTriage
        {
            CaseId = caseId,
            AssessedAt = now,
            AssessedByName = byName,
            ChiefComplaint = chiefComplaint.Trim(),
            NeedsLifeSavingIntervention = answers.NeedsLifeSavingIntervention,
            HighRiskSituation = answers.HighRiskSituation,
            ConfusedLethargicOrDisoriented = answers.ConfusedLethargicOrDisoriented,
            SevereDistress = answers.SevereDistress,
            ExpectedResources = Math.Clamp(answers.ExpectedResources, 0, 2),
            Pulse = vitals.Pulse,
            RespiratoryRate = vitals.RespiratoryRate,
            SpO2 = vitals.SpO2,
            SystolicBp = vitals.SystolicBp,
            DiastolicBp = vitals.DiastolicBp,
            TemperatureCelsius = vitals.TemperatureCelsius,
            Gcs = vitals.Gcs,
            PainScore = vitals.PainScore,
            ComputedLevel = assessment.Level,
            Reasons = string.Join('\n', assessment.Reasons),
            Level = level,
            OverrideReason = level == assessment.Level ? null : overrideReason!.Trim(),
        };
    }
}
