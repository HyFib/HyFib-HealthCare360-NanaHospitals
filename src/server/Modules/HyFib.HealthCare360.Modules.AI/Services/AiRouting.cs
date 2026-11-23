namespace HyFib.HealthCare360.Modules.AI.Services;

/// <summary>What the facility allows a cloud model (<see cref="AiSettingsReader.GetCloudRulesAsync"/>).</summary>
/// <param name="ProcessingAgreement">The facility's AI processing agreement is recorded (<c>ai.processingAgreement</c>).</param>
/// <param name="WithoutPatient">
/// Text with no patient's record open may go to the cloud model when no local model is set up (<c>ai.cloudWithoutPatient</c>).
/// </param>
internal sealed record CloudRules(bool ProcessingAgreement, bool WithoutPatient);

/// <summary>
/// Why nothing was sent although AI is on and its provider set up: the text may not go to the cloud model, and no local
/// model (one inside the hospital, <see cref="OpenAiSettings.Local"/>) is set up to take it instead.
/// </summary>
internal enum AiRefusal
{
    /// <summary>The facility has no AI processing agreement recorded (<c>ai.processingAgreement</c>).</summary>
    NoProcessingAgreement,

    /// <summary>No patient's record is open, so names cannot be removed, and <c>ai.cloudWithoutPatient</c> is not on.</summary>
    NoPatient,

    /// <summary>The patient's record is restricted (VIP) or in a sensitive category.</summary>
    ConfidentialRecord,
}

/// <summary>Where one request goes.</summary>
internal enum AiDestination
{
    /// <summary>The provider <c>ai.provider</c> chose.</summary>
    Chosen,

    /// <summary>The local model, instead of the chosen cloud provider.</summary>
    Local,

    /// <summary>Nowhere: the request is refused.</summary>
    Nowhere,
}

/// <summary>Where one request goes, and why not when it goes nowhere.</summary>
/// <param name="WithoutPatient">It goes to the cloud model with no patient open, as <c>ai.cloudWithoutPatient</c> allows; the audit entry says so.</param>
internal sealed record AiRoute(AiDestination Destination, AiRefusal? Refusal = null, bool WithoutPatient = false);

/// <summary>
/// Where the gateway may send a request's text (SEC-12, the DPDP Act 2023), decided before anything is sent:
/// <list type="number">
/// <item>A local model takes everything: text sent to it does not leave the hospital.</item>
/// <item>A cloud model gets text only under the facility's AI processing agreement,</item>
/// <item>only with a patient's record open, since names are removed only for the patient in context and patterns cannot
/// find a name,</item>
/// <item>and never anything in the context of a restricted (VIP) or confidential patient.</item>
/// </list>
/// A request the cloud model may not have goes to the local model when one is set up. Otherwise it goes nowhere, with the
/// first rule it broke, except that a facility may let the cloud model have text with no patient open
/// (<c>ai.cloudWithoutPatient</c>), with only the identifiers patterns find removed.
/// </summary>
internal static class AiRouting
{
    /// <param name="chosenIsLocal">The chosen provider is itself the local model.</param>
    /// <param name="rules">What the facility allows the cloud model.</param>
    /// <param name="patient">The patient in context, or null when no patient's record is open (or none has the id).</param>
    /// <param name="localModel">A local model is set up beside the chosen cloud provider.</param>
    public static AiRoute Decide(bool chosenIsLocal, CloudRules rules, AiPatient? patient, bool localModel)
    {
        if (chosenIsLocal)
        {
            return new AiRoute(AiDestination.Chosen);
        }

        AiRefusal? refusal = !rules.ProcessingAgreement ? AiRefusal.NoProcessingAgreement
            : patient is null ? AiRefusal.NoPatient
            : patient.Confidential ? AiRefusal.ConfidentialRecord
            : null;
        if (refusal is not { } broken)
        {
            return new AiRoute(AiDestination.Chosen);
        }

        if (localModel)
        {
            return new AiRoute(AiDestination.Local);
        }

        return broken == AiRefusal.NoPatient && rules.WithoutPatient
            ? new AiRoute(AiDestination.Chosen, WithoutPatient: true)
            : new AiRoute(AiDestination.Nowhere, broken);
    }

    /// <summary>
    /// Where a recording may go, by the same rules as text: the speech service gets it only under the agreement, and,
    /// unless it runs inside the hospital (<see cref="SpeechConfig.IsLocal"/>), only with a patient's record open (or with
    /// <c>ai.cloudWithoutPatient</c> on) and never for a restricted (VIP) or confidential patient. A local speech service
    /// takes all of them: nothing leaves the hospital. Null when it may be sent.
    /// </summary>
    /// <param name="speechIsLocal">The speech service is at an address inside the hospital.</param>
    /// <param name="rules">What the facility allows a cloud service.</param>
    /// <param name="patient">The patient in context, or null when no patient's record is open (or none has the id).</param>
    public static AiRefusal? DecideSpeech(bool speechIsLocal, CloudRules rules, AiPatient? patient) =>
        !rules.ProcessingAgreement ? AiRefusal.NoProcessingAgreement
        : speechIsLocal ? null
        : patient is null ? (rules.WithoutPatient ? null : AiRefusal.NoPatient)
        : patient.Confidential ? AiRefusal.ConfidentialRecord
        : null;

    /// <summary>
    /// The refusal every request of the facility would get, whatever its patient: a cloud provider chosen, no processing
    /// agreement and no local model. The screens then do not offer AI text, as they do not offer dictation without it.
    /// </summary>
    public static AiRefusal? ForFacility(bool chosenIsLocal, CloudRules rules, bool localModel) =>
        !chosenIsLocal && !rules.ProcessingAgreement && !localModel ? AiRefusal.NoProcessingAgreement : null;

    /// <summary>Why, and what to do, in staff-facing words.</summary>
    public static string Reason(AiRefusal refusal) => refusal switch
    {
        AiRefusal.NoProcessingAgreement =>
            "Text is sent to the cloud AI service only once an administrator records the facility's AI processing agreement (setting ai.processingAgreement).",
        AiRefusal.NoPatient =>
            "Text is sent to the cloud AI service only with a patient's record open, so that the patient's names can be removed first. Open the patient's record, then try again.",
        AiRefusal.ConfidentialRecord =>
            "This patient's record is restricted or confidential, so nothing about the patient is sent to a cloud AI service.",
        _ => throw new ArgumentOutOfRangeException(nameof(refusal), refusal, null),
    };

    /// <summary>The machine-readable code the screens switch on (<see cref="AiProblems.Refused"/>).</summary>
    public static string Code(AiRefusal refusal) => refusal switch
    {
        AiRefusal.NoProcessingAgreement => "ai.no_processing_agreement",
        AiRefusal.NoPatient => "ai.patient_required",
        AiRefusal.ConfidentialRecord => "ai.confidential_record",
        _ => throw new ArgumentOutOfRangeException(nameof(refusal), refusal, null),
    };
}
