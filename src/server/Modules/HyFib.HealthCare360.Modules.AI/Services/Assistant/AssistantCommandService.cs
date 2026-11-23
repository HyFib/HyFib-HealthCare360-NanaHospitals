using HyFib.HealthCare360.Modules.AI.Features.Assistant;
using HyFib.HealthCare360.Modules.Patients.Services;

namespace HyFib.HealthCare360.Modules.AI.Services.Assistant;

/// <summary>
/// Voice/typed commands (AIV-01..03): the offline rules answer first; only a command they do not recognise is sent to
/// the AI provider, through the gateway that redacts and records it, when AI is enabled and the user is within quota. A
/// command the cloud model may not have is answered with the reason: without the facility's processing agreement as the
/// problem dictation and note structuring give (<see cref="AssistantAnswer.Missing"/>, 409), and with no patient open or a
/// restricted or confidential patient on screen as the rules' answer, with the reason and a <c>refusal</c> parameter with
/// its code. A spoken UHID is resolved
/// to the patient id so the UI can open the chart directly. The assistant only interprets: every action is executed by the
/// UI after the user confirms, through the normal permission-checked APIs.
/// </summary>
internal sealed class AssistantCommandService(IAiGateway ai, IAiQuota quota, IPatientDirectory patients, TimeProvider time)
{
    public async Task<AssistantAnswer> ExecuteAsync(AssistantCommandRequest request, CancellationToken cancellationToken)
    {
        var today = time.Today();
        var patientId = request.Context?.PatientId;
        var parsed = AssistantIntentParser.Parse(request.Text, patientId, today);
        if (parsed.Intent != AssistantIntents.Unknown)
        {
            return new AssistantAnswer(await CompleteAsync(parsed, "rules", cancellationToken));
        }

        var availability = await ai.GetAvailabilityAsync(cancellationToken);
        if (!availability.Enabled)
        {
            return availability.Refusal is { } refusal ? Refuse(parsed, refusal) : new AssistantAnswer(Respond(parsed, "rules"));
        }

        if (await quota.CheckAsync(cancellationToken) is { } limited)
        {
            return new AssistantAnswer(Respond(parsed with { ConfirmationText = limited }, "rules"));
        }

        var outcome = await ai.CompleteAsync(new AiCall<ParsedIntent>(
            AiPrompts.Command(request.Text.Trim(), request.Context?.Route, patientId is not null, today),
            patientId,
            (answer, redaction) => AssistantAiInterpreter.TryParse(answer, redaction, today, patientId),
            "The answer could not be interpreted."), cancellationToken);

        return outcome.Value is { } interpreted ? new AssistantAnswer(await CompleteAsync(interpreted, "ai", cancellationToken))
            : outcome.Refusal is { } refused ? Refuse(parsed, refused)
            : new AssistantAnswer(Respond(parsed, "rules"));
    }

    /// <summary>
    /// Why the command was not sent. The facility's missing agreement is the problem dictation and note structuring give; any
    /// other refusal is the rules' answer with what to do, and the refusal's code for the screen.
    /// </summary>
    private static AssistantAnswer Refuse(ParsedIntent parsed, AiRefusal refusal) =>
        refusal == AiRefusal.NoProcessingAgreement
            ? new AssistantAnswer(null, refusal)
            : new AssistantAnswer(Respond(parsed with
            {
                ConfirmationText = AiRouting.Reason(refusal),
                Parameters = new Dictionary<string, string>(parsed.Parameters, StringComparer.Ordinal) { ["refusal"] = AiRouting.Code(refusal) },
            }, "rules"));

    private async Task<AssistantCommandResponse> CompleteAsync(ParsedIntent intent, string source, CancellationToken cancellationToken)
    {
        if (intent.Intent == AssistantIntents.OpenPatient && intent.Parameters.TryGetValue("uhid", out var uhid) && !intent.Parameters.ContainsKey("patientId"))
        {
            var found = await patients.FindByUhidAsync(uhid, cancellationToken);
            var parameters = new Dictionary<string, string>(intent.Parameters, StringComparer.Ordinal) { ["patientFound"] = found is null ? "false" : "true" };
            if (found is { } id)
            {
                parameters["patientId"] = id.ToString();
            }

            intent = intent with
            {
                Parameters = parameters,
                ConfirmationText = found is null ? $"No patient was found with UHID {uhid}." : intent.ConfirmationText,
            };
        }

        return Respond(intent, source);
    }

    private static AssistantCommandResponse Respond(ParsedIntent intent, string source) =>
        new(intent.Intent, intent.Parameters, intent.ConfirmationText, intent.RequiresConfirmation, source);
}

/// <summary>The assistant's answer, or the refusal it gives as a problem instead (<see cref="Missing"/>).</summary>
/// <param name="Response">The interpreted command, null when <paramref name="Missing"/> is set.</param>
/// <param name="Missing">Set when the command needed the cloud model and the facility has no AI processing agreement: 409, as for dictation.</param>
internal sealed record AssistantAnswer(AssistantCommandResponse? Response, AiRefusal? Missing = null);
