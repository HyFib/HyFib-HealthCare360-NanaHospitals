using HyFib.HealthCare360.Modules.SpecialtyCare;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Physiotherapy;
using HyFib.HealthCare360.Modules.SpecialtyCare.Features.Physio;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Acting on a restricted (VIP) patient's physiotherapy referral opens their record, as opening it does (EHR-07): recording an
/// assessment, saving the plan, booking the sessions, and cancelling or completing the referral are refused to a user who may
/// not open the record, and nothing of the patient's changes; a break-the-glass grant, or the restricted-read permission, lets
/// them through. Opening the referral already checked; these five did not when the check reached main
/// (PatientAccessGuardTests, the baseline).
/// </summary>
public sealed class PhysioActionsOnRestrictedRecordTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> Actions => ["assessment", "cancel", "complete", "plan", "schedule"];

    [Theory]
    [MemberData(nameof(Actions))]
    public async Task Is_refused_to_a_user_who_may_not_open_the_record_until_the_glass_is_broken_and_allowed_to_one_who_may(string action)
    {
        // Refused, with nothing of the patient's changed; let through once the user breaks the glass.
        var record = await RestrictedRecordAsync(action);
        var user = await RestrictedRecordActors.WhoMayNotOpenAsync(server, "physio " + action, Permission(action));
        var before = await RestrictedRecordActors.FootprintAsync(server, record.PatientId);

        await RestrictedRecordActors.ShouldBeRefusedAsync(user, Method(action), Path(action, record), Body(action, record));
        (await RestrictedRecordActors.FootprintAsync(server, record.PatientId)).ShouldBe(before, $"a refused {action} changes nothing of the patient's");

        await RestrictedRecordActors.BreakGlassAsync(user, record.PatientId);
        await SendAsync(user, action, record);
        await ShouldBeDoneAsync(action, record);

        // One who may open restricted records (patients.restricted.read) is let through at once.
        var another = await RestrictedRecordAsync(action);
        var mayOpen = await RestrictedRecordActors.WhoMayOpenAsync(server, "physio " + action, Permission(action));
        await SendAsync(mayOpen, action, another);
        await ShouldBeDoneAsync(action, another);
    }

    private static async Task SendAsync(ApiClient user, string action, Record record)
    {
        using var response = await user.SendRawAsync(Method(action), Path(action, record), Body(action, record));
        response.IsSuccessStatusCode.ShouldBeTrue($"{action}: {response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
    }

    private static string Permission(string action) => action is "cancel" ? SpecialtyCarePermissions.PhysioReferrals : SpecialtyCarePermissions.PhysioTreatment;

    private static HttpMethod Method(string action) => action is "plan" ? HttpMethod.Put : HttpMethod.Post;

    private static string Path(string action, Record r) => action switch
    {
        "assessment" => $"/api/v1/physio/referrals/{r.ReferralId}/assessments",
        "cancel" => $"/api/v1/physio/referrals/{r.ReferralId}/cancel",
        "complete" => $"/api/v1/physio/referrals/{r.ReferralId}/complete",
        "plan" => $"/api/v1/physio/referrals/{r.ReferralId}/plan",
        "schedule" => $"/api/v1/physio/referrals/{r.ReferralId}/sessions",
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };

    private static object Body(string action, Record r) => action switch
    {
        "assessment" => Assessment(),
        "cancel" => new PhysioReasonRequest("The patient chose to be treated elsewhere"),
        "complete" => new PhysioReasonRequest("Full range of movement regained"),
        "plan" => Plan(),
        "schedule" => new SchedulePhysioSessionsRequest(FirstAt, 2, null),
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };

    private static DateTimeOffset FirstAt => new(DateTime.UtcNow.Date.AddDays(2).AddHours(4), TimeSpan.Zero);

    private static RecordPhysioAssessmentRequest Assessment() => new(
        PhysioAssessmentType.Initial, "Pain and stiffness of the right shoulder for three months", 6, "Right shoulder", null, null, "Cannot reach overhead", null, null);

    private static SaveTreatmentPlanRequest Plan() => new(
        [PhysioModality.IFT, PhysioModality.Exercises], "Pendulum and wall-climbing exercises", 4, 3, 30, DateOnly.FromDateTime(DateTime.UtcNow), null,
        "Reach overhead without pain", null);

    private async Task ShouldBeDoneAsync(string action, Record r)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var referrals = db.Set<PhysioReferral>().IgnoreQueryFilters().AsNoTracking();
        var sessions = db.Set<PhysioSession>().IgnoreQueryFilters().AsNoTracking();
        switch (action)
        {
            case "assessment":
                (await db.Set<PhysioAssessment>().IgnoreQueryFilters().CountAsync(a => a.ReferralId == r.ReferralId, Ct)).ShouldBe(1);
                break;
            case "cancel":
                (await referrals.SingleAsync(x => x.Id == r.ReferralId, Ct)).Status.ShouldBe(PhysioReferralStatus.Cancelled);
                break;
            case "complete":
                (await referrals.SingleAsync(x => x.Id == r.ReferralId, Ct)).Status.ShouldBe(PhysioReferralStatus.Completed);
                break;
            case "plan":
                (await db.Set<TreatmentPlan>().IgnoreQueryFilters().AsNoTracking().SingleAsync(p => p.ReferralId == r.ReferralId, Ct)).SessionsPlanned.ShouldBe(4);
                break;
            case "schedule":
                (await sessions.CountAsync(s => s.ReferralId == r.ReferralId, Ct)).ShouldBe(2);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(action), action, null);
        }
    }

    /// <summary>
    /// A patient whose physiotherapy has got as far as the action needs (a referral, assessed, planned), made through the API by
    /// a doctor and a physiotherapist while the patient is not restricted, and then made restricted (VIP).
    /// </summary>
    private async Task<Record> RestrictedRecordAsync(string action)
    {
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var referral = await doctor.PostAsync<Created>("/api/v1/physio/referrals", new CreatePhysioReferralRequest(
            patient.Id, null, null, null, OrderPriority.Routine, "Frozen shoulder after the operation", 6));
        var path = $"/api/v1/physio/referrals/{referral.Id}";
        if (action is not ("assessment" or "cancel"))
        {
            await (await PhysioAsync()).PostAsync($"{path}/assessments", Assessment());
        }

        if (action == "schedule")
        {
            await (await PhysioAsync()).PutAsync($"{path}/plan", Plan());
        }

        await RestrictedRecords.MakeVipAsync(server, patient.Id);
        return new Record(patient.Id, referral.Id);
    }

    // The physiotherapist who assesses and plans the test's two records: one account for both, made only where the action
    // needs one.
    private Task<ApiClient>? _physio;

    private Task<ApiClient> PhysioAsync() => _physio ??= server.CreateStaffAccountAsync("it-pt-" + Guid.NewGuid().ToString("N")[..8], SystemRoles.Physiotherapist);

    private sealed record Record(Guid PatientId, Guid ReferralId);

    private sealed record Created(Guid Id);
}
