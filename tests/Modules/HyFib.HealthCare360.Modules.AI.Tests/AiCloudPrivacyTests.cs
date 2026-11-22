using HyFib.HealthCare360.Modules.AI.Features.Assistant;
using HyFib.HealthCare360.Modules.AI.Features.Clinical;
using HyFib.HealthCare360.Modules.AI.Services;
using HyFib.HealthCare360.Modules.AI.Services.Assistant;
using HyFib.HealthCare360.Modules.AI.Services.Clinical;
using HyFib.HealthCare360.Modules.AI.Services.Privacy;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Platform.Integrations;
using Microsoft.AspNetCore.Http.HttpResults;
using NSubstitute;

namespace HyFib.HealthCare360.Modules.AI.Tests;

/// <summary>
/// Where the gateway may send text (SEC-12, the DPDP Act 2023): a cloud model gets nothing without the facility's AI
/// processing agreement, nothing with no patient's record open (patterns cannot find a name) unless the facility turned
/// <c>ai.cloudWithoutPatient</c> on, and nothing in the context of a restricted (VIP) or confidential patient. A local
/// model, one inside the hospital, takes all of it; set up beside a cloud provider, it takes what the cloud may not have.
/// Otherwise the request is refused with the reason and nothing is sent or recorded.
/// </summary>
public sealed class AiCloudPrivacyTests
{
    private const string Typed = "Summarise: Meena Raghavan, 34, HIV positive on TLD, CD4 180";

    private const string Dictation = "Meena Raghavan, 34, mobile 9876543210, HIV positive on TLD, CD4 180. Fever for three days. Impression viral fever.";

    private static readonly Guid PatientId = Guid.Parse("0199a1b2-0000-7000-8000-000000000077");

    private readonly AiHarness _ai = new AiHarness().TurnOn();
    private readonly FakeTextProvider _cloud = new(AiProviders.Anthropic);
    private readonly FakeTextProvider _local = new(AiProviders.OpenAi) { Local = true, TimeLimit = TimeSpan.FromSeconds(240) };
    private readonly IAiQuota _quota = Substitute.For<IAiQuota>();

