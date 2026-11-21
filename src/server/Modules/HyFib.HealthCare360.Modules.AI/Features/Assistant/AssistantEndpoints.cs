using HyFib.HealthCare360.Modules.AI.Services;
using HyFib.HealthCare360.Modules.AI.Services.Assistant;
using HyFib.HealthCare360.Modules.Patients.Services;

namespace HyFib.HealthCare360.Modules.AI.Features.Assistant;

/// <summary>
/// /api/v1/ai/assistant — voice/typed commands (answered by the offline rules first, AI only as a fallback; a command that
/// needs the cloud model while the facility has no AI processing agreement is refused with 409, as dictation is). The
/// patient the screen sends as its context is taken only when the user may open that patient's chart
/// (<see cref="PatientAccessGuard"/>, as for note structuring and dictation): otherwise 403, or 404 for an id no patient has,
/// before anything about the patient is looked at.
/// </summary>
internal static class AssistantEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/ai/assistant/command", Command)
            .WithoutStoredResponse()
            .WithTags("AI assistant")
            .RequirePermission(AIPermissions.AssistantUse)
            .RequireRateLimiting(AiRateLimits.Policy)
            .WithValidation<AssistantCommandRequest>();
    }

    private static async Task<IResult> Command(AssistantCommandRequest request, AssistantCommandService assistant, PatientAccessGuard guard, CancellationToken ct)
    {
        if (request.Context?.PatientId is { } patientId)
        {
            // The context comes from the client: a patient the user may not open is neither the AI's patient (whose names
            // would be removed from the text, and whose record would let the text go to the cloud model) nor told apart
            // as restricted or confidential by the answer.
            var access = await guard.EnsureCanOpenChartAsync(patientId, ct);
            if (access.IsFailure)
            {
                return access.Error!.ToProblem();
            }
        }

        var answer = await assistant.ExecuteAsync(request, ct);
        return answer.Missing is { } refusal ? AiProblems.Refused(refusal) : TypedResults.Ok(answer.Response);
    }
}
