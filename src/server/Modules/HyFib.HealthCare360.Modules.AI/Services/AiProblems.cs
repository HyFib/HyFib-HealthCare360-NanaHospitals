namespace HyFib.HealthCare360.Modules.AI.Services;

/// <summary>Problem Details for AI-specific outcomes (with a machine-readable <c>code</c> the UI switches on).</summary>
internal static class AiProblems
{
    private const string NoProcessingAgreementTitle = "No AI processing agreement for this facility";

    /// <summary>503: AI is off or not configured — the UI hides AI actions and falls back to manual entry.</summary>
    public static IResult Disabled(string? reason) =>
        Problem(StatusCodes.Status503ServiceUnavailable, "AI features are not available", reason ?? "AI features are turned off.", "ai.disabled");

    public static IResult SpeechDisabled(string? reason) =>
        Problem(StatusCodes.Status503ServiceUnavailable, "Server speech-to-text is not available",
            reason ?? "Use the Desktop's offline dictation instead.", "ai.speech_disabled");

    public static IResult NoProcessingAgreement() =>
        Problem(StatusCodes.Status409Conflict, NoProcessingAgreementTitle,
            "Dictation is sent to the speech service only once an administrator records the facility's AI processing agreement. Type instead, or use the Desktop's offline dictation.",
            AiRouting.Code(AiRefusal.NoProcessingAgreement));

    /// <summary>
    /// 409: the patient's record is restricted (VIP) or in a sensitive category, so their dictation is not sent to the
    /// speech service. That holds whatever the speech server is, unless its address is one inside the hospital
    /// (<see cref="SpeechConfig.IsLocal"/>), since only then does nothing leave. Nothing was sent. The note is typed instead.
    /// </summary>
    public static IResult PatientKeptFromCloud() =>
        Problem(StatusCodes.Status409Conflict, "Dictation is not sent for this patient",
            "This patient's record is restricted or confidential, so the recording is not sent to the speech service. Type the note instead.",
            PatientKeptFromCloudCode);

    public const string PatientKeptFromCloudCode = "ai.patient_kept_from_cloud";

    /// <summary>
    /// 409: AI is on, but the text may not go to the cloud model and no local model is set up to take it
    /// (<see cref="AiRouting"/>). Nothing was sent. The facility's missing agreement is the same problem as for dictation.
    /// </summary>
    public static IResult Refused(AiRefusal refusal) => Problem(StatusCodes.Status409Conflict, refusal switch
    {
        AiRefusal.NoProcessingAgreement => NoProcessingAgreementTitle,
        AiRefusal.NoPatient => "Open the patient's record first",
        AiRefusal.ConfidentialRecord => "Not sent to a cloud AI service",
        _ => throw new ArgumentOutOfRangeException(nameof(refusal), refusal, null),
    }, AiRouting.Reason(refusal), AiRouting.Code(refusal));

    public static IResult QuotaExceeded(string detail) =>
        Problem(StatusCodes.Status429TooManyRequests, "AI usage limit reached", detail, "ai.quota");

    /// <summary>502: the provider failed or answered with something unusable; nothing was saved.</summary>
    public static IResult ProviderFailed(string? detail) =>
        Problem(StatusCodes.Status502BadGateway, "The AI service did not return a usable answer",
            detail ?? "Please try again, or continue without AI.", "ai.provider_failed");

    private static IResult Problem(int status, string title, string detail, string code) =>
        TypedResults.Problem(detail: detail, statusCode: status, title: title, extensions: new Dictionary<string, object?> { ["code"] = code });
}