    public AiCloudPrivacyTests()
    {
        _quota.CheckAsync(Ct).ReturnsForAnyArgs((string?)null);
        _ai.Patient(PatientId, new RedactionContext(["Meena Raghavan"], ["NH26000123"]));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Anthropic chosen, a cloud service, with no local model beside it.</summary>
    private AiTextServiceRouter Router => _ai.Router(_cloud);

    private Task<StructureOutcome> Structure(Guid? patientId, AiTextServiceRouter? router = null) =>
        new ClinicalNoteStructurer(router ?? Router, _ai.Clock).StructureAsync(new StructureNoteRequest(Dictation, "Internal medicine", patientId), Ct);

    private Task<AssistantAnswer> Ask(string text, Guid? patientId, AiTextServiceRouter? router = null) =>
        new AssistantCommandService(router ?? Router, _quota, _ai.Patients, _ai.Clock).ExecuteAsync(new AssistantCommandRequest(text, new AssistantContext("/emr", patientId)), Ct);

    private Task<AiCompletion> FromAnotherModule(AiTextServiceRouter? router = null) =>
        ((IAiTextService)(router ?? Router)).CompleteAsync(AiPrompts.StructureNote(Dictation, null), Ct);

    [Fact]
    public async Task Without_the_processing_agreement_no_text_goes_to_the_cloud_model()
    {
        // The facility has not signed the cloud provider's processing agreement.
        _ai.Setting<bool?>(AiSettingKeys.ProcessingAgreement, null);

        var note = await Structure(PatientId);
        var command = await Ask(Typed, PatientId);
        var platform = await FromAnotherModule();
        var availability = await Router.GetAvailabilityAsync(Ct);

        _cloud.Received.ShouldBeEmpty("the facility has not signed the cloud provider's processing agreement");
        _ai.Recorded.ShouldBeEmpty();
        note.Draft.ShouldBeNull();
        note.Refusal.ShouldBe(AiRefusal.NoProcessingAgreement);
        note.Failure.ShouldNotBeNull().ShouldContain("processing agreement");
        command.Response.ShouldBeNull("the assistant refuses as dictation does: a problem, not an answer");
        command.Missing.ShouldBe(AiRefusal.NoProcessingAgreement);
        platform.Success.ShouldBeFalse();

        // The screens do not offer AI text, as they do not offer dictation without the agreement.
        availability.Enabled.ShouldBeFalse();
        availability.Refusal.ShouldBe(AiRefusal.NoProcessingAgreement);
        availability.Reason.ShouldBe(AiRouting.Reason(AiRefusal.NoProcessingAgreement));
    }

    [Fact]
    public async Task An_agreement_recorded_as_anything_but_true_is_no_agreement()
    {
        _ai.Setting<bool?>(AiSettingKeys.ProcessingAgreement, false);

        (await Structure(PatientId)).Refusal.ShouldBe(AiRefusal.NoProcessingAgreement);
        _cloud.Received.ShouldBeEmpty();
    }

    [Fact]
    public async Task With_no_patient_open_the_assistant_sends_nothing_to_the_cloud_model()
    {
        var response = (await Ask(Typed, patientId: null)).Response.ShouldNotBeNull();

        _cloud.Received.ShouldBeEmpty("with no patient open, names cannot be found by patterns");
        _ai.Recorded.ShouldBeEmpty();
        response.Intent.ShouldBe(AssistantIntents.Unknown);
        response.Source.ShouldBe("rules");
        response.ConfirmationText.ShouldContain("Open the patient");
        response.Parameters["refusal"].ShouldBe("ai.patient_required");
        (await Router.GetAvailabilityAsync(Ct)).Enabled.ShouldBeTrue("with a patient open, AI help works");
    }

    [Fact]
    public async Task With_no_patient_open_a_note_is_not_sent_to_the_cloud_model()
    {
        var note = await Structure(patientId: null);
        var platform = await FromAnotherModule();

        _cloud.Received.ShouldBeEmpty("with no patient open, names cannot be found by patterns");
        note.Draft.ShouldBeNull();
        note.Refusal.ShouldBe(AiRefusal.NoPatient);
        platform.Success.ShouldBeFalse();
        platform.Error.ShouldBe(AiRouting.Reason(AiRefusal.NoPatient));
    }

    [Fact]
    public async Task A_patient_the_directory_does_not_know_counts_as_no_patient()
    {
        // Any id can be sent as the context; only a record found has names to remove.
        var note = await Structure(Guid.Parse("0199a1b2-0000-7000-8000-0000000000ff"));

        note.Refusal.ShouldBe(AiRefusal.NoPatient);
        _cloud.Received.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_facility_can_allow_text_with_no_patient_open_which_is_still_redacted_and_audited()
    {
        _ai.Setting<bool?>(AiSettingKeys.CloudWithoutPatient, true);
        _cloud.Answers("""{"subjective":"Fever.","objective":"","assessment":"Viral fever.","plan":"","suggestedIcd":[],"warnings":[]}""");

        var note = await Structure(patientId: null);

        note.Draft.ShouldNotBeNull();
        var sent = _cloud.Received.ShouldHaveSingleItem().Request.Messages.ShouldHaveSingleItem().Content;
        sent.ShouldNotContain("9876543210", customMessage: "the identifiers patterns find are still removed");
        sent.ShouldContain("[PHONE_1]");
        var usage = _ai.Recorded.ShouldHaveSingleItem();
        (usage.PatientId, usage.Local, usage.WithoutPatient).ShouldBe((null, false, true));
    }

    [Fact]
    public async Task Nothing_about_a_restricted_or_confidential_patient_goes_to_the_cloud_model()
    {
        _ai.Patient(PatientId, new RedactionContext(["Meena Raghavan"], ["NH26000123"]), confidential: true);

        var note = await Structure(PatientId);
        var command = (await Ask(Typed, PatientId)).Response.ShouldNotBeNull();

        _cloud.Received.ShouldBeEmpty();
        _ai.Recorded.ShouldBeEmpty();
        note.Refusal.ShouldBe(AiRefusal.ConfidentialRecord);
        command.Parameters["refusal"].ShouldBe("ai.confidential_record");
        command.ConfirmationText.ShouldNotContain("HIV", customMessage: "the refusal never names the category");
    }

    [Fact]
    public async Task Allowing_text_with_no_patient_open_never_lets_a_confidential_patients_text_through()
    {
        _ai.Setting<bool?>(AiSettingKeys.CloudWithoutPatient, true);
        _ai.Patient(PatientId, new RedactionContext(["Meena Raghavan"], []), confidential: true);

        (await Structure(PatientId)).Refusal.ShouldBe(AiRefusal.ConfidentialRecord);
        _cloud.Received.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true, SensitiveCategory.None)]
    [InlineData(false, SensitiveCategory.Hiv)]
    [InlineData(false, SensitiveCategory.MentalHealth)]
    [InlineData(false, SensitiveCategory.Mtp)]
    [InlineData(false, SensitiveCategory.SexualViolence)]
    [InlineData(true, SensitiveCategory.Hiv | SensitiveCategory.MentalHealth)]
    public void A_vip_record_and_one_in_any_sensitive_category_are_kept_from_cloud_models(bool vip, SensitiveCategory categories)
    {
        PatientDirectory.KeptFromCloud(vip, categories).ShouldBeTrue();
    }

    [Fact]
    public void An_ordinary_record_may_go_to_a_cloud_model()
    {
        PatientDirectory.KeptFromCloud(false, SensitiveCategory.None).ShouldBeFalse();
    }

    [Fact]
    public async Task A_local_model_needs_no_agreement_and_takes_every_request()
    {
        // The OpenAI-compatible server the hospital says runs inside it is the chosen provider.
        _ai.TurnOn(AiProviders.OpenAi);
        _ai.Setting<bool?>(AiSettingKeys.ProcessingAgreement, null);
        var router = _ai.Router(_cloud, _local);
        _ai.Patient(PatientId, new RedactionContext(["Meena Raghavan"], ["NH26000123"]), confidential: true);

        var availability = await router.GetAvailabilityAsync(Ct);
        await Structure(PatientId, _ai.Router(_cloud, _local));
        await Structure(patientId: null, _ai.Router(_cloud, _local));
        await Ask(Typed, patientId: null, _ai.Router(_cloud, _local));
        await FromAnotherModule(_ai.Router(_cloud, _local));

        availability.Enabled.ShouldBeTrue();
        availability.Refusal.ShouldBeNull();
        _cloud.Received.ShouldBeEmpty();
        _local.Received.Count.ShouldBe(4);
        _local.Received[0].Request.Messages.ShouldHaveSingleItem().Content.ShouldNotContain("Meena", customMessage: "the local model is sent redacted text too");
        _ai.Recorded.ShouldAllBe(u => u.Provider == AiProviders.OpenAi && u.Local && !u.WithoutPatient);
    }

    [Fact]
    public async Task Beside_a_cloud_provider_the_local_model_takes_what_the_cloud_may_not_have()
    {
        _ai.Setting<bool?>(AiSettingKeys.ProcessingAgreement, null);

        // No agreement: everything goes to the local model, and AI text is offered.
        var availability = await _ai.Router(_cloud, _local).GetAvailabilityAsync(Ct);
        await Structure(PatientId, _ai.Router(_cloud, _local));

        availability.Enabled.ShouldBeTrue();
        availability.Model.ShouldBe("local-model", "without the agreement every request goes to the local model, so that is the model reported");
        availability.Timeout.ShouldBe(TimeSpan.FromSeconds(240), "a screen waits for the slower of the two models");
        _local.Received.Count.ShouldBe(1);

        // With the agreement: an ordinary patient's note goes to the cloud; no patient, or a confidential one, to the local model.
        _ai.Setting<bool?>(AiSettingKeys.ProcessingAgreement, true);
        await Structure(PatientId, _ai.Router(_cloud, _local));
        await Ask(Typed, patientId: null, _ai.Router(_cloud, _local));
        _ai.Patient(PatientId, new RedactionContext(["Meena Raghavan"], ["NH26000123"]), confidential: true);
        await Structure(PatientId, _ai.Router(_cloud, _local));

        _cloud.Received.Count.ShouldBe(1);
        _local.Received.Count.ShouldBe(3);
        _ai.Recorded.Select(u => (u.Provider, u.Local)).ShouldBe(
        [
            (AiProviders.OpenAi, true), (AiProviders.Anthropic, false), (AiProviders.OpenAi, true), (AiProviders.OpenAi, true),
        ]);
    }

    [Fact]
    public async Task A_local_model_that_is_not_ready_takes_nothing()
    {
        var unready = new FakeTextProvider(AiProviders.OpenAi) { Local = true, Problem = "No model is set for the AI server (setting ai.openai.model)." };
        _ai.Setting<bool?>(AiSettingKeys.ProcessingAgreement, null);

        var note = await Structure(PatientId, _ai.Router(_cloud, unready));

        note.Refusal.ShouldBe(AiRefusal.NoProcessingAgreement);
        unready.Received.ShouldBeEmpty();
        _cloud.Received.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(false, false, true, false, "ai.no_processing_agreement")]
    [InlineData(false, false, false, false, "ai.no_processing_agreement")]
    [InlineData(false, true, false, false, "ai.no_processing_agreement")]
    [InlineData(false, true, true, true, "ai.no_processing_agreement")]
    [InlineData(true, false, false, false, "ai.patient_required")]
    [InlineData(true, false, true, true, "ai.confidential_record")]
    [InlineData(true, true, true, true, "ai.confidential_record")]
    public void A_cloud_model_is_refused_with_the_first_rule_broken_and_the_local_model_takes_it(
        bool agreement, bool withoutPatient, bool patientOpen, bool confidential, string reason)
    {
        var rules = new CloudRules(agreement, withoutPatient);
        var patient = patientOpen ? new AiPatient(RedactionContext.Empty, confidential) : null;

        var refused = AiRouting.Decide(false, rules, patient, localModel: false);
        refused.Destination.ShouldBe(AiDestination.Nowhere);
        AiRouting.Code(refused.Refusal.ShouldNotBeNull()).ShouldBe(reason);
        AiRouting.Decide(false, rules, patient, localModel: true).ShouldBe(new AiRoute(AiDestination.Local));
        AiRouting.Decide(true, rules, patient, localModel: false).ShouldBe(new AiRoute(AiDestination.Chosen), "the local model is chosen");
    }

    [Fact]
    public void Under_the_agreement_a_cloud_model_is_sent_an_ordinary_patients_text_and_with_the_setting_on_text_with_no_patient()
    {
        var ordinary = new AiPatient(RedactionContext.Empty, Confidential: false);

        AiRouting.Decide(false, new CloudRules(true, false), ordinary, localModel: true).ShouldBe(new AiRoute(AiDestination.Chosen));
        AiRouting.Decide(false, new CloudRules(true, true), null, localModel: false).ShouldBe(new AiRoute(AiDestination.Chosen, WithoutPatient: true));
        AiRouting.Decide(false, new CloudRules(true, true), null, localModel: true).ShouldBe(new AiRoute(AiDestination.Local), "names stay in the hospital when they can");
    }

    [Fact]
    public void Ai_text_is_off_for_the_facility_only_with_a_cloud_provider_no_agreement_and_no_local_model()
    {
        AiRouting.ForFacility(false, new CloudRules(false, true), localModel: false).ShouldBe(AiRefusal.NoProcessingAgreement);
        AiRouting.ForFacility(false, new CloudRules(true, false), localModel: false).ShouldBeNull();
        AiRouting.ForFacility(false, new CloudRules(false, false), localModel: true).ShouldBeNull();
        AiRouting.ForFacility(true, new CloudRules(false, false), localModel: false).ShouldBeNull();
    }

    [Fact]
    public void Each_refusal_answers_409_with_its_code_and_reason_and_the_missing_agreement_as_dictation_does()
    {
        foreach (var refusal in Enum.GetValues<AiRefusal>())
        {
            var problem = AiProblems.Refused(refusal).ShouldBeOfType<ProblemHttpResult>();
            problem.StatusCode.ShouldBe(409);
            problem.ProblemDetails.Extensions["code"].ShouldBe(AiRouting.Code(refusal));
            problem.ProblemDetails.Detail.ShouldBe(AiRouting.Reason(refusal));
        }

        var voice = AiProblems.NoProcessingAgreement().ShouldBeOfType<ProblemHttpResult>();
        var text = AiProblems.Refused(AiRefusal.NoProcessingAgreement).ShouldBeOfType<ProblemHttpResult>();
        (text.StatusCode, text.ProblemDetails.Title, text.ProblemDetails.Extensions["code"])
            .ShouldBe((voice.StatusCode, voice.ProblemDetails.Title, voice.ProblemDetails.Extensions["code"]));
    }

    [Fact]
    public void Each_refusal_has_its_own_code_and_says_why()
    {
        Enum.GetValues<AiRefusal>().Select(AiRouting.Code).ShouldBe(["ai.no_processing_agreement", "ai.patient_required", "ai.confidential_record"]);
        Enum.GetValues<AiRefusal>().Select(AiRouting.Reason).ShouldAllBe(reason => reason.EndsWith('.') && reason.Contains("cloud AI service"));
        AiRouting.Reason(AiRefusal.NoPatient).ShouldContain("Open the patient's record");
    }

    [Fact]
    public async Task An_unknown_patient_id_is_not_recorded_as_the_patient_of_a_call_sent_with_no_patient_open()
    {
        _ai.Setting<bool?>(AiSettingKeys.CloudWithoutPatient, true);
        var unknown = Guid.Parse("0199a1b2-0000-7000-8000-0000000000ff");
        _cloud.Answers("""{"subjective":"Fever.","objective":"","assessment":"Viral fever.","plan":"","suggestedIcd":[],"warnings":[]}""");

        await Structure(unknown);

        var usage = _ai.Recorded.ShouldHaveSingleItem();
        (usage.PatientId, usage.WithoutPatient).ShouldBe((null, true), "the audit entry says no patient was open, so it names none");
    }

    [Fact]
    public async Task An_agreement_recorded_for_another_facility_does_not_count()
    {
        var mine = Guid.Parse("0199a1b2-0000-7000-8000-0000000000a1");
        var other = Guid.Parse("0199a1b2-0000-7000-8000-0000000000a2");
        _ai.User.FacilityId.Returns(mine);
        // The real settings reader asks for the user's own facility; only the other facility has recorded the agreement.
        _ai.Settings.GetAsync<bool?>(AiSettingKeys.ProcessingAgreement, Arg.Any<Guid?>(), Arg.Any<CancellationToken>())
            .Returns(call => call.ArgAt<Guid?>(1) == other ? true : null);

        var note = await Structure(PatientId);
        var availability = await Router.GetAvailabilityAsync(Ct);

        note.Refusal.ShouldBe(AiRefusal.NoProcessingAgreement);
        availability.Enabled.ShouldBeFalse();
        _cloud.Received.ShouldBeEmpty();
        await _ai.Settings.Received().GetAsync<bool?>(AiSettingKeys.ProcessingAgreement, mine, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Without_the_agreement_the_status_reports_the_local_model_that_takes_every_request()
    {
        _ai.Setting<bool?>(AiSettingKeys.ProcessingAgreement, null);

        var availability = await _ai.Router(_cloud, _local).GetAvailabilityAsync(Ct);

        (availability.Enabled, availability.Provider, availability.Model).ShouldBe((true, AiProviders.OpenAi, "local-model"));

        // With the agreement an ordinary patient's text goes to the cloud provider chosen, which is what is reported.
        _ai.Setting<bool?>(AiSettingKeys.ProcessingAgreement, true);
        var withAgreement = await _ai.Router(_cloud, _local).GetAvailabilityAsync(Ct);
        (withAgreement.Provider, withAgreement.Model).ShouldBe((AiProviders.Anthropic, "test-model"));
    }

    [Fact]
    public void A_platform_call_has_no_patient_so_the_service_is_enabled_only_while_such_a_call_would_be_sent()
    {
        var service = (IAiTextService)Router;

        // Under the agreement, a cloud model still gets nothing with no patient open unless the facility allows it.
        service.IsEnabled.ShouldBeFalse();

        _ai.Setting<bool?>(AiSettingKeys.CloudWithoutPatient, true);
        ((IAiTextService)_ai.Router(_cloud)).IsEnabled.ShouldBeTrue();

        _ai.Setting<bool?>(AiSettingKeys.CloudWithoutPatient, null);
        ((IAiTextService)_ai.Router(_cloud, _local)).IsEnabled.ShouldBeTrue("a local model takes what the cloud may not have");

        _ai.Setting<bool?>(AiSettingKeys.ProcessingAgreement, null);
        _ai.Setting<bool?>(AiSettingKeys.CloudWithoutPatient, true);
        ((IAiTextService)_ai.Router(_cloud)).IsEnabled.ShouldBeFalse("no agreement, no local model");
    }

    [Fact]
    public void The_speech_service_refusal_for_a_kept_patient_is_409_and_says_to_type_the_note()
    {
        var problem = AiProblems.PatientKeptFromCloud().ShouldBeOfType<ProblemHttpResult>();

        problem.StatusCode.ShouldBe(409);
        problem.ProblemDetails.Extensions["code"].ShouldBe("ai.patient_kept_from_cloud");
        problem.ProblemDetails.Detail.ShouldNotBeNull().ShouldContain("Type the note instead");
        problem.ProblemDetails.Detail.ShouldNotContain("HIV", customMessage: "the refusal never names the category");
    }

    [Fact]
    public void Dictation_follows_the_rule_for_text_unless_the_speech_server_is_inside_the_hospital()
    {
        var ordinary = new AiPatient(RedactionContext.Empty, Confidential: false);
        var kept = new AiPatient(RedactionContext.Empty, Confidential: true);
        var agreed = new CloudRules(true, false);

        AiRouting.DecideSpeech(false, new CloudRules(false, true), ordinary).ShouldBe(AiRefusal.NoProcessingAgreement);
        AiRouting.DecideSpeech(true, new CloudRules(false, true), kept).ShouldBe(AiRefusal.NoProcessingAgreement, "the agreement is needed for every dictation");
        AiRouting.DecideSpeech(false, agreed, ordinary).ShouldBeNull();
        AiRouting.DecideSpeech(false, agreed, kept).ShouldBe(AiRefusal.ConfidentialRecord);
        AiRouting.DecideSpeech(false, new CloudRules(true, true), kept).ShouldBe(AiRefusal.ConfidentialRecord, "ai.cloudWithoutPatient never lets a kept patient through");
        AiRouting.DecideSpeech(false, agreed, null).ShouldBe(AiRefusal.NoPatient);
        AiRouting.DecideSpeech(false, new CloudRules(true, true), null).ShouldBeNull();

        // A speech server inside the hospital takes a kept patient's dictation, and dictation with no patient.
        AiRouting.DecideSpeech(true, agreed, kept).ShouldBeNull();
        AiRouting.DecideSpeech(true, agreed, null).ShouldBeNull();
    }

    [Theory]
    [InlineData("https://stt.lan:8000/v1/audio/transcriptions", true)]
    [InlineData("http://localhost:9000/v1/audio/transcriptions", true)]
    [InlineData("https://10.1.2.3/v1/audio/transcriptions", true)]
    [InlineData("https://whisper/v1/audio/transcriptions", true)]
    [InlineData("https://api.openai.com/v1/audio/transcriptions", false)]
    [InlineData("https://speech.test/v1/audio/transcriptions", false)]
    [InlineData("https://stt.lan.example.com/v1", false)]
    public void A_speech_server_is_local_by_the_rule_for_a_local_text_model(string url, bool local)
    {
        var config = new SpeechConfig(new SpeechSettings { Provider = AiProviders.Whisper, Url = url }, AiEndpoint.TryCreate(url), null, true);

        config.IsLocal.ShouldBe(local);
        new SpeechConfig(new SpeechSettings(), null, null, true).IsLocal.ShouldBeFalse();
    }
}
