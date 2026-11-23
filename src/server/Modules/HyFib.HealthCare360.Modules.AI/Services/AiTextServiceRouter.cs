using HyFib.HealthCare360.Modules.AI.Services.Privacy;
using HyFib.HealthCare360.Platform.Integrations;

namespace HyFib.HealthCare360.Modules.AI.Services;

/// <summary>
/// This server's <see cref="IAiTextService"/> and the module's <see cref="IAiGateway"/>: the one way to an AI text
/// provider, so the guards every provider is subject to (SEC-12, ADR-011) sit here, around the provider call, and no
/// provider can skip them:
/// <list type="number">
/// <item>Nothing is sent while AI is off (<c>ai.enabled</c>, off by default) or the chosen provider is not configured.</item>
/// <item>A cloud model gets only what the facility allows it (<see cref="AiRouting"/>): nothing without the facility's AI
/// processing agreement, nothing with no patient's record open unless <c>ai.cloudWithoutPatient</c> is on, and nothing in
/// the context of a restricted (VIP) or confidential patient. Such a request goes to the local model, one inside the
/// hospital, when one is set up, and is otherwise refused with the reason; nothing is sent or recorded then.</item>
/// <item>The provider is handed a <see cref="RedactedAiRequest"/>: identifiers are removed from the system prompt and every
/// message, with those on file for the patient in context.</item>
/// <item>Every call that reached a provider is recorded (usage row and clinical audit entry), whatever happened: an
/// answer, a failure, an unreadable answer, an exception or a caller that gave up.</item>
/// <item>The answer goes only to the feature's reader, which treats it as untrusted input; a clinical answer becomes a
/// draft the clinician must review (<see cref="Clinical.ClinicalNoteStructurer"/>). Nothing is saved or signed here.</item>
/// </list>
/// The provider is chosen by <c>ai.provider</c> (<see cref="AiTextProviderRegistry"/>). Settings are read once per scope
/// (the settings service caches them), so switching AI off takes effect on the next request.
/// </summary>
internal sealed class AiTextServiceRouter(
    AiSettingsReader settings, AiTextProviderRegistry providers, IPatientDirectory patients, IAiUsageRecorder usage, TimeProvider time)
    : IAiTextService, IAiGateway
{
    private Routes? _routes;

    /// <remarks>
    /// The platform contract is synchronous. The first read in a scope blocks on the (memory-cached) settings lookup;
    /// this module's own code uses <see cref="GetAvailabilityAsync"/> instead. Other modules' calls never have a patient
    /// (<see cref="IAiTextService.CompleteAsync"/>), so this is true only while such a call would be sent: not while a
    /// cloud provider would refuse it for want of a patient (and <c>ai.cloudWithoutPatient</c> is off) or of the agreement,
    /// unless a local model takes it.
    /// </remarks>
    public bool IsEnabled => PlatformCallsAllowedAsync(CancellationToken.None).GetAwaiter().GetResult();

    private async Task<bool> PlatformCallsAllowedAsync(CancellationToken cancellationToken)
    {
        if (!(await GetAvailabilityAsync(cancellationToken)).Enabled)
        {
            return false;
        }

        var routes = await RoutesAsync(cancellationToken);
        return AiRouting.Decide(routes.Chosen.Settings.Local, routes.Rules, patient: null, routes.Local is not null).Destination != AiDestination.Nowhere;
    }

    /// <summary>
    /// Whether AI text is offered, and the model requests go to: the chosen provider's, or, while the facility's cloud
    /// provider may be sent nothing (no processing agreement) and a local model is set up, that model's.
    /// </summary>
    public async Task<AiAvailability> GetAvailabilityAsync(CancellationToken cancellationToken)
    {
        var routes = await RoutesAsync(cancellationToken);
        var chosen = routes.Chosen.Settings;
        if (!chosen.IsUsable)
        {
            return new AiAvailability(false, chosen.Provider, null, chosen.Reason, chosen.Timeout);
        }

        // A screen waits for the slower of the two models a request may go to.
        var timeout = routes.Local is { } local && local.Settings.Timeout > chosen.Timeout ? local.Settings.Timeout : chosen.Timeout;
        if (AiRouting.ForFacility(chosen.Local, routes.Rules, routes.Local is not null) is { } refusal)
        {
            return new AiAvailability(false, chosen.Provider, null, AiRouting.Reason(refusal), timeout, refusal);
        }

        // Without the agreement every request goes to the local model, whatever the chosen provider: say so.
        return !chosen.Local && !routes.Rules.ProcessingAgreement && routes.Local is { } instead
            ? new AiAvailability(true, instead.Settings.Provider, instead.Settings.Model, null, timeout)
            : new AiAvailability(true, chosen.Provider, chosen.Model, null, timeout);
    }

    public async Task<AiOutcome<T>> CompleteAsync<T>(AiCall<T> call, CancellationToken cancellationToken)
        where T : class
    {
        var routes = await RoutesAsync(cancellationToken);
        if (routes.Chosen.Provider is null || !routes.Chosen.Settings.IsUsable)
        {
            return new AiOutcome<T>(null, DisabledAiTextService.Refuse(routes.Chosen.Settings.Reason), 0);
        }

        var patient = await patients.InContextAsync(call.PatientId, cancellationToken);
        var route = AiRouting.Decide(routes.Chosen.Settings.Local, routes.Rules, patient, routes.Local is not null);
        if (route.Refusal is { } refusal)
        {
            return new AiOutcome<T>(null, DisabledAiTextService.Refuse(AiRouting.Reason(refusal)), 0, refusal);
        }

        var target = route.Destination == AiDestination.Local ? routes.Local! : routes.Chosen;
        var provider = target.Provider!;
        var current = target.Settings;
        var request = RedactedAiRequest.Redact(call.Request, patient?.Redaction ?? RedactionContext.Empty);
        var started = time.GetTimestamp();
        AiCompletion? completion = null;
        T? value = null;
        try
        {
            completion = await provider.CompleteAsync(request, current, cancellationToken);
            value = completion.Success ? call.Read(completion.Text!, request.Redaction) : null;
            return new AiOutcome<T>(value, completion, request.Redaction.Total);
        }
        finally
        {
            var error = completion is null ? "The call ended before the AI service answered."
                : !completion.Success ? completion.Error
                : value is null ? call.Unreadable
                : null;
            await usage.RecordAsync(new AiUsageRecord(
                call.Request.Purpose,
                current.Provider,
                completion?.Model ?? current.Model,
                completion?.InputTokens ?? 0,
                completion?.OutputTokens ?? 0,
                time.GetElapsedTime(started),
                value is not null,
                error,
                // Only a patient the directory found: any id can be sent as the context.
                patient is null ? null : call.PatientId,
                current.Local,
                route.WithoutPatient), CancellationToken.None);
        }
    }

    /// <summary>
    /// The platform contract, for other modules: the same guards. No patient is known there, so a cloud model gets the
    /// text only while <c>ai.cloudWithoutPatient</c> is on (a local model always may), and the redaction removes the
    /// identifiers it recognises by their form (phone numbers, UHIDs, ABHA and Aadhaar numbers, e-mail addresses).
    /// </summary>
    async Task<AiCompletion> IAiTextService.CompleteAsync(AiRequest request, CancellationToken cancellationToken) =>
        (await CompleteAsync(new AiCall<string>(request, null, (answer, _) => answer, "The answer could not be read."), cancellationToken)).Completion;

    /// <summary>
    /// The chosen provider and, for a cloud one that is ready to use, what the facility allows it and the local model
    /// beside it. Nothing else is read while AI is off or the provider is not set up, so no other key is decrypted.
    /// </summary>
    private async Task<Routes> RoutesAsync(CancellationToken cancellationToken)
    {
        if (_routes is { } known)
        {
            return known;
        }

        var chosen = await providers.SelectAsync(settings, cancellationToken);
        if (chosen.Provider is null || !chosen.Settings.IsUsable || chosen.Settings.Local)
        {
            return _routes = new Routes(chosen, null, new CloudRules(false, false));
        }

        var rules = await settings.GetCloudRulesAsync(cancellationToken);
        return _routes = new Routes(chosen, await providers.SelectLocalAsync(settings, chosen, cancellationToken), rules);
    }

    private sealed record Routes(AiTextSelection Chosen, AiTextSelection? Local, CloudRules Rules);
}
