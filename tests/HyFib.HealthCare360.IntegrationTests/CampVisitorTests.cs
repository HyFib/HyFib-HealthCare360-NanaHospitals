using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Camps;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Inpatient;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Stores;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The people seen at a medical camp: a nurse records each with name, age, phone number and vital signs, the camp's count
/// follows, and only those who may read vital signs see them. Whoever runs the camp's medicines sees how many, not who.
/// </summary>
public sealed class CampVisitorTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_nurse_records_people_with_their_vital_signs_and_the_camp_counts_them()
    {
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var nurse = await server.SignInAsync(Users.Nurse);

        // A day no other test runs the camp report for: its answer is kept for a minute.
        var day = server.Today.AddDays(-47);
        var camp = await CampAsync(pharmacist, day);

        var first = await nurse.PostAsync<CampVisitorSaved>(Path(camp), Person("Selvi M.", 38, "98000 02290", systolic: 118, diastolic: 76));
        var second = await nurse.PostAsync<CampVisitorSaved>(Path(camp), Person("Alagar S.", 64, "98000 04417", systolic: 192, diastolic: 124));
        var third = await nurse.PostAsync<CampVisitorSaved>(Path(camp), Person("Baby of Meena", 0, null) with { AgeMonths = 7 });
        (first.SerialNumber, second.SerialNumber, third.SerialNumber).ShouldBe((1, 2, 3));
        first.Flags.ShouldBeEmpty();
        second.Flags.ShouldContain(f => f.Severity == FlagSeverity.Critical);

        // Read back: the list hides most of the phone number, the person's own page shows it, with the vital signs as entered.
        var listed = await nurse.GetAsync<PagedResult<CampVisitorListItem>>(Path(camp));
        listed.Items.Select(v => v.SerialNumber).ShouldBe([3, 2, 1]);
        listed.Items[2].Phone.ShouldNotBe("+919800002290");
        listed.Items[0].HasVitals.ShouldBeFalse();
        var opened = await nurse.GetAsync<CampVisitorDetail>($"{Path(camp)}/{second.Id}");
        (opened.Name, opened.AgeYears, opened.Phone, opened.SystolicBp, opened.DiastolicBp).ShouldBe(("Alagar S.", 64, "+919800004417", 192, 124));
        (await nurse.GetAsync<PagedResult<CampVisitorListItem>>($"{Path(camp)}?withoutVitals=true")).Items.ShouldHaveSingleItem().Id.ShouldBe(third.Id);
        (await nurse.GetAsync<PagedResult<CampVisitorListItem>>($"{Path(camp)}?search=9800004417")).Items.ShouldHaveSingleItem().Id.ShouldBe(second.Id);
        (await nurse.GetAsync<CampForVisitors>($"/api/v1/pharmacy/camps/{camp}/for-visitors")).ShouldSatisfyAllConditions(
            c => c.PeopleRecorded.ShouldBe(3), c => c.WithoutVitals.ShouldBe(1));

        // Reading them is on record as access to health details.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var viewed = await db.Set<AuditEvent>().AsNoTracking()
                .Where(a => a.Action == "pharmacy.camp_visitors.viewed" && a.EntityId == camp.ToString()).ToListAsync(Ct);
            viewed.Count.ShouldBeGreaterThanOrEqualTo(4);
            viewed.ShouldAllBe(a => a.Category == AuditCategories.PhiAccess);
        }

        // The pharmacist sees how many, and the camp closes with them counted; fewer is refused.
        var detail = await pharmacist.GetAsync<MedicalCampDetail>($"/api/v1/pharmacy/camps/{camp}");
        (detail.PeopleSeen, detail.PeopleCounted, detail.PeopleRecorded).ShouldBe((3, null, 3));
        await RefusedAsync(pharmacist, $"/api/v1/pharmacy/camps/{camp}/close", new CloseMedicalCampRequest(2, detail.Version), HttpStatusCode.BadRequest);
        (await RefusedAsync(pharmacist, $"/api/v1/pharmacy/camps/{camp}/cancel", new CancelMedicalCampRequest("Rain", detail.Version)))
            .GetProperty("code").GetString().ShouldBe("camp.has_visitors");
        await pharmacist.PostAsync($"/api/v1/pharmacy/camps/{camp}/close", new CloseMedicalCampRequest(null, detail.Version));
        (await pharmacist.GetAsync<PagedResult<MedicalCampListItem>>($"/api/v1/pharmacy/camps?search={detail.Number}")).Items.ShouldHaveSingleItem()
            .ShouldSatisfyAllConditions(c => c.PeopleSeen.ShouldBe(3), c => c.PeopleRecorded.ShouldBe(3));
        (await SummaryPeopleAsync(pharmacist, detail.Number, day)).ShouldBe("3");

        // Nobody more after that, though a person's details can still be put right.
        (await RefusedAsync(nurse, Path(camp), Person("Late L.", 50, "98000 09999"))).GetProperty("code").GetString().ShouldBe("camp.closed");
        await nurse.PutAsync($"{Path(camp)}/{second.Id}", Person("Alagarsamy S.", 64, "98000 04417", systolic: 192, diastolic: 124) with { Version = opened.Version });
        (await nurse.GetAsync<CampVisitorDetail>($"{Path(camp)}/{second.Id}")).Name.ShouldBe("Alagarsamy S.");
    }

    [Fact]
    public async Task Someone_entered_twice_is_asked_about_and_one_taken_off_is_not_counted()
    {
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var nurse = await server.SignInAsync(Users.Nurse);
        var camp = await CampAsync(pharmacist);
        await nurse.PostAsync<CampVisitorSaved>(Path(camp), Person("Selvi M.", 38, "98000 02290"));

        // A family shares a phone; the same name on it is asked about.
        await nurse.PostAsync<CampVisitorSaved>(Path(camp), Person("Murugan M.", 42, "98000 02290"));
        (await RefusedAsync(nurse, Path(camp), Person("selvi m.", 38, "+91 9800002290"), HttpStatusCode.Conflict))
            .GetProperty("code").GetString().ShouldBe("camp_visitor.repeated");
        var again = await nurse.PostAsync<CampVisitorSaved>(Path(camp), Person("selvi m.", 38, "+91 9800002290") with { ConfirmedNotRepeated = true });
        again.SerialNumber.ShouldBe(3);

        var opened = await nurse.GetAsync<CampVisitorDetail>($"{Path(camp)}/{again.Id}");
        await nurse.PostAsync($"{Path(camp)}/{again.Id}/entered-in-error", new CampVisitorErrorRequest("Entered twice", opened.Version));
        (await nurse.GetAsync<PagedResult<CampVisitorListItem>>(Path(camp))).TotalCount.ShouldBe(2);
        (await pharmacist.GetAsync<MedicalCampDetail>($"/api/v1/pharmacy/camps/{camp}")).PeopleSeen.ShouldBe(2);

        // The number is not given to the next person.
        (await nurse.PostAsync<CampVisitorSaved>(Path(camp), Person("Valli R.", 21, "98000 07777"))).SerialNumber.ShouldBe(4);
    }

    [Fact]
    public async Task Staff_recording_at_the_same_moment_each_get_a_number()
    {
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var nurse = await server.SignInAsync(Users.Nurse);
        var doctor = await server.SignInAsync(Users.Doctor);
        var camp = await CampAsync(pharmacist);

        var saved = await Task.WhenAll(Enumerable.Range(0, 12).Select(i =>
            (i % 2 == 0 ? nurse : doctor).PostAsync<CampVisitorSaved>(Path(camp), Person($"Person {i}", 30 + i, $"98000 1{i:0000}"))));

        saved.Select(s => s.SerialNumber).Order().ShouldBe(Enumerable.Range(1, 12));
        (await nurse.GetAsync<CampForVisitors>($"/api/v1/pharmacy/camps/{camp}/for-visitors")).PeopleRecorded.ShouldBe(12);
    }

    [Fact]
    public async Task Only_those_who_may_read_vital_signs_see_who_came()
    {
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var nurse = await server.SignInAsync(Users.Nurse);
        var camp = await CampAsync(pharmacist);
        var person = await nurse.PostAsync<CampVisitorSaved>(Path(camp), Person("Selvi M.", 38, "98000 02290"));

        foreach (var user in new[] { Users.Pharmacist, Users.HospitalAdmin, Users.FrontOffice, Users.Billing })
        {
            var other = await server.SignInAsync(user);
            foreach (var path in new[] { Path(camp), $"{Path(camp)}/{person.Id}", $"/api/v1/pharmacy/camps/{camp}/for-visitors", "/api/v1/pharmacy/camps/for-visitors" })
            {
                using var response = await other.SendRawAsync(HttpMethod.Get, path);
                response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, $"{user} {path}");
            }

            using var write = await other.SendRawAsync(HttpMethod.Post, Path(camp), Person("Not mine", 40, "98000 08888"));
            write.StatusCode.ShouldBe(HttpStatusCode.Forbidden, user);
        }

        // The doctor sees them; the nurse does not get the camp's medicines and costs with them.
        var doctor = await server.SignInAsync(Users.Doctor);
        (await doctor.GetAsync<PagedResult<CampVisitorListItem>>(Path(camp))).Items.ShouldHaveSingleItem();
        using var medicines = await nurse.SendRawAsync(HttpMethod.Get, $"/api/v1/pharmacy/camps/{camp}");
        medicines.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    private static string Path(Guid camp) => $"/api/v1/pharmacy/camps/{camp}/visitors";

    private static SaveCampVisitorRequest Person(string name, int years, string? phone, int? systolic = null, int? diastolic = null) =>
        new(name, years, null, phone, phone is null, null, TemperatureUnit.Fahrenheit, null, null, systolic, diastolic, null, null, null, null, GlucoseTiming.Random);

    private async Task<Guid> CampAsync(ApiClient pharmacist, DateOnly? day = null)
    {
        var stores = await pharmacist.GetAsync<List<StoreDto>>("/api/v1/inventory/stores");
        return (await pharmacist.PostAsync<PharmacyDocumentCreated>("/api/v1/pharmacy/camps", new SaveMedicalCampRequest(
            "Free medical camp", day ?? server.Today, "Andipatti panchayat hall", null, null, stores.Single(s => s.Code == "OPPH").Id, null, null))).Id;
    }

    private static async Task<string?> SummaryPeopleAsync(ApiClient reader, string number, DateOnly day)
    {
        var on = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var result = await reader.PostAsync<JsonElement>("/api/v1/analytics/reports/camp-summary/run",
            new { Parameters = new Dictionary<string, string?> { ["from"] = on, ["to"] = on }, PageSize = 500 });
        var keys = result.GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("key").GetString()!).ToList();
        var row = result.GetProperty("rows").EnumerateArray().Single(r => r[keys.IndexOf("camp")].GetString() == number);
        return row[keys.IndexOf("people")].ToString();
    }

    private static async Task<JsonElement> RefusedAsync(ApiClient api, string path, object body, HttpStatusCode status = HttpStatusCode.UnprocessableEntity)
    {
        using var response = await api.SendRawAsync(HttpMethod.Post, path, body);
        response.StatusCode.ShouldBe(status, await response.Content.ReadAsStringAsync(Ct));
        return await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct);
    }
}
