using System.Globalization;
using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Clinical.Features.Prescriptions;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Features.Mar;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// An order whose frequency names an interval the ward round does not schedule keeps its doses to it (review
/// medication-safety-3; SRS revision 2.5). Its doses are charted only when given, from the extra-dose dialog; a dose that
/// would break the interval is refused, given now or charted for later and recorded as given then, the message saying when
/// the next may go, and two nurses at once are judged one after the other. An interval in days is counted in days in India,
/// so a weekly dose is due on its day, not to the hour. Weekly methotrexate charted every day was the defect.
/// </summary>
public sealed class OrderIntervalDoseTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_weekly_order_gives_no_second_dose_on_seven_days_running_and_says_the_day_the_next_may_go()
    {
        var (nurse, stay, weekly) = await OrderAsync("Weekly");
        var first = await nurse.PostAsync<MarEntryDto>(Mar(stay), Dose(weekly.Id, givenNow: true));
        first.Status.ShouldBe(MarStatus.Given);

        var refused = await RefusalAsync(nurse, Mar(stay), Dose(weekly.Id, givenNow: true));
        refused.Code.ShouldBe(PrnLimits.LongIntervalCode);
        refused.Message.ShouldContain("at most 1 dose on any 7 days running");
        refused.Message.ShouldContain($"the next may be given from {Day(IndiaClock.LocalDate(first.AdministeredAt!.Value).AddDays(7))}");

        // Given at midnight six days ago, the dose still shares seven days running with one today.
        await GivenAtAsync(first.Id, IndiaClock.StartOfDayUtc(Today().AddDays(-6)));
        (await RefusalAsync(nurse, Mar(stay), Dose(weekly.Id, givenNow: true))).Code.ShouldBe(PrnLimits.LongIntervalCode);

        // At a minute to midnight seven days ago, today is its day again, though less than 168 hours have gone by.
        await GivenAtAsync(first.Id, IndiaClock.AtLocal(Today().AddDays(-7), new TimeOnly(23, 59)));
        (await nurse.PostAsync<MarEntryDto>(Mar(stay), Dose(weekly.Id, givenNow: true))).Status.ShouldBe(MarStatus.Given);
        (await GivenAsync(weekly.Id)).ShouldBe(2);
    }

    [Fact]
    public async Task A_dose_charted_for_later_is_refused_when_recorded_as_given_within_the_interval()
    {
        var (nurse, stay, everyTwoDays) = await OrderAsync("Q48H");
        var first = await nurse.PostAsync<MarEntryDto>(Mar(stay), Dose(everyTwoDays.Id, givenNow: true));
        var later = await nurse.PostAsync<MarEntryDto>(Mar(stay), Dose(everyTwoDays.Id, givenNow: false, at: DateTimeOffset.UtcNow.AddHours(1)));
        later.Status.ShouldBe(MarStatus.Due);

        var refused = await RefusalAsync(nurse, Record(later.Id), Given(later.Version));
        refused.Code.ShouldBe(PrnLimits.LongIntervalCode);
        refused.Message.ShouldContain("at least 48 hours go between its doses");

        // Two days and a little more after the first, it goes.
        await GivenAtAsync(first.Id, DateTimeOffset.UtcNow.AddHours(-49));
        (await nurse.PostAsync<MarEntryDto>(Record(later.Id), Given(later.Version))).Status.ShouldBe(MarStatus.Given);
        (await GivenAsync(everyTwoDays.Id)).ShouldBe(2);
    }

    [Fact]
    public async Task Two_nurses_charting_a_weekly_dose_at_the_same_moment_are_judged_one_after_the_other()
    {
        var (nurse, stay, weekly) = await OrderAsync("Once a week");
        var other = await server.SignInAsync(Users.Nurse);

        var sent = await Task.WhenAll(
            nurse.SendRawAsync(HttpMethod.Post, Mar(stay), Dose(weekly.Id, givenNow: true)),
            other.SendRawAsync(HttpMethod.Post, Mar(stay), Dose(weekly.Id, givenNow: true)));
        try
        {
            sent.Count(r => r.IsSuccessStatusCode).ShouldBe(1);
            sent.Single(r => !r.IsSuccessStatusCode).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        }
        finally
        {
            Array.ForEach(sent, r => r.Dispose());
        }

        (await GivenAsync(weekly.Id)).ShouldBe(1);
    }

    // ------------------------------------------------------------------ steps

    /// <summary>A patient admitted, and the doctor's ward order of one paracetamol tablet by mouth at <paramref name="frequency"/>.</summary>
    private async Task<(ApiClient Nurse, Guid Stay, MedicationOrderDto Order)> OrderAsync(string frequency)
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var (_, stay) = await DischargeStays.AdmitAsync(server, frontOffice, doctor);
        var paracetamol = (await doctor.GetAsync<List<PrescribableDrug>>("/api/v1/emr/drugs?search=Paracetamol")).Single(d => d.Code == "DRG-PCM500");
        var order = await doctor.PostAsync<MedicationOrderDto>($"/api/v1/nursing/admissions/{stay.Id}/medication-orders", new AddMedicationOrderRequest(
            DrugItemId: paracetamol.Id, DrugName: paracetamol.Name, GenericName: paracetamol.GenericName, Strength: paracetamol.Strength, Dose: "1 tab",
            Route: "Oral", Frequency: frequency, DurationDays: 28, StartAt: null, Instructions: null, IsControlledDrug: false, OrderedByPractitionerId: null));
        order.Frequency.ShouldBe(frequency);
        return (nurse, stay.Id, order);
    }

    private static string Mar(Guid stayId) => $"/api/v1/nursing/admissions/{stayId}/mar";

    private static string Record(Guid entryId) => $"/api/v1/nursing/mar/{entryId}/record";

    /// <summary>An extra dose of the order, given now, or charted for <paramref name="at"/>.</summary>
    private static AddAdHocDoseRequest Dose(Guid orderId, bool givenNow, DateTimeOffset? at = null) =>
        new(orderId, null, "1 tab", "Oral", at, givenNow, Reason: "Its day", BatchNumber: null, WitnessConfirmationId: null, Notes: null);

    private static RecordAdministrationRequest Given(uint version) => new(MarStatus.Given, null, null, null, null, null, version);

    /// <summary>Today in India.</summary>
    private static DateOnly Today() => IndiaClock.LocalDate(DateTimeOffset.UtcNow);

    /// <summary>A day in India as the refusal writes it.</summary>
    private static string Day(DateOnly day) => day.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture);

    /// <summary>The code and message the request is refused with, as unprocessable.</summary>
    private static async Task<(string? Code, string Message)> RefusalAsync(ApiClient api, string path, object body)
    {
        using var response = await api.SendRawAsync(HttpMethod.Post, path, body);
        var text = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, text);
        var problem = JsonSerializer.Deserialize<JsonElement>(text, ApiClient.Json);
        return (problem.GetProperty("code").GetString(), problem.GetProperty("detail").GetString() ?? "");
    }

    /// <summary>The dose charted as given at <paramref name="at"/>, as one written up from paper after a downtime would be.</summary>
    private async Task GivenAtAsync(Guid entryId, DateTimeOffset at)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var dose = await db.Set<MedicationAdministration>().IgnoreQueryFilters().SingleAsync(d => d.Id == entryId, Ct);
        (dose.ScheduledAt, dose.AdministeredAt) = (at, at);
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>How many doses of the order are charted as given.</summary>
    private async Task<int> GivenAsync(Guid orderId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<MedicationAdministration>().IgnoreQueryFilters()
            .CountAsync(d => d.MedicationOrderId == orderId && d.Status == MarStatus.Given, Ct);
    }
}
