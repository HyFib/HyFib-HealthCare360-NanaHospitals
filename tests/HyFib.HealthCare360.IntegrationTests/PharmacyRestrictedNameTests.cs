using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Inpatient;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Ndps;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Queue;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Refills;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Registers;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Sales;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Stores;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PaymentMode = HyFib.HealthCare360.Modules.Pharmacy.Domain.PaymentMode;
using SalePayment = HyFib.HealthCare360.Modules.Pharmacy.Domain.SalePayment;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The pharmacy's lists follow the restricted-record rules (SECURITY.md, Restricted records; review finding IP-1): the
/// prescription queue, the ward indents, the issues to the wards, the refill requests and the invoices name a restricted
/// (VIP) patient by the initials, "R. K. S. (restricted)", to a pharmacist, who may not open the record, and in full to
/// whoever may; the UHID and the numbers stay, so the patient is still served. An invoice's returns open as the invoice
/// does, and so does acting on it (a return, a cancellation, a balance taken); an approval request asked on a restricted
/// patient's invoice names them by the initials to whoever decides it.
/// </summary>
public sealed class PharmacyRestrictedNameTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_pharmacy_lists_name_a_restricted_patient_by_the_initials_to_whoever_may_not_open_the_record()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var lastName = "Veiled" + Letters(8);
        var vip = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Rajiv", lastName, isVip: true);
        var initials = $"R. {char.ToUpperInvariant(lastName[0])}. (restricted)";
        var facilityId = (await pharmacist.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("facilityId").GetGuid();
        var practitionerId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var storeId = (await pharmacist.GetAsync<List<StoreDto>>("/api/v1/inventory/stores?type=Pharmacy")).Single(s => s.Code == "OPPH").Id;
        var seeded = await SeedAsync(facilityId, vip.Id, vip.FullName, practitionerId, storeId);

        var lists = new (string What, string Path, Func<JsonElement, string> Name)[]
        {
            ("queue", $"/api/v1/pharmacy/queue?search={seeded.PrescriptionNumber}", e => Name(e, "patientName")),
            ("ward indents", $"/api/v1/pharmacy/ward-indents?admissionId={seeded.AdmissionId}", e => Name(e, "patientName")),
            ("issues to the ward", $"/api/v1/pharmacy/ip-issues?patientId={vip.Id}", e => Name(e, "patientName")),
            ("refill requests", $"/api/v1/pharmacy/refills?search={seeded.RefillNumber}", e => Name(e, "patientName")),
            ("invoices", $"/api/v1/pharmacy/sales?search={lastName}", e => Name(e, "customerName")),
            ("the patient's invoices", $"/api/v1/pharmacy/sales?patientId={vip.Id}", e => Name(e, "customerName")),
        };
        foreach (var (what, path, name) in lists)
        {
            // The pharmacist may not open restricted records: the initials, with the UHID where the list has it.
            var asPharmacist = (await pharmacist.GetAsync<PagedResult<JsonElement>>(path)).Items.ShouldHaveSingleItem(what);
            name(asPharmacist).ShouldBe(initials, what);
            if (asPharmacist.TryGetProperty("uhid", out var uhid))
            {
                uhid.GetString().ShouldBe(vip.Uhid, what);
            }

            // The hospital administrator may: the name in full.
            name((await admin.GetAsync<PagedResult<JsonElement>>(path)).Items.ShouldHaveSingleItem(what)).ShouldBe(vip.FullName, what);
        }

        // The returns of the invoice open as the invoice does: not to the pharmacist; to the administrator, recorded as access.
        using (var refused = await pharmacist.SendRawAsync(HttpMethod.Get, $"/api/v1/pharmacy/sales/{seeded.SaleId}/returns"))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await refused.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct)).GetProperty("code").GetString().ShouldBe("patient.restricted");
        }

        (await admin.GetAsync<List<SaleReturnDto>>($"/api/v1/pharmacy/sales/{seeded.SaleId}/returns")).ShouldBeEmpty();
        (await AccessedAsync(HospitalServer.Users.HospitalAdmin, vip.Id)).ShouldContain($"Viewed the returns of pharmacy invoice {seeded.InvoiceNumber}");
    }

    [Fact]
    public async Task A_restricted_patients_invoice_is_acted_on_only_by_whoever_may_open_the_record_and_named_by_the_initials_to_whoever_decides()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var seller = await server.SignInAsync(HospitalServer.Users.Admin);
        var hospitalAdmin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var second = await server.SignInAsync(HospitalServer.Users.SecondPharmacist);
        var accountant = await server.SignInAsync(HospitalServer.Users.Accountant);
        var lastName = "Veiled" + Letters(8);
        var vip = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Rajiv", lastName, isVip: true);
        var initials = $"R. {char.ToUpperInvariant(lastName[0])}. (restricted)";

        // The system administrator sells him two strips.
        var medicine = await OwnMedicine.OnTheShelfAsync(server, seller);
        var net = Math.Round(medicine.Batch.Mrp * 2m, MidpointRounding.AwayFromZero);
        var sold = await seller.PostAsync<PharmacySaleCreated>("/api/v1/pharmacy/sales/counter", new CounterSaleRequest(
            medicine.StoreId, vip.Id, null, null, null, [new CounterSaleLine(medicine.ItemId, 2m, medicine.Batch.BatchId)], 0m,
            [new SalePayment(PaymentMode.Cash, net, null)], false));
        var line = (await seller.GetAsync<PharmacySaleDetail>($"/api/v1/pharmacy/sales/{sold.Id}")).Items.Single();

        // A pharmacist who may not open his record may not ask for a return or a cancellation of the invoice, or take its balance:
        // each would name him, and list his medicines.
        var refusals = new (string Path, object Body)[]
        {
            ($"/api/v1/pharmacy/sales/{sold.Id}/returns", new SaleReturnRequest([new SaleReturnLine(line.Id, 1m, true)], "Doctor reduced the dose")),
            ($"/api/v1/pharmacy/sales/{sold.Id}/cancel", new PharmacyReasonRequest("Billed twice by mistake")),
            ($"/api/v1/pharmacy/sales/{sold.Id}/payments", new CollectPaymentRequest(PaymentMode.Cash, 1m, null)),
        };
        foreach (var (path, body) in refusals)
        {
            using var refused = await second.SendRawAsync(HttpMethod.Post, path, body);
            refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden, path);
            (await refused.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct)).GetProperty("code").GetString().ShouldBe("patient.restricted", path);
        }

        // The hospital administrator, who may open it, asks for one strip back in cash; the accountant decides it from what the
        // request says, and may not open his record: it names him by the initials.
        var asked = await hospitalAdmin.PostAsync<ApprovalRequestDto>($"/api/v1/pharmacy/sales/{sold.Id}/returns",
            new SaleReturnRequest([new SaleReturnLine(line.Id, 2m, true)], "Doctor stopped the medicine"));
        var read = await accountant.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{asked.Id}");
        foreach (var request in new[] { asked, read })
        {
            request.Details.Single(d => d.Label == "Patient").Value.ShouldBe($"{initials} ({vip.Uhid})");
            request.Summary.ShouldContain(initials);
            request.Summary.ShouldNotContain(lastName);
            request.Details.ShouldAllBe(d => !d.Value.Contains(lastName));
        }
    }

    [Fact]
    public async Task The_statutory_registers_name_a_restricted_patient_by_the_initials_on_screen_record_each_page_and_keep_the_export_whole()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lastName = "Veiled" + Letters(8);
        var vip = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Rajiv", lastName, isVip: true);
        var initials = $"R. {char.ToUpperInvariant(lastName[0])}. (restricted)";
        var facilityId = (await pharmacist.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("facilityId").GetGuid();
        var medicine = await OwnMedicine.OnTheShelfAsync(server, admin, schedule: DrugSchedule.H);
        var controlledItem = Guid.CreateVersion7();
        var issueNumber = "IPREG" + Digits(9);
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var issue = new IpIssue
            {
                FacilityId = facilityId,
                Number = issueNumber,
                StoreId = medicine.StoreId,
                PatientId = vip.Id,
                AdmissionId = Guid.CreateVersion7(),
                IssuedAt = DateTimeOffset.UtcNow,
            };
            issue.Lines.Add(new IpIssueLine
            {
                IpIssueId = issue.Id,
                ItemId = medicine.ItemId,
                ItemName = "Schedule H medicine",
                Schedule = DrugSchedule.H,
                BatchId = medicine.Batch.BatchId,
                BatchNumber = medicine.Batch.BatchNumber,
                Quantity = 2m,
            });
            db.AddRange(issue, new ControlledDrugRegisterEntry
            {
                FacilityId = facilityId,
                OccurredAt = DateTimeOffset.UtcNow,
                StoreId = medicine.StoreId,
                ItemId = controlledItem,
                ItemName = "Morphine 10 mg injection",
                Schedule = DrugSchedule.X,
                IsControlled = true,
                BatchNumber = "MOR1",
                MovementType = StockMovementType.Dispense,
                QuantityOut = 1m,
                PatientId = vip.Id,
                PatientName = vip.FullName,
                PatientUhid = vip.Uhid,
                PatientAddress = "12 Marine Drive, Mumbai",
                ReferenceModule = "test",
                LedgerEntryId = Guid.CreateVersion7(),
            });
            await db.SaveChangesAsync(Ct);
        }

        var controlled = $"/api/v1/pharmacy/registers/controlled?itemId={controlledItem}";
        var asPharmacist = (await pharmacist.GetAsync<PagedResult<ControlledRegisterRow>>(controlled)).Items.ShouldHaveSingleItem();
        (asPharmacist.PatientName, asPharmacist.PatientUhid, asPharmacist.PatientAddress).ShouldBe((initials, vip.Uhid, (string?)null));
        var asAdmin = (await admin.GetAsync<PagedResult<ControlledRegisterRow>>(controlled)).Items.ShouldHaveSingleItem();
        (asAdmin.PatientName, asAdmin.PatientAddress).ShouldBe((vip.FullName, "12 Marine Drive, Mumbai"));

        var scheduleH = (await pharmacist.GetAsync<PagedResult<ScheduleHRegisterRow>>($"/api/v1/pharmacy/registers/schedule-h?storeId={medicine.StoreId}&pageSize=200"))
            .Items.Single(r => r.DocumentNumber == issueNumber);
        scheduleH.PatientName.ShouldBe(initials);

        // The export is the register the inspector is given: every name and address in full, and recorded as before.
        using (var export = await pharmacist.SendRawAsync(HttpMethod.Get, $"/api/v1/pharmacy/registers/controlled/export?itemId={controlledItem}"))
        {
            export.StatusCode.ShouldBe(HttpStatusCode.OK);
            var csv = await export.Content.ReadAsStringAsync(Ct);
            csv.ShouldContain(vip.FullName);
            csv.ShouldContain("12 Marine Drive");
        }

        await using (var scope = server.Services.CreateAsyncScope())
        {
            var viewed = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
                .Where(e => e.UserName == HospitalServer.Users.Pharmacist && e.Category == AuditCategories.PhiAccess && e.Action == "pharmacy.register.viewed")
                .Select(e => e.Summary)
                .ToListAsync(Ct);
            viewed.ShouldContain(v => v!.StartsWith("Controlled-drug register viewed", StringComparison.Ordinal));
            viewed.ShouldContain(v => v!.StartsWith("Schedule H register viewed", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task The_days_narcotic_account_names_a_restricted_patient_by_the_initials_on_screen_and_the_export_as_before()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lastName = "Veiled" + Letters(8);
        var vip = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Rajiv", lastName, isVip: true);
        var initials = $"R. {char.ToUpperInvariant(lastName[0])}. (restricted)";
        var day = new DateOnly(2021, 4, 2);
        var at = HospitalClock.StartOfDayUtc(day);

        // A store of its own, so no other test's morphine moves its account, and a year of its own, as the year's return counts
        // every store's and carries their balances into later years (NdpsTests checks 2019's and 2020's, so this one comes after
        // them): five ampoules received the day before, one given to him on the day.
        Guid store;
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var facilityId = (await pharmacist.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("facilityId").GetGuid();
            var morphine = await db.Set<Item>().IgnoreQueryFilters().Where(i => i.Code == "DRG-MORPH10").Select(i => i.Id).SingleAsync(Ct);
            var code = "NDPSV" + Digits(5);
            var night = new Store { FacilityId = facilityId, Code = code, Name = $"Night pharmacy {code}", Type = StoreType.Pharmacy };
            store = night.Id;
            ControlledDrugRegisterEntry Line(DateTimeOffset when, StockMovementType type, decimal quantityIn, decimal quantityOut, decimal balance) => new()
            {
                FacilityId = facilityId,
                OccurredAt = when,
                StoreId = night.Id,
                ItemId = morphine,
                ItemName = "Morphine 10 mg/ml Injection",
                Schedule = DrugSchedule.X,
                IsControlled = true,
                BatchNumber = "MOR2402",
                MovementType = type,
                QuantityIn = quantityIn,
                QuantityOut = quantityOut,
                BalanceAfter = balance,
                ReferenceModule = "test",
                LedgerEntryId = Guid.CreateVersion7(),
            };
            var given = Line(at.AddHours(10), StockMovementType.Dispense, 0m, 1m, 4m);
            given.PatientId = vip.Id;
            given.PatientName = vip.FullName;
            given.PatientUhid = vip.Uhid;
            given.PrescriberName = "Dr. Anil Rao";
            db.AddRange(night, Line(at.AddHours(-10), StockMovementType.Grn, 5m, 0m, 5m), given);
            await db.SaveChangesAsync(Ct);
        }

        var account = $"/api/v1/pharmacy/ndps/daily?storeId={store}&date={day:yyyy-MM-dd}";

        // The pharmacist may not open his record: the initials, with the UHID, so the line can still be told apart.
        var asPharmacist = (await pharmacist.GetAsync<NdpsDailyAccount>(account)).Drugs.ShouldHaveSingleItem().Movements
            .Single(m => m.Type == StockMovementType.Dispense);
        (asPharmacist.PatientName, asPharmacist.PatientUhid).ShouldBe((initials, vip.Uhid));

        // The hospital administrator may: the name in full.
        (await admin.GetAsync<NdpsDailyAccount>(account)).Drugs.ShouldHaveSingleItem().Movements.Single(m => m.Type == StockMovementType.Dispense)
            .PatientName.ShouldBe(vip.FullName);

        // The export, Form 3H as the inspector is given it, is left to the hospital (SECURITY.md, Restricted records): it names
        // him in full, as the registers' exports do.
        using var export = await pharmacist.SendRawAsync(HttpMethod.Get, $"/api/v1/pharmacy/ndps/daily/export?storeId={store}&date={day:yyyy-MM-dd}");
        export.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await export.Content.ReadAsStringAsync(Ct)).ShouldContain(vip.FullName);
    }

    private static string Name(JsonElement item, string property) => item.GetProperty(property).GetString()!;

    /// <summary>
    /// The patient's prescription in the queue, a refill request of it, a ward indent and an issue of an admission of theirs,
    /// and an invoice of theirs, as the pharmacy keeps them: written straight to the database, so the test needs no doctor or
    /// ward who may open a restricted record.
    /// </summary>
    private async Task<Seeded> SeedAsync(Guid facilityId, Guid patientId, string fullName, Guid practitionerId, Guid storeId)
    {
        var now = DateTimeOffset.UtcNow;
        var admissionId = Guid.CreateVersion7();
        var entry = new PharmacyQueueEntry
        {
            FacilityId = facilityId,
            PrescriptionId = Guid.CreateVersion7(),
            PrescriptionNumber = "RXVIP" + Digits(9),
            PatientId = patientId,
            PractitionerId = practitionerId,
            SignedAt = now,
            ReceivedAt = now,
        };
        var refill = new RefillRequest
        {
            FacilityId = facilityId,
            Number = "RFVIP" + Digits(9),
            QueueEntryId = entry.Id,
            PatientId = patientId,
            Channel = RefillChannel.Staff,
            RequestedAt = now,
        };
        var indent = new WardIndent
        {
            FacilityId = facilityId,
            Number = "WIVIP" + Digits(9),
            PatientId = patientId,
            AdmissionId = admissionId,
            WardName = "General Ward",
            BedLabel = "GW-01",
            RaisedAt = now,
        };
        var issue = new IpIssue { FacilityId = facilityId, Number = "IPVIP" + Digits(9), StoreId = storeId, PatientId = patientId, AdmissionId = admissionId, IssuedAt = now };
        var sale = new PharmacySale
        {
            FacilityId = facilityId,
            InvoiceNumber = "NHVIP" + Digits(9),
            Type = SaleType.Counter,
            StoreId = storeId,
            PatientId = patientId,
            CustomerName = fullName,
            SoldAt = now,
        };
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        db.AddRange(entry, refill, indent, issue, sale);
        await db.SaveChangesAsync(Ct);
        return new Seeded(entry.PrescriptionNumber, refill.Number, admissionId, sale.Id, sale.InvoiceNumber);
    }

    /// <summary>What the user was recorded opening of the patient's record, oldest first.</summary>
    private async Task<List<string?>> AccessedAsync(string userName, Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .Where(e => e.UserName == userName && e.Category == AuditCategories.PhiAccess && e.PatientId == patientId && e.Action == "patient.accessed")
            .OrderBy(e => e.OccurredAt)
            .Select(e => e.Summary)
            .ToListAsync(Ct);
    }

    private sealed record Seeded(string PrescriptionNumber, string RefillNumber, Guid AdmissionId, Guid SaleId, string InvoiceNumber);

    private static string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(i => i == 0 ? Random.Shared.Next(1, 10) : Random.Shared.Next(10)));

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));
}
