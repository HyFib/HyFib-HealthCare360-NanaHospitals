using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Dialysis;
using HyFib.HealthCare360.Modules.SpecialtyCare.Services;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A patient holds one dialysis session a shift (<c>ux_dialysis_sessions_patient_slot</c>). When a merge would give the record
/// kept two in one shift (review platform-integrity-2), the booked one gives way: the duplicate's booking to the record
/// kept's session, as before, and the record kept's booking to the duplicate's session that took place, cancelled as a
/// duplicate booking. Where both took place, one was recorded under the wrong record, which the merge cannot settle: it waits
/// (<see cref="PatientRegistrationService.MergeClashesCode"/>), naming both sessions, with nothing moved, and the same request
/// is approved once that is put right. AuditedChangeTests covers the first two of these on held sessions; this, a booking
/// beside them that stays, what the audit names, and the request approved once the clash is put right.
/// </summary>
public sealed class DialysisMergeTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_session_that_took_place_under_the_duplicate_stands_and_the_record_kepts_booking_in_its_shift_is_cancelled()
    {
        var (facility, duplicate, kept) = await PatientsAsync();
        var day = Day();
        var dialysed = Session(facility, duplicate, day, DialysisSessionStatus.Completed);
        var keptBooking = Session(facility, kept, day, DialysisSessionStatus.Scheduled);
        var duplicateBooking = Session(facility, duplicate, day.AddDays(2), DialysisSessionStatus.Scheduled);
        var keptLaterBooking = Session(facility, kept, day.AddDays(2), DialysisSessionStatus.Scheduled);
        await AddAsync(dialysed, keptBooking, duplicateBooking, keptLaterBooking);

        await MakerChecker.MergeAsync(await MrdAsync(), await VerifierAsync(), duplicate, kept, "Registered twice");

        // The session that took place stands, now the record kept's; the record kept's booking in its shift is cancelled,
        // with the reason. Where both were only booked, the duplicate's booking gives way, as before.
        var sessions = await SessionsAsync(dialysed.Id, keptBooking.Id, duplicateBooking.Id, keptLaterBooking.Id);
        (sessions[dialysed.Id].PatientId, sessions[dialysed.Id].Status).ShouldBe((kept, DialysisSessionStatus.Completed));
        (sessions[keptBooking.Id].Status, sessions[keptBooking.Id].CancelReason)
            .ShouldBe((DialysisSessionStatus.Cancelled, PatientMergeHandler.DuplicateBookingReason));
        (sessions[duplicateBooking.Id].PatientId, sessions[duplicateBooking.Id].Status, sessions[duplicateBooking.Id].CancelReason)
            .ShouldBe((kept, DialysisSessionStatus.Cancelled, PatientMergeHandler.DuplicateBookingReason));
        sessions[keptLaterBooking.Id].Status.ShouldBe(DialysisSessionStatus.Scheduled);

        // The audit entry names each cancelled booking: what an unmerge would put back.
        var details = await MovedAsync(duplicate);
        Ids(details["dialysisSessionsCancelled"]!).ShouldBe([duplicateBooking.Id, keptBooking.Id], ignoreOrder: true);
    }

    [Fact]
    public async Task Where_both_records_were_dialysed_in_one_shift_the_merge_waits_naming_both_sessions_until_one_is_put_right()
    {
        var (facility, duplicate, kept) = await PatientsAsync();
        var day = Day();
        var underDuplicate = Session(facility, duplicate, day, DialysisSessionStatus.Completed);
        var underKept = Session(facility, kept, day, DialysisSessionStatus.InProgress);
        await AddAsync(underDuplicate, underKept);

        var mrd = await MrdAsync();
        var verifier = await VerifierAsync();
        var asked = await mrd.PostAsync<ApprovalRequestDto>($"/api/v1/patients/{duplicate}/merge", new MergePatientRequest(kept, "Registered twice"));
        using (var refused = await verifier.SendRawAsync(HttpMethod.Post, $"/api/v1/approvals/{asked.Id}/approve", new ApproveRequest(null, asked.Version)))
        {
            var body = await refused.Content.ReadAsStringAsync(Ct);
            refused.StatusCode.ShouldBe(HttpStatusCode.Conflict, body);
            var problem = JsonDocument.Parse(body).RootElement;
            problem.GetProperty("code").GetString().ShouldBe(PatientRegistrationService.MergeClashesCode);
            var detail = problem.GetProperty("detail").GetString().ShouldNotBeNull();
            detail.ShouldContain(underDuplicate.SessionNumber);
            detail.ShouldContain(underKept.SessionNumber);
        }

        // Nothing moved, and the request is still there to approve.
        (await mrd.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{asked.Id}")).Status.ShouldBe(ApprovalStatus.Pending);
        (await MergedIntoAsync(duplicate)).ShouldBeNull();
        var before = await SessionsAsync(underDuplicate.Id, underKept.Id);
        (before[underDuplicate.Id].PatientId, before[underDuplicate.Id].Status).ShouldBe((duplicate, DialysisSessionStatus.Completed));
        (before[underKept.Id].PatientId, before[underKept.Id].Status).ShouldBe((kept, DialysisSessionStatus.InProgress));

        // The unit finds the duplicate's entry was made under the wrong record and takes it out (recorded in error): the same
        // request is approved, and the merge is made.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<DialysisSession>().IgnoreQueryFilters()
                .Where(s => s.Id == underDuplicate.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, true), Ct);
        }

        await MakerChecker.ApproveAsync(verifier, asked);
        (await MergedIntoAsync(duplicate)).ShouldBe(kept);
        (await SessionsAsync(underKept.Id))[underKept.Id].Status.ShouldBe(DialysisSessionStatus.InProgress);
    }

    // ------------------------------------------------------------------ steps

    private async Task<(Guid Facility, Guid Duplicate, Guid Kept)> PatientsAsync()
    {
        var desk = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var facility = (await desk.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId!.Value;
        var duplicate = (await FrontOfficeTestKit.RegisterAsync(desk, "Selvi")).Patient.Id;
        var kept = (await FrontOfficeTestKit.RegisterAsync(desk, "Selvi")).Patient.Id;
        return (facility, duplicate, kept);
    }

    /// <summary>A day of its own, far ahead, so no other test's sessions share its shifts.</summary>
    private static DateOnly Day() => DateOnly.FromDateTime(DateTime.UtcNow).AddDays(800 + Random.Shared.Next(2000));

    private static DialysisSession Session(Guid facility, Guid patient, DateOnly day, DialysisSessionStatus status) => new()
    {
        FacilityId = facility,
        SessionNumber = "DM" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant(),
        PatientId = patient,
        ScheduledDate = day,
        Shift = DialysisShift.Morning,
        Status = status,
    };

    private async Task AddAsync(params DialysisSession[] sessions)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        db.AddRange(sessions);
        await db.SaveChangesAsync(Ct);
    }

    private async Task<Dictionary<Guid, DialysisSession>> SessionsAsync(params Guid[] ids)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<DialysisSession>().IgnoreQueryFilters().AsNoTracking()
            .Where(s => ids.Contains(s.Id)).ToDictionaryAsync(s => s.Id, Ct);
    }

    private async Task<Guid?> MergedIntoAsync(Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Modules.Patients.Domain.Patient>().IgnoreQueryFilters()
            .AsNoTracking().Where(p => p.Id == patientId).Select(p => p.MergedIntoPatientId).SingleAsync(Ct);
    }

    private async Task<JsonNode> MovedAsync(Guid duplicate)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var entry = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .Where(a => a.Action == PatientMergeHandler.RecordsMovedAction && a.EntityId == duplicate.ToString()).SingleAsync(Ct);
        return JsonNode.Parse(entry.Details!)!;
    }

    private Task<ApiClient> MrdAsync() => server.SignInAsync(HospitalServer.Users.MrdOfficer);

    private Task<ApiClient> VerifierAsync() => server.SignInAsync(HospitalServer.Users.MrdVerifier);

    private static List<Guid> Ids(JsonNode node) => [.. node.AsArray().Select(n => n!.GetValue<Guid>())];
}
