using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Pharmacy;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Camps;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Inpatient;
using HyFib.HealthCare360.Modules.Privacy.Services;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Stores;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The people seen at a medical camp: any staff member records each with name, age, phone numbers and vital signs, and puts
/// right what they have just typed, but opens nobody. The administration alone finds them again at any camp and corrects them.
/// The camp's count follows, and whoever runs the camp's medicines sees how many, not who.
/// </summary>
public sealed class CampVisitorTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_administrator_records_people_with_their_vital_signs_and_the_camp_counts_them()
    {
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var admin = await server.SignInAsync(Users.HospitalAdmin);

        // A day no other test runs the camp report for: its answer is kept for a minute.
        var day = server.Today.AddDays(-47);
        var camp = await CampAsync(pharmacist, day);

        var first = await admin.PostAsync<CampVisitorSaved>(Path(camp), Person("Selvi M.", 38, "98000 02290", systolic: 118, diastolic: 76));
        var second = await admin.PostAsync<CampVisitorSaved>(Path(camp), Person("Alagar S.", 64, "98000 04417", systolic: 192, diastolic: 124));
        var third = await admin.PostAsync<CampVisitorSaved>(Path(camp), Person("Baby of Meena", 0, null) with { AgeMonths = 7 });
        (first.SerialNumber, second.SerialNumber, third.SerialNumber).ShouldBe((1, 2, 3));
        first.Flags.ShouldBeEmpty();
        second.Flags.ShouldContain(f => f.Severity == FlagSeverity.Critical);

        // Read back by the administration: the list hides most of the phone number, the person's own page shows it, with the
        // vital signs as entered and until when the record is kept.
        var listed = await admin.GetAsync<PagedResult<CampVisitorListItem>>($"{Visitors}?camp={camp}");
        listed.Items.Select(v => v.SerialNumber).ShouldBe([3, 2, 1]);
        listed.Items[2].Phone.ShouldNotBe("+919800002290");
        listed.Items[0].HasVitals.ShouldBeFalse();
        listed.Items.ShouldAllBe(v => v.CampId == camp && v.CampDate == day && v.KeepUntil == day.AddYears(5));
        var opened = await admin.GetAsync<CampVisitorDetail>($"{Visitors}/{second.Id}");
        (opened.Name, opened.AgeYears, opened.Phone, opened.SystolicBp, opened.DiastolicBp).ShouldBe(("Alagar S.", 64, "+919800004417", 192, 124));
        (await admin.GetAsync<PagedResult<CampVisitorListItem>>($"{Visitors}?camp={camp}&withoutVitals=true")).Items.ShouldHaveSingleItem().Id.ShouldBe(third.Id);
        (await admin.GetAsync<PagedResult<CampVisitorListItem>>($"{Visitors}?camp={camp}&search=2")).Items.ShouldHaveSingleItem().Id.ShouldBe(second.Id);
        (await admin.GetAsync<CampForVisitors>($"/api/v1/camp-records/camps/{camp}")).ShouldSatisfyAllConditions(
            c => c.PeopleRecorded.ShouldBe(3), c => c.WithoutVitals.ShouldBe(1));

        // Reading them is on record as access to health details.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var viewed = await db.Set<AuditEvent>().AsNoTracking()
                .Where(a => a.Action == "camps.records.viewed" && a.EntityId == camp.ToString()).ToListAsync(Ct);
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
        (await RefusedAsync(admin, Path(camp), Person("Late L.", 50, "98000 09999"))).GetProperty("code").GetString().ShouldBe("camp.closed");
        var corrected = Person("Alagarsamy S.", 64, "98000 04417", systolic: 192, diastolic: 124) with { Version = opened.Version };
        await admin.PutAsync($"{Visitors}/{second.Id}", corrected);
        (await admin.GetAsync<CampVisitorDetail>($"{Visitors}/{second.Id}")).Name.ShouldBe("Alagarsamy S.");
    }

    [Fact]
    public async Task A_person_is_found_at_any_camp_by_either_phone_number_or_their_Aadhaar_number()
    {
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var (one, other) = (await CampAsync(pharmacist), await CampAsync(pharmacist, server.Today.AddDays(-3)));
        var first = await admin.PostAsync<CampVisitorSaved>(Path(one), Person("Ponni K.", 45, "98000 31001") with { AlternatePhone = "98000 31002" });
        var again = await admin.PostAsync<CampVisitorSaved>(Path(other), Person("Ponni Kannan", 45, "98000 31002") with { AadhaarNumber = "2345 6789 0124", AadhaarConsent = true });

        (await FindAsync("9800031001")).ShouldBe([first.Id]);
        (await FindAsync("98000 31002")).ShouldBe([first.Id, again.Id], ignoreOrder: true);
        (await FindAsync("2345 6789 0124")).ShouldBe([again.Id]);
        (await FindAsync("0124")).ShouldBeEmpty("only the whole number finds the person");

        async Task<List<Guid>> FindAsync(string term) =>
            [.. (await admin.GetAsync<PagedResult<CampVisitorListItem>>($"{Visitors}?search={Uri.EscapeDataString(term)}")).Items.Select(v => v.Id)];
    }

    [Fact]
    public async Task An_Aadhaar_number_is_kept_encrypted_shows_its_last_four_digits_and_stays_out_of_the_audit_trail()
    {
        const string number = "999941057058";
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var camp = await CampAsync(pharmacist);
        var person = await admin.PostAsync<CampVisitorSaved>(Path(camp), Person("Rani V.", 52, "98000 32001") with { AadhaarNumber = "9999 4105 7058", AadhaarConsent = true });

        (await admin.GetAsync<CampVisitorDetail>($"{Visitors}/{person.Id}")).AadhaarLast4.ShouldBe("7058");
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();

            // The whole row as text, so no column can hold it in the clear.
            var row = await db.Database.SqlQuery<string>($"SELECT row_to_json(v)::text AS \"Value\" FROM pharmacy.camp_visitors v WHERE id = {person.Id}").SingleAsync(Ct);
            row.ShouldNotContain(number);
            row.ShouldContain("7058");
            var visitor = await db.Set<CampVisitor>().AsNoTracking().SingleAsync(v => v.Id == person.Id, Ct);
            visitor.AadhaarConsentBy.ShouldBe((await admin.GetAsync<AuthUser>("/api/v1/auth/me")).Id, "who ticked that the person agreed");
            visitor.AadhaarConsentAt.ShouldNotBeNull();
            var id = person.Id.ToString();
            var trail = await db.Set<AuditEvent>().AsNoTracking().Where(a => a.EntityId == id || a.EntityId == camp.ToString()).ToListAsync(Ct);
            trail.ShouldNotBeEmpty();
            var written = JsonSerializer.Serialize(trail);
            written.ShouldNotContain(number);
            written.ShouldNotContain("7058");
            written.ShouldNotContain(visitor.AadhaarIndex!);
        }

        // The administration opens it in full, saying why; the opening is on record, the number is not.
        var full = await admin.PostAsync<OpenedAadhaar>($"{Visitors}/{person.Id}/aadhaar/open", new OpenAadhaarRequest("Tracing the person for a legal notice"));
        full.Number.ShouldBe("9999 4105 7058");
        using (var refusedOpening = await pharmacist.SendRawAsync(HttpMethod.Post, $"{Visitors}/{person.Id}/aadhaar/open", new OpenAadhaarRequest("Tracing the person for a legal notice")))
        {
            refusedOpening.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        await using (var scope = server.Services.CreateAsyncScope())
        {
            var id = person.Id.ToString();
            var opening = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
                .SingleAsync(a => a.Action == AadhaarOpening.Action && a.EntityId == id, Ct);
            opening.Category.ShouldBe(AuditCategories.PhiAccess);
            JsonSerializer.Serialize(opening).ShouldNotContain(number);
        }

        // The same number again at the camp is asked about, whatever the name; the answer does not repeat it.
        var repeated = await RefusedAsync(admin, Path(camp), Person("R. Velu", 52, "98000 32002") with { AadhaarNumber = number, AadhaarConsent = true }, HttpStatusCode.Conflict);
        repeated.GetProperty("code").GetString().ShouldBe("camp_visitor.repeated");
        repeated.ToString().ShouldNotContain("7058");

        // A correction that leaves it out keeps it; one that says so takes it off.
        var kept = await admin.PutAsync<CampVisitorSaved>($"{Visitors}/{person.Id}", Person("Rani Velu", 52, "98000 32001") with { Version = person.Version });
        (await admin.GetAsync<CampVisitorDetail>($"{Visitors}/{person.Id}")).AadhaarLast4.ShouldBe("7058");
        await admin.PutAsync<CampVisitorSaved>($"{Visitors}/{person.Id}", Person("Rani Velu", 52, "98000 32001") with { Version = kept.Version, RemoveAadhaar = true });
        (await admin.GetAsync<CampVisitorDetail>($"{Visitors}/{person.Id}")).AadhaarLast4.ShouldBeNull();
        (await admin.GetAsync<PagedResult<CampVisitorListItem>>($"{Visitors}?search={number}")).Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task Whoever_records_a_person_puts_right_what_they_typed_and_opens_nobody()
    {
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var clerk = await server.SignInAsync(Users.FrontOffice);
        var colleague = await server.SignInAsync(Users.Nurse);
        var camp = await CampAsync(pharmacist);
        var person = await clerk.PostAsync<CampVisitorSaved>(Path(camp), Person("Mani R.", 33, "98000 33001"));

        var changed = Person("Manimegalai R.", 33, "98000 33001", systolic: 124, diastolic: 80);
        (await RefusedAsync(colleague, $"{Visitors}/{person.Id}", changed with { Version = person.Version }, HttpStatusCode.Forbidden, HttpMethod.Put))
            .GetProperty("code").GetString().ShouldBe("camp_visitor.not_yours");
        var saved = await clerk.PutAsync<CampVisitorSaved>($"{Visitors}/{person.Id}", changed with { Version = person.Version });
        (await admin.GetAsync<CampVisitorDetail>($"{Visitors}/{person.Id}")).ShouldSatisfyAllConditions(
            v => v.Name.ShouldBe("Manimegalai R."), v => v.SystolicBp.ShouldBe(124), v => v.Version.ShouldBe(saved.Version));

        // They open nobody, not even their own.
        foreach (var path in new[] { Visitors, $"{Visitors}/{person.Id}" })
        {
            using var read = await clerk.SendRawAsync(HttpMethod.Get, path);
            read.StatusCode.ShouldBe(HttpStatusCode.Forbidden, path);
        }

        // Taking someone off the camp is the administration's.
        using var takenOff = await clerk.SendRawAsync(HttpMethod.Post, $"{Visitors}/{person.Id}/entered-in-error", new CampVisitorErrorRequest("Twice", saved.Version));
        takenOff.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // Asked about someone already recorded, they are told the number and what they typed, and nothing on record.
        await admin.PostAsync<CampVisitorSaved>(Path(camp), Person("Sundari Ammal", 71, "98000 33005", systolic: 167) with { AlternatePhone = "98000 33006" });
        var repeated = (await RefusedAsync(clerk, Path(camp), Person("SUNDARI AMMAL", 20, "98000 33005"), HttpStatusCode.Conflict))
            .GetProperty("detail").GetString();
        repeated.ShouldBe("SUNDARI AMMAL is already recorded at this camp as No. 2, with the same phone number.");

        // Once the camp is closed, what was recorded is the administration's alone to put right, and the camp is no longer a choice.
        (await ChoicesAsync(clerk)).ShouldContain(c => c.Id == camp);
        var detail = await pharmacist.GetAsync<MedicalCampDetail>($"/api/v1/pharmacy/camps/{camp}");
        await pharmacist.PostAsync($"/api/v1/pharmacy/camps/{camp}/close", new CloseMedicalCampRequest(null, detail.Version));
        (await ChoicesAsync(clerk)).ShouldNotContain(c => c.Id == camp);
        (await ChoicesAsync(admin)).ShouldContain(c => c.Id == camp && c.PeopleRecorded == 2);
        (await clerk.GetAsync<CampForVisitors>($"/api/v1/camp-records/camps/{camp}")).Status.ShouldBe(MedicalCampStatus.Closed);
        (await RefusedAsync(clerk, Path(camp), Person("Late L.", 50, "98000 09999"))).GetProperty("code").GetString().ShouldBe("camp.closed");
        (await RefusedAsync(clerk, $"{Visitors}/{person.Id}", changed with { Version = saved.Version }, HttpStatusCode.Forbidden, HttpMethod.Put))
            .GetProperty("code").GetString().ShouldBe("camp_visitor.not_yours");
    }

    /// <summary>
    /// A hospital set up while only doctors, nurses and the administration recorded the visitors: the next start gives it to
    /// every other staff role, and leaves it off a role an administrator took it from.
    /// </summary>
    [Fact]
    public async Task An_upgrade_gives_the_entering_to_every_staff_role_and_no_patient()
    {
        string[] before = [SystemRoles.Doctor, SystemRoles.Nurse, SystemRoles.HospitalAdmin];
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        await db.Set<SeededGrant>().Where(g => g.Permission == PharmacyPermissions.CampRecordsEnter && !before.Contains(g.RoleName)).ExecuteDeleteAsync(Ct);
        await db.Set<RolePermission>()
            .Where(p => p.Permission == PharmacyPermissions.CampRecordsEnter && db.Set<Role>().Any(r => r.Id == p.RoleId && r.IsSystem && !before.Contains(r.Name)))
            .ExecuteDeleteAsync(Ct);

        // An administrator had taken it from the doctors.
        var doctor = await db.Set<Role>().AsNoTracking().SingleAsync(r => r.Name == SystemRoles.Doctor, Ct);
        await db.Set<RolePermission>().Where(p => p.RoleId == doctor.Id && p.Permission == PharmacyPermissions.CampRecordsEnter).ExecuteDeleteAsync(Ct);
        (await HoldersAsync()).ShouldBe([SystemRoles.HospitalAdmin, SystemRoles.Nurse], ignoreOrder: true);

        try
        {
            await scope.ServiceProvider.GetServices<ISeeder>().OfType<IdentitySeeder>().Single().SeedAsync(db, Ct);

            (await HoldersAsync()).ShouldBe(PlatformPermissions.AllStaff.Except([SystemRoles.Doctor]), ignoreOrder: true);
        }
        finally
        {
            // Left as it was found, for the other tests.
            db.Add(new RolePermission { RoleId = doctor.Id, Permission = PharmacyPermissions.CampRecordsEnter });
            await db.SaveChangesAsync(Ct);
        }

        async Task<List<string>> HoldersAsync() => await db.Set<Role>().AsNoTracking()
            .Where(r => r.IsSystem && r.Permissions.Any(p => p.Permission == PharmacyPermissions.CampRecordsEnter)).Select(r => r.Name).ToListAsync(Ct);
    }

    [Fact]
    public async Task People_of_camps_past_5_years_are_listed_for_review_and_stay()
    {
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var before = (await admin.GetAsync<RetentionReview>("/api/v1/privacy/retention/review")).CampRecordsDue;
        var camp = await CampAsync(pharmacist);
        var last = await admin.PostAsync<CampVisitorSaved>(Path(camp), Person("Kaliammal T.", 70, "98000 34001"));

        // On its last day the record is still within the 5 years; the day after, it is due.
        await HeldOnAsync(camp, server.Today.AddYears(-5));
        (await DueAsync()).ShouldNotContain(last.Id);
        await HeldOnAsync(camp, server.Today.AddYears(-5).AddDays(-1));
        (await DueAsync()).ShouldContain(last.Id);
        (await admin.GetAsync<RetentionReview>("/api/v1/privacy/retention/review")).CampRecordsDue.ShouldBe(before + 1);
        (await admin.GetAsync<CampVisitorDetail>($"{Visitors}/{last.Id}")).KeepUntil.ShouldBeLessThan(server.Today);

        // Left as it was found: another test counts what is due.
        await HeldOnAsync(camp, server.Today);

        async Task<List<Guid>> DueAsync() =>
            [.. (await admin.GetAsync<PagedResult<CampVisitorListItem>>($"{Visitors}?pastPeriod=true&pageSize=200")).Items.Select(v => v.Id)];
    }

    [Fact]
    public async Task Someone_entered_twice_is_asked_about_and_one_taken_off_is_not_counted()
    {
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var camp = await CampAsync(pharmacist);
        await admin.PostAsync<CampVisitorSaved>(Path(camp), Person("Selvi M.", 38, "98000 02290"));

        // A family shares a phone; the same name on it is asked about, given as either of the person's numbers.
        (await RefusedAsync(admin, Path(camp), Person("Selvi M.", 38, "98000 05111") with { AlternatePhone = "98000 02290" }, HttpStatusCode.Conflict))
            .GetProperty("code").GetString().ShouldBe("camp_visitor.repeated");
        await admin.PostAsync<CampVisitorSaved>(Path(camp), Person("Murugan M.", 42, "98000 02290"));
        (await RefusedAsync(admin, Path(camp), Person("selvi m.", 38, "+91 9800002290"), HttpStatusCode.Conflict))
            .GetProperty("code").GetString().ShouldBe("camp_visitor.repeated");
        var again = await admin.PostAsync<CampVisitorSaved>(Path(camp), Person("selvi m.", 38, "+91 9800002290") with { ConfirmedNotRepeated = true });
        again.SerialNumber.ShouldBe(3);

        var opened = await admin.GetAsync<CampVisitorDetail>($"{Visitors}/{again.Id}");
        await admin.PostAsync($"{Visitors}/{again.Id}/entered-in-error", new CampVisitorErrorRequest("Entered twice", opened.Version));
        (await admin.GetAsync<PagedResult<CampVisitorListItem>>($"{Visitors}?camp={camp}")).TotalCount.ShouldBe(2);
        (await pharmacist.GetAsync<MedicalCampDetail>($"/api/v1/pharmacy/camps/{camp}")).PeopleSeen.ShouldBe(2);

        // The number is not given to the next person.
        (await admin.PostAsync<CampVisitorSaved>(Path(camp), Person("Valli R.", 21, "98000 07777"))).SerialNumber.ShouldBe(4);
    }

    [Fact]
    public async Task Staff_recording_at_the_same_moment_each_get_a_number()
    {
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var first = await server.SignInAsync(Users.HospitalAdmin);
        var second = await server.SignInAsync(Users.FrontOffice);
        var camp = await CampAsync(pharmacist);

        var saved = await Task.WhenAll(Enumerable.Range(0, 12).Select(i =>
            (i % 2 == 0 ? first : second).PostAsync<CampVisitorSaved>(Path(camp), Person($"Person {i}", 30 + i, $"98000 1{i:0000}"))));

        saved.Select(s => s.SerialNumber).Order().ShouldBe(Enumerable.Range(1, 12));
        (await first.GetAsync<CampForVisitors>($"/api/v1/camp-records/camps/{camp}")).PeopleRecorded.ShouldBe(12);
    }

    [Fact]
    public async Task Every_staff_role_records_people_and_only_the_administration_sees_who_came()
    {
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var camp = await CampAsync(pharmacist);
        var person = await admin.PostAsync<CampVisitorSaved>(Path(camp), Person("Selvi M.", 38, "98000 02290"));
        string[] staff =
        [
            Users.Nurse, Users.Doctor, Users.Pharmacist, Users.FrontOffice, Users.Billing, Users.Cashier, Users.Lab, Users.Radiographer, Users.MrdOfficer,
            Users.CssdTechnician, Users.CanteenManager, Users.HrManager, Users.Accountant, Users.MisAnalyst,
        ];

        foreach (var (user, i) in staff.Select((u, i) => (u, i)))
        {
            var other = await server.SignInAsync(user);

            // Enough to choose the camp, and nothing of its doctor or how many came.
            (await ChoicesAsync(other)).Single(c => c.Id == camp).ShouldSatisfyAllConditions(
                c => c.Name.ShouldBe("Free medical camp"), c => c.DoctorName.ShouldBeNull(), c => c.PeopleRecorded.ShouldBeNull(), c => c.WithoutVitals.ShouldBeNull());
            (await other.GetAsync<CampForVisitors>($"/api/v1/camp-records/camps/{camp}")).PeopleRecorded.ShouldBeNull();
            var own = await other.PostAsync<CampVisitorSaved>(Path(camp), Person($"Seen {i}", 40, $"98000 4{i:0000}"));
            own.SerialNumber.ShouldBe(i + 2, user);
            await other.PutAsync<CampVisitorSaved>($"{Visitors}/{own.Id}", Person($"Seen {i}", 41, $"98000 4{i:0000}") with { Version = own.Version });

            foreach (var path in new[] { Visitors, $"{Visitors}?camp={camp}", $"{Visitors}/{person.Id}", $"{Visitors}/{own.Id}" })
            {
                using var response = await other.SendRawAsync(HttpMethod.Get, path);
                response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, $"{user} {path}");
            }

            (await RefusedAsync(other, $"{Visitors}/{person.Id}", Person("Not mine", 40, "98000 08888") with { Version = person.Version }, HttpStatusCode.Forbidden, HttpMethod.Put))
                .GetProperty("code").GetString().ShouldBe("camp_visitor.not_yours", user);

            // The camp's organiser, medicines and costs are the pharmacist's and the administration's.
            using var medicines = await other.SendRawAsync(HttpMethod.Get, $"/api/v1/pharmacy/camps/{camp}");
            medicines.StatusCode.ShouldBe(user == Users.Pharmacist ? HttpStatusCode.OK : HttpStatusCode.Forbidden, user);
        }

        var seen = await admin.GetAsync<PagedResult<CampVisitorListItem>>($"{Visitors}?camp={camp}&pageSize=100");
        seen.TotalCount.ShouldBe(staff.Length + 1);
        seen.Items.Single(v => v.Id == person.Id).Name.ShouldBe("Selvi M.");
    }

    private const string Visitors = "/api/v1/camp-records/visitors";

    private static string Path(Guid camp) => $"/api/v1/camp-records/camps/{camp}/visitors";

    /// <summary>The camps the reader may choose from to record people at.</summary>
    private static async Task<IReadOnlyList<CampForVisitors>> ChoicesAsync(ApiClient reader) =>
        (await reader.GetAsync<PagedResult<CampForVisitors>>("/api/v1/camp-records/camps?pageSize=200")).Items;

    private static SaveCampVisitorRequest Person(string name, int years, string? phone, int? systolic = null, int? diastolic = null) =>
        new(name, years, null, phone, phone is null, null, TemperatureUnit.Fahrenheit, null, null, systolic, diastolic, null, null, null, null, GlucoseTiming.Random);

    private async Task<Guid> CampAsync(ApiClient pharmacist, DateOnly? day = null)
    {
        var stores = await pharmacist.GetAsync<List<StoreDto>>("/api/v1/inventory/stores");
        return (await pharmacist.PostAsync<PharmacyDocumentCreated>("/api/v1/pharmacy/camps", new SaveMedicalCampRequest(
            "Free medical camp", day ?? server.Today, "Andipatti panchayat hall", null, null, stores.Single(s => s.Code == "OPPH").Id, null, null))).Id;
    }

    /// <summary>A camp of years ago cannot be entered today, so its day is moved in the database.</summary>
    private async Task HeldOnAsync(Guid camp, DateOnly day)
    {
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<MedicalCamp>().Where(c => c.Id == camp)
            .ExecuteUpdateAsync(c => c.SetProperty(x => x.CampDate, day), Ct);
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

    private static async Task<JsonElement> RefusedAsync(ApiClient api, string path, object body, HttpStatusCode status = HttpStatusCode.UnprocessableEntity,
        HttpMethod? method = null)
    {
        using var response = await api.SendRawAsync(method ?? HttpMethod.Post, path, body);
        response.StatusCode.ShouldBe(status, await response.Content.ReadAsStringAsync(Ct));
        return await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct);
    }
}
