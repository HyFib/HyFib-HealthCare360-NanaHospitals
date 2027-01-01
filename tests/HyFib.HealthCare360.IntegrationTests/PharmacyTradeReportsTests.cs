using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Sales;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Receipts;
using HyFib.HealthCare360.Modules.SupplyChain.Features.VendorAccounts;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Vendors;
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
/// The pharmacy's purchase, sales, margin and tax reports (RPT-03..21) agree with each other and with the transactions they
/// are made of. Each test works in a store (and, for the supplier ledger, a supplier) of its own, so what it adds up is only
/// what it entered: purchases less returns are the supplier ledger's purchase movement and a payment settles its invoices;
/// sales less returns are what was collected and what is still due; the GST by invoice, by rate and by HSN code add up to the
/// same totals as the invoice lines; and the margin is net sales less what the goods cost when they were sold, which a later
/// change of the batch's rate does not move. The pharmacist, the front office and the hospital administrator may open and
/// download all of them, the Schedule H register and the patient-wise sales included; no one else may.
/// </summary>
public sealed class PharmacyTradeReportsTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Period => $"period=custom&from={server.Today.AddDays(-2):yyyy-MM-dd}&to={server.Today:yyyy-MM-dd}";

    [Fact]
    public async Task Purchases_less_returns_are_the_supplier_ledgers_purchase_movement_and_a_payment_settles_its_invoices()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var checker = await server.SignInAsync(HospitalServer.Users.Admin);
        var accountant = await server.SignInAsync(HospitalServer.Users.Accountant);
        var store = await SupplyStock.NewStoreAsync(admin, "Report store");
        var item = await SupplyStock.NewMedicineAsync(admin, "Cefazolin 1 g");
        var vendor = await NewVendorAsync(admin);
        var lotA = $"LA{SupplyStock.Letters(6)}";
        var lotB = $"LB{SupplyStock.Letters(6)}";

        // Two supplier invoices: 10 vials at ₹80 and 6 at ₹80, 5% GST, MRP ₹120. Two vials of the first lot go back.
        var invoiceA = await SupplyStock.ReceiveAsync(server, admin, store, item, vendor, lotA, 10m);
        var invoiceB = await SupplyStock.ReceiveAsync(server, admin, store, item, vendor, lotB, 6m);
        var batch = (await SupplyStock.BatchesAsync(server, store, item)).Single(b => b.BatchNumber == lotA);
        var asked = await admin.PostAsync<ApprovalRequestDto>("/api/v1/purchase/debit-notes",
            new RaiseDebitNoteRequest(vendor, store, null, null, "Damaged in transit", [new DebitNoteLineInput(batch.Id, 2m)]));
        await GoodsReceipts.ApproveAsync(checker, asked.Id);

        // The supplier's account opened at ₹1,000 owed yesterday; ₹700 is paid, ₹400 of it against the first invoice.
        await admin.PutAsync<JsonElement>($"/api/v1/purchase/opening-balances/{vendor}", new SaveOpeningBalanceRequest(server.Today.AddDays(-1), 1000m, "Brought forward", null));
        var paid = await accountant.PostAsync<JsonElement>("/api/v1/purchase/payments", new RecordVendorPaymentRequest(
            vendor, server.Today, VendorPaymentMode.BankTransfer, "UTR" + SupplyStock.Letters(8), 700m, null, [new VendorPaymentAllocationInput(invoiceA.Id, 400m)]));
        paid.GetProperty("advance").GetDecimal().ShouldBe(300m);
        var open = await accountant.GetAsync<List<OpenInvoiceDto>>($"/api/v1/purchase/vendors/{vendor}/open-invoices");
        open.Single(i => i.GoodsReceiptId == invoiceA.Id).Outstanding.ShouldBe(invoiceA.NetAmount - 400m);

        var scope = $"{Period}&storeId={store}&vendorId={vendor}";
        var register = await RunAsync(admin, "purchase-register", scope);
        var returns = await RunAsync(admin, "purchase-return-register", scope);
        var ledger = await RunAsync(admin, "supplier-ledger", $"{Period}&vendorId={vendor}");

        var purchases = register.Total("total");
        var returned = returns.Total("total");
        register.Rows.Count.ShouldBe(2);
        purchases.ShouldBe(invoiceA.NetAmount + invoiceB.NetAmount);
        returned.ShouldBeGreaterThan(0m);

        // Purchases less returns are what the ledger moved for them; the payment is its own line; the balance runs from the opening.
        ledger.Sum("credit", "kind", "Purchase").ShouldBe(purchases);
        ledger.Sum("debit", "kind", "Purchase return").ShouldBe(returned);
        (ledger.Sum("credit", "kind", "Purchase") - ledger.Sum("debit", "kind", "Purchase return")).ShouldBe(purchases - returned);
        ledger.Sum("debit", "kind", "Payment").ShouldBe(700m);
        ledger.Money(ledger.Rows.Last(), "balance").ShouldBe(1000m + purchases - returned - 700m);
        ledger.Figure("owed").ShouldBe(1000m + purchases - returned - 700m);
        ledger.Text(ledger.Rows[0], "kind").ShouldBe("Balance brought forward");

        // The payment report names the invoice it settled and what was left as an advance.
        var payments = await RunAsync(admin, "supplier-payments", $"{Period}&vendorId={vendor}");
        var payment = payments.Rows.ShouldHaveSingleItem();
        (payments.Money(payment, "amount"), payments.Money(payment, "allocated"), payments.Money(payment, "advance")).ShouldBe((700m, 400m, 300m));

        // The same invoices line by line, item by item, and as a margin: each adds up to the register.
        var detailed = await RunAsync(admin, "detailed-purchase", $"{scope}&itemId={item}");
        detailed.Rows.Count.ShouldBe(2);
        (detailed.Total("taxable"), detailed.Total("cgst"), detailed.Total("sgst"), detailed.Total("igst"), detailed.Total("total"))
            .ShouldBe((register.Total("taxable"), register.Total("cgst"), register.Total("sgst"), register.Total("igst"), purchases - register.Total("roundOff")));
        var consolidated = await RunAsync(admin, "consolidated-purchase-list", $"{scope}&itemId={item}");
        var consolidatedRow = consolidated.Rows.ShouldHaveSingleItem();
        (consolidated.Money(consolidatedRow, "quantity"), consolidated.Money(consolidatedRow, "taxable")).ShouldBe((16m, register.Total("taxable")));
        var receipts = await RunAsync(admin, "goods-receipt-register", scope);
        receipts.Rows.Count.ShouldBe(2);
        receipts.Total("quantity").ShouldBe(16m);
        var margin = await RunAsync(admin, "purchase-margin-by-invoice", scope);
        margin.Total("purchase").ShouldBe(register.Total("taxable"));
        margin.Total("mrpValue").ShouldBe(Math.Round(16m * 120m / 1.05m, 2, MidpointRounding.AwayFromZero), 0.011m);
        margin.Total("margin").ShouldBe(margin.Total("mrpValue") - margin.Total("purchase"), 0.011m);

        // The tax registers read the same invoices and the debit note.
        var purchaseTax = await RunAsync(admin, "purchase-tax", scope);
        purchaseTax.Rows.Count.ShouldBe(3);
        purchaseTax.Total("taxable").ShouldBe(register.Total("taxable") - returns.Total("taxable"));
        purchaseTax.Total("tax").ShouldBe(register.Total("cgst") + register.Total("sgst") + register.Total("igst") - returns.Total("cgst") - returns.Total("sgst") - returns.Total("igst"));
    }

    [Fact]
    public async Task Gst_charged_on_the_transportation_is_in_the_receipt_and_in_every_tax_report()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var checker = await server.SignInAsync(HospitalServer.Users.Admin);
        var store = await SupplyStock.NewStoreAsync(admin, "Transport store");
        var item = await SupplyStock.NewMedicineAsync(admin, "Cefazolin 1 g");
        var vendor = await SupplyStock.VendorAsync(admin, "VEN-SBPD");

        // Ten vials at ₹80 with GST at 5% (₹800 and ₹40); ₹200 of transportation with GST at 18% on one bill, without it on the other.
        CreateGoodsReceiptRequest Bill(decimal gst) => new(
            vendor, store, null, $"INV-{SupplyStock.Letters(10)}", server.Today, server.Today, null,
            [new GoodsReceiptLineInput(item, null, $"TR{SupplyStock.Letters(6)}", null, server.Today.AddYears(2), 10m, 0m, 80m, 120m, 0m, 5m, AcceptShortExpiry: false)],
            SendForApproval: true, TransportAmount: 200m, TransportGstRate: gst);
        var with = await admin.PostAsync<GoodsReceiptCreated>(GoodsReceipts.Path, Bill(18m));
        var without = await admin.PostAsync<GoodsReceiptCreated>(GoodsReceipts.Path, Bill(0m));
        (with.NetAmount, without.NetAmount).ShouldBe((1_076m, 1_040m));

        // Who posts it is told what was charged and at what rate.
        async Task<string> ToldAsync(GoodsReceiptCreated bill) =>
            (await checker.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{bill.ApprovalId}")).Details.Single(d => d.Label == "Transportation, in the total").Value;
        (await ToldAsync(with)).ShouldContain("GST at 18 %");
        (await ToldAsync(without)).ShouldContain("without GST");
        await GoodsReceipts.ApproveAsync(checker, with.ApprovalId.ShouldNotBeNull());
        await GoodsReceipts.ApproveAsync(checker, without.ApprovalId.ShouldNotBeNull());
        var saved = await admin.GetAsync<GoodsReceiptDetail>($"{GoodsReceipts.Path}/{with.Id}");
        (saved.TaxableAmount, saved.CgstAmount + saved.SgstAmount + saved.IgstAmount, saved.TransportAmount, saved.TransportGstRate, saved.TransportGstAmount)
            .ShouldBe((800m, 76m, 200m, 18m, 36m));

        // The same by invoice, by rate and by HSN code, where it has a row of its own; the one without GST is in none of them.
        var scope = $"{Period}&storeId={store}";
        foreach (var view in new[] { "invoice", "rate", "hsn" })
        {
            var tax = await RunAsync(admin, "purchase-tax", $"{scope}&groupBy={view}");
            (tax.Total("taxable"), tax.Total("tax")).ShouldBe((1_800m, 116m), view);
        }

        var hsn = await RunAsync(admin, "purchase-tax", $"{scope}&groupBy=hsn");
        var transport = hsn.Rows.Single(r => hsn.Text(r, "hsn") == "Transportation");
        (hsn.Text(transport, "uqc"), hsn.Money(transport, "rate"), hsn.Money(transport, "taxable"), hsn.Money(transport, "tax")).ShouldBe(("NA", 18m, 200m, 36m));
        (await RunAsync(admin, "gst-report", scope)).Total("inTax").ShouldBe(116m);
        var register = await RunAsync(admin, "purchase-register", scope);
        (register.Total("taxable"), register.Total("transport"), register.Total("total")).ShouldBe((1_600m, 400m, 2_116m));

        // A rate that is no GST rate is refused.
        using var refused = await admin.SendRawAsync(HttpMethod.Post, GoodsReceipts.Path, Bill(17m));
        refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Sales_less_returns_are_collections_and_what_is_due_and_the_gst_and_the_margin_add_up()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var second = await server.SignInAsync(HospitalServer.Users.SecondPharmacist);
        var accountant = await server.SignInAsync(HospitalServer.Users.Accountant);
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var store = await SupplyStock.NewStoreAsync(admin, "Sales report store");
        var medicine = await OwnMedicine.OnTheShelfAsync(server, pharmacist, tablets: 50m, mrp: 32m, storeId: store);
        var patient = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Meena", "Reportwise" + SupplyStock.Letters(6), isVip: false);

        // A cash sale of 3, a credit sale of 5 to a registered patient (₹100 paid, the rest on credit), and a UPI sale of 4.
        var cash = await SellAsync(pharmacist, medicine, null, 3m, [new SalePayment(PaymentMode.Cash, 96m, null)]);
        var credit = await SellAsync(pharmacist, medicine, patient.Id, 5m, [new SalePayment(PaymentMode.Cash, 100m, null), new SalePayment(PaymentMode.Credit, 60m, null)]);
        var upi = await SellAsync(pharmacist, medicine, null, 4m, [new SalePayment(PaymentMode.Upi, 128m, Random.Shared.NextInt64(100_000_000_000, 999_999_999_999).ToString())]);

        // One unit of the credit sale comes back (set against what is due) and one of the UPI sale (paid back, approved by the accountant).
        var creditLine = (await pharmacist.GetAsync<PharmacySaleDetail>($"/api/v1/pharmacy/sales/{credit.Id}")).Items.Single();
        await ReturnAsync(second, accountant, credit.Id, creditLine.Id);
        var upiLine = (await pharmacist.GetAsync<PharmacySaleDetail>($"/api/v1/pharmacy/sales/{upi.Id}")).Items.Single();
        await ReturnAsync(second, accountant, upi.Id, upiLine.Id);

        var scope = $"{Period}&storeId={store}";
        var sales = await RunAsync(admin, "sales-register", scope);
        var returns = await RunAsync(admin, "sales-return-register", scope);
        var collection = await RunAsync(admin, "sales-collection", scope);
        sales.Rows.Count.ShouldBe(3);
        returns.Rows.Count.ShouldBe(2);

        // Sales less returns = collected + still due: on every invoice, and so in total; the collection report agrees.
        sales.Rows.ShouldAllBe(r => sales.Money(r, "net") - sales.Money(r, "returned") == sales.Money(r, "collected") + sales.Money(r, "due"));
        (sales.Total("net") - sales.Total("returned")).ShouldBe(sales.Total("collected") + sales.Total("due"));
        sales.Total("returned").ShouldBe(returns.Total("refund"));
        sales.Total("due").ShouldBe(60m - 32m);
        collection.Total("net").ShouldBe(sales.Total("collected"));
        collection.Total("credit").ShouldBe(60m);

        // The lines add up to the invoices; the tax registers are the same by invoice, by GST rate and by HSN code.
        var lines = await RunAsync(admin, "detailed-sales", $"{scope}&itemId={medicine.ItemId}");
        var byProduct = await RunAsync(admin, "sales-by-product", $"{scope}&itemId={medicine.ItemId}");
        (lines.Total("taxable"), lines.Total("cgst"), lines.Total("sgst"), lines.Total("net"))
            .ShouldBe((sales.Total("taxable"), sales.Total("cgst"), sales.Total("sgst"), sales.Total("net") - sales.Total("roundOff")));
        byProduct.Total("net").ShouldBe(byProduct.Total("sold") - byProduct.Total("returned"));
        byProduct.Total("net").ShouldBe(10m);

        var invoiceTax = await RunAsync(admin, "sales-tax", scope);
        var rateTax = await RunAsync(admin, "sales-tax", $"{scope}&groupBy=rate");
        var hsnTax = await RunAsync(admin, "sales-tax", $"{scope}&groupBy=hsn");
        invoiceTax.Rows.Count.ShouldBe(5);
        invoiceTax.Total("taxable").ShouldBe(sales.Total("taxable") - returns.Total("taxable"));
        invoiceTax.Total("tax").ShouldBe(sales.Total("cgst") + sales.Total("sgst") + sales.Total("igst") - returns.Total("cgst") - returns.Total("sgst") - returns.Total("igst"));
        foreach (var other in new[] { rateTax, hsnTax })
        {
            (other.Total("taxable"), other.Total("cgst"), other.Total("sgst"), other.Total("igst"), other.Total("tax"), other.Total("value"))
                .ShouldBe((invoiceTax.Total("taxable"), invoiceTax.Total("cgst"), invoiceTax.Total("sgst"), invoiceTax.Total("igst"), invoiceTax.Total("tax"), invoiceTax.Total("value")));
        }

        // The HSN summary reports the item in its own unit (a tablet is TBS), never in a blanket NOS, with what was kept.
        var hsn = hsnTax.Rows.ShouldHaveSingleItem();
        (hsnTax.Text(hsn, "hsn"), hsnTax.Text(hsn, "uqc"), hsnTax.Money(hsn, "rate"), hsnTax.Money(hsn, "quantity")).ShouldBe(("300490", "TBS", 5m, 10m));

        // GST against the purchase of the batch: output and input tax by rate.
        var purchaseTax = await RunAsync(admin, "purchase-tax", scope);
        var gst = await RunAsync(admin, "gst-report", scope);
        gst.Total("outTax").ShouldBe(invoiceTax.Total("tax"));
        gst.Total("inTax").ShouldBe(purchaseTax.Total("tax"));
        gst.Total("net").ShouldBe(gst.Total("outTax") - gst.Total("inTax"));
        var gstByHsn = await RunAsync(admin, "gst-report", $"{scope}&groupBy=hsn");
        (gstByHsn.Total("outTax"), gstByHsn.Total("inTax")).ShouldBe((gst.Total("outTax"), gst.Total("inTax")));
        gstByHsn.Text(gstByHsn.Rows.Single(), "uqc").ShouldBe("TBS");

        // Margin = net sales less what the goods cost: ten units at the ₹16 the batch cost, and the same by day and by product.
        var byDay = await RunAsync(admin, "pharmacy-sales-margin", $"{scope}&groupBy=day");
        var marginByProduct = await RunAsync(admin, "sales-margin-by-product", $"{scope}&itemId={medicine.ItemId}");
        marginByProduct.Total("cost").ShouldBe(160m);
        marginByProduct.Total("margin").ShouldBe(marginByProduct.Total("taxable") - marginByProduct.Total("cost"));
        marginByProduct.Total("taxable").ShouldBe(invoiceTax.Total("taxable"), 0.02m);
        (byDay.Total("cost"), byDay.Total("margin")).ShouldBe((marginByProduct.Total("cost"), marginByProduct.Total("margin")));

        // The batch's rate changes afterwards (its cost is not fixed); the margin of what was sold does not.
        await using (var db = server.Services.CreateAsyncScope())
        {
            var context = db.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var batch = await context.Set<StockBatch>().IgnoreQueryFilters().SingleAsync(b => b.Id == medicine.Batch.BatchId, Ct);
            batch.PurchaseRate = 99m;
            await context.SaveChangesAsync(Ct);
        }

        var after = await RunAsync(admin, "sales-margin-by-product", $"{scope}&itemId={medicine.ItemId}");
        (after.Total("cost"), after.Total("margin")).ShouldBe((marginByProduct.Total("cost"), marginByProduct.Total("margin")));
    }

    [Fact]
    public async Task The_schedule_h_register_carries_the_rule_65_record_and_is_audited_for_each_patient()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var store = await SupplyStock.NewStoreAsync(admin, "Schedule H store");
        var medicine = await OwnMedicine.OnTheShelfAsync(server, pharmacist, tablets: 20m, storeId: store, schedule: DrugSchedule.H);
        var patient = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Kamala", "Ruleheld" + SupplyStock.Letters(6), isVip: false);
        var prescription = new ExternalPrescription("Dr. Kavitha Rao", "TNMC 54321", server.Today.AddDays(-1), "RX-" + SupplyStock.Letters(5));
        await using (var db = server.Services.CreateAsyncScope())
        {
            var context = db.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var row = await context.Set<Patient>().IgnoreQueryFilters().SingleAsync(p => p.Id == patient.Id, Ct);
            row.Address = new Address { Line1 = "14 Lake View Road", City = "Coimbatore", State = "Tamil Nadu", PinCode = "641001" };
            await context.SaveChangesAsync(Ct);
        }

        var sold = await pharmacist.PostAsync<PharmacySaleCreated>("/api/v1/pharmacy/sales/counter", new CounterSaleRequest(
            store, patient.Id, null, null, prescription, [new CounterSaleLine(medicine.ItemId, 2m, medicine.Batch.BatchId)], 0m, [new SalePayment(PaymentMode.Cash, 64m, null)], false));

        var drugName = (await pharmacist.GetAsync<PharmacySaleDetail>($"/api/v1/pharmacy/sales/{sold.Id}")).Items.Single().ItemName;

        var scope = $"{Period}&storeId={store}";
        var register = await RunAsync(pharmacist, "schedule-h-register", scope);
        var line = register.Rows.ShouldHaveSingleItem();
        register.Text(line, "document").ShouldBe(sold.InvoiceNumber);
        register.Text(line, "patient").ShouldBe(patient.FullName);
        register.Text(line, "address").ShouldBe("14 Lake View Road, Coimbatore, Tamil Nadu, 641001");
        (register.Text(line, "prescriber"), register.Text(line, "registration"), register.Text(line, "drug")).ShouldBe(("Dr. Kavitha Rao", "TNMC 54321", drugName));
        (register.Text(line, "batch"), register.Money(line, "quantity")).ShouldBe((medicine.Batch.BatchNumber, 2m));

        // The register's CSV carries the same record, and the patient-wise sales report names the patient.
        using (var export = await pharmacist.SendRawAsync(HttpMethod.Get, $"/api/v1/pharmacy/registers/schedule-h/export?storeId={store}"))
        {
            export.StatusCode.ShouldBe(HttpStatusCode.OK);
            var csv = await export.Content.ReadAsStringAsync(Ct);
            csv.ShouldContain("Patient address");
            csv.ShouldContain("Prescriber reg. no.");
            csv.ShouldContain("14 Lake View Road");
            csv.ShouldContain("TNMC 54321");
        }

        var byPatient = await RunAsync(pharmacist, "sales-patient-wise", scope);
        var patientRow = byPatient.Rows.ShouldHaveSingleItem();
        (byPatient.Text(patientRow, "uhid"), byPatient.Text(patientRow, "patient"), byPatient.Money(patientRow, "sales")).ShouldBe((patient.Uhid, patient.FullName, sold.NetAmount));

        // The pharmacy sales report, in the form the hospital keeps on paper, lists the bill's medicine with its schedule.
        var listed = await RunAsync(pharmacist, "pharmacy-sales-report", scope);
        listed.Columns.Select(c => c.Key).ShouldBe(["serial", "bill", "date", "doctor", "patient", "drug", "quantity", "batch", "expiry", "manufacturer", "schedule"]);
        var billed = listed.Rows.ShouldHaveSingleItem();
        (listed.Money(billed, "serial"), listed.Text(billed, "bill"), listed.Text(billed, "doctor"), listed.Text(billed, "patient")).ShouldBe((1m, sold.InvoiceNumber, "Dr. Kavitha Rao", patient.FullName));
        (listed.Text(billed, "drug"), listed.Money(billed, "quantity"), listed.Text(billed, "batch"), listed.Text(billed, "schedule")).ShouldBe((drugName, 2m, medicine.Batch.BatchNumber, "H"));
        using (var file = await pharmacist.SendRawAsync(HttpMethod.Get, $"/api/v1/analytics/reports/pharmacy-sales-report/export?format=csv&{scope}"))
        {
            file.StatusCode.ShouldBe(HttpStatusCode.OK);
            (await file.Content.ReadAsStringAsync(Ct)).ShouldContain("Pharmacist sign");
        }

        // Opening them is audited as access to the patient they list.
        await using var scopeAudit = server.Services.CreateAsyncScope();
        var viewed = await scopeAudit.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .Where(e => e.PatientId == patient.Id && e.Category == AuditCategories.PhiAccess && e.Action == "patient.accessed" && e.EntityType == "Report")
            .Select(e => e.Summary)
            .ToListAsync(Ct);
        viewed.ShouldContain(s => s!.Contains("Schedule H register", StringComparison.Ordinal));
        viewed.ShouldContain(s => s!.Contains("patient wise", StringComparison.Ordinal));
        viewed.ShouldContain(s => s!.Contains("Pharmacy sales report", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_pharmacist_the_front_office_and_the_hospital_administrator_open_and_download_every_pharmacy_report_and_no_one_else_does()
    {
        var all = new[]
        {
            "purchase-register", "purchase-return-register", "consolidated-purchase-list", "supplier-payments", "supplier-ledger", "goods-receipt-register", "detailed-purchase",
            "sales-register", "sales-return-register", "sales-collection", "sales-by-product", "pharmacy-sales-report", "schedule-h-register", "sales-patient-wise", "detailed-sales",
            "pharmacy-sales-margin", "sales-margin-by-product", "purchase-margin-by-invoice", "gst-report", "sales-tax", "purchase-tax",
        };
        // Each of them opens every report and downloads it: across the three of them, every report in Excel, CSV and PDF.
        string[] users = [HospitalServer.Users.Pharmacist, HospitalServer.Users.FrontOffice, HospitalServer.Users.HospitalAdmin];
        for (var person = 0; person < users.Length; person++)
        {
            var user = users[person];
            var client = await server.SignInAsync(user);
            var listed = await ListedAsync(client);
            for (var report = 0; report < all.Length; report++)
            {
                var id = all[report];
                listed.ShouldContain(id, $"{user} should be offered {id}");
                using var run = await client.SendRawAsync(HttpMethod.Get, $"/api/v1/analytics/reports/{id}/run?{Period}&pageSize=50");
                run.StatusCode.ShouldBe(HttpStatusCode.OK, $"{user} running {id}: {await run.Content.ReadAsStringAsync(Ct)}");
                await ReportDownloads.ShouldDownloadAsync(client, user, id, Period, ReportDownloads.Rotating(person, report));
            }
        }

        // The accountant reads the books, not the patients in them; a doctor, a nurse and a cashier have no pharmacy reports.
        var accountant = await server.SignInAsync(HospitalServer.Users.Accountant);
        var accountantReports = await ListedAsync(accountant);
        accountantReports.ShouldContain("purchase-register");
        accountantReports.ShouldNotContain("schedule-h-register");
        accountantReports.ShouldNotContain("sales-patient-wise");
        accountantReports.ShouldNotContain("pharmacy-sales-report");
        foreach (var id in new[] { "pharmacy-sales-report", "schedule-h-register", "sales-patient-wise" })
        {
            using var refused = await accountant.SendRawAsync(HttpMethod.Get, $"/api/v1/analytics/reports/{id}/run?{Period}");
            refused.StatusCode.ShouldBeOneOf(HttpStatusCode.Forbidden, HttpStatusCode.NotFound);
            await ReportDownloads.ShouldBeRefusedAsync(accountant, HospitalServer.Users.Accountant, id, Period);
        }

        foreach (var user in new[] { HospitalServer.Users.Doctor, HospitalServer.Users.Nurse, HospitalServer.Users.Cashier })
        {
            var client = await server.SignInAsync(user);
            foreach (var id in all)
            {
                using var refused = await client.SendRawAsync(HttpMethod.Get, $"/api/v1/analytics/reports/{id}/run?{Period}");
                refused.StatusCode.ShouldBeOneOf([HttpStatusCode.Forbidden, HttpStatusCode.NotFound], $"{user} running {id}");
                await ReportDownloads.ShouldBeRefusedAsync(client, user, id, Period);
            }
        }
    }

    private async Task<Guid> NewVendorAsync(ApiClient admin) =>
        (await admin.PostAsync<JsonElement>("/api/v1/purchase/vendors", new SaveVendorRequest(
            $"VR-{SupplyStock.Letters(8)}", $"Report Distributors {SupplyStock.Letters(5)}", null, null, $"DL-{SupplyStock.Letters(8)}", server.Today.AddYears(2), null, null, null, null, 30, 4m, null, true, null)))
        .GetProperty("id").GetGuid();

    private static Task<PharmacySaleCreated> SellAsync(ApiClient seller, OwnMedicine medicine, Guid? patientId, decimal units, SalePayment[] payments) =>
        seller.PostAsync<PharmacySaleCreated>("/api/v1/pharmacy/sales/counter", new CounterSaleRequest(
            medicine.StoreId, patientId, patientId is null ? "Walk-in customer" : null, null, null, [new CounterSaleLine(medicine.ItemId, units, medicine.Batch.BatchId)], 0m, payments, false));

    /// <summary>One unit of the line goes back to the shelf; a refund that needs a second signature is approved by the accountant.</summary>
    private static async Task ReturnAsync(ApiClient pharmacist, ApiClient approver, Guid saleId, Guid saleItemId)
    {
        var path = $"/api/v1/pharmacy/sales/{saleId}/returns";
        using var response = await pharmacist.SendRawAsync(HttpMethod.Post, path, new SaleReturnRequest([new SaleReturnLine(saleItemId, 1m, true)], "One strip back"));
        if (response.StatusCode == HttpStatusCode.Accepted)
        {
            await MakerChecker.ApproveAsync(approver, await ApiClient.ReadAsync<ApprovalRequestDto>(response, HttpMethod.Post, path));
            return;
        }

        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
    }

    private static async Task<List<string?>> ListedAsync(ApiClient client) =>
        (await client.GetAsync<JsonElement>("/api/v1/analytics/reports")).GetProperty("reports").EnumerateArray().Select(r => r.GetProperty("id").GetString()).ToList();

    private static async Task<Run> RunAsync(ApiClient client, string reportId, string query) =>
        await client.GetAsync<Run>($"/api/v1/analytics/reports/{reportId}/run?{query}&pageSize=500");

    private sealed record Column(string Key, string Label);

    private sealed record Headline(string Key, JsonElement Value);

    private sealed record Run(List<Column> Columns, List<JsonElement[]> Rows, JsonElement[]? Totals, List<Headline> Summary)
    {
        private int Index(string key) => Columns.FindIndex(c => c.Key == key) is var i and >= 0 ? i : throw new InvalidOperationException($"No column {key}.");

        public decimal Money(JsonElement[] row, string key) => row[Index(key)].GetDecimal();

        public string? Text(JsonElement[] row, string key) => row[Index(key)].ValueKind == JsonValueKind.Null ? null : row[Index(key)].GetString();

        public decimal Total(string key) => Totals![Index(key)].ValueKind == JsonValueKind.Null ? 0m : Totals[Index(key)].GetDecimal();

        public decimal Figure(string key) => Summary.Single(f => f.Key == key).Value.GetDecimal();

        public decimal Sum(string key, string whereKey, string equals) => Rows.Where(r => Text(r, whereKey) == equals).Sum(r => Money(r, key));
    }

}
