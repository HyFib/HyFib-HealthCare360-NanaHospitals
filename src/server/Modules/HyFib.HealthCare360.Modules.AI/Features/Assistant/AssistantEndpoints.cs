using HyFib.HealthCare360.Modules.AI.Services;
using HyFib.HealthCare360.Modules.AI.Services.Assistant;

namespace HyFib.HealthCare360.Modules.AI.Features.Assistant;

/// <summary>
/// /api/v1/ai/assistant — voice/typed commands (answered by the offline rules first, AI only as a fallback; a command that
/// needs the cloud model while the facility has no AI processing agreement is refused with 409, as dictation is).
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

    private static async Task<IResult> Command(AssistantCommandRequest request, AssistantCommandService assistant, CancellationToken ct)
    {
        var answer = await assistant.ExecuteAsync(request, ct);
        return answer.Missing is { } refusal ? AiProblems.Refused(refusal) : TypedResults.Ok(answer.Response);
    }
}
