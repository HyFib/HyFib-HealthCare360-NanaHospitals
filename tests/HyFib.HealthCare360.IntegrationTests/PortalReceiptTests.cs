using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Features.Charges;
using HyFib.HealthCare360.Modules.Billing.Features.Payments;
using HyFib.HealthCare360.Modules.Billing.Features.Portal;
using HyFib.HealthCare360.Modules.Billing.Features.Shifts;
using HyFib.HealthCare360.Modules.Scheduling.Domain;
using HyFib.HealthCare360.Modules.Scheduling.Features.Appointments;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Documents;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static HyFib.HealthCare360.IntegrationTests.FrontOfficeTestKit;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// PP-02 (SRS revision 2.4): the receipt for money a patient paid online before any bill, an appointment's prepayment,
/// which until then the portal never showed (it showed receipts only inside a bill). The patient finds it on the
/// appointment's page, also once the booking was moved, and under Bills among their online payments, and downloads the
/// hospital's PDF of it: the same receipt number series as the counter, with the gateway's payment reference. A receipt of
/// a patient not linked to the signed-in mobile number is refused by its id, as bills and reports are.
/// </summary>
public sealed class PortalReceiptTests(HospitalServer server)
{
    private const decimal Fee = 500m;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task PP_02_the_receipt_of_an_online_prepayment_is_on_the_appointment_and_under_bills_and_downloads_as_the_hospitals_pdf()
    {
        var desk = await server.SignInAsync(Users.FrontOffice);
        var billing = await server.SignInAsync(Users.Billing);
        var doctor = await DoctorIdAsync(server);
        var (patient, phone) = await RegisterAsync(desk, "Kaveri");
        var slots = await FreeSlotsAsync(desk, doctor, daysAhead: 25, count: 2);
        var booking = await BookAsync(desk, patient.Id, doctor, slots[0].StartsAt);
        var paymentId = await PayOnlineAsync(booking.Id, Fee);
        var advance = await EventuallyAsync(() => AdvanceAsync(paymentId), "The online payment was not receipted as the patient's advance.");

        // A payment at the counter is a receipt too, but not an online payment.
        var counter = await PayAtCounterAsync(billing, await RegistrationBillAsync(billing, patient.Id), 100m);

        var portal = await server.SignInToPortalAsync(phone);

        // Under Bills: the patient's online payments, each with its receipt number, amount and the gateway's reference.
        var listed = (await portal.GetAsync<List<PortalReceipt>>("/api/v1/portal/receipts")).ShouldHaveSingleItem();
        listed.ShouldSatisfyAllConditions(
            r => r.Id.ShouldBe(advance.ReceiptId),
            r => r.ReceiptNumber.ShouldBe(advance.ReceiptNumber),
            r => r.Purpose.ShouldBe(ReceiptPurpose.Advance),
            r => r.PatientId.ShouldBe(patient.Id),
            r => r.Amount.ShouldBe(Fee),
            r => r.PaidOnline.ShouldBeTrue(),
            r => r.PaymentReference.ShouldBe(paymentId),
            r => (r.AppointmentId, r.AppointmentNumber).ShouldBe((booking.Id, booking.Number)),
            r => (r.BillId, r.BillNumber).ShouldBe((null, null)),
            r => r.ReversedAmount.ShouldBe(0m));
        advance.ReceiptNumber[..^7].ShouldBe(counter.ReceiptNumber[..^7], "one receipt number series, the counter's ({FAC}RC{YY}{SEQ:7})");
        (await portal.GetAsync<List<PortalReceipt>>($"/api/v1/portal/receipts?patientId={patient.Id}")).Select(r => r.Id).ShouldBe([advance.ReceiptId]);

        // On the appointment's page, and on the booking it was moved to: the payment goes with a rescheduled booking.
        (await portal.GetAsync<List<PortalReceipt>>($"/api/v1/portal/receipts?appointmentId={booking.Id}")).Select(r => r.Id).ShouldBe([advance.ReceiptId]);
        var moved = await desk.PostAsync<AppointmentDetail>($"/api/v1/scheduling/appointments/{booking.Id}/reschedule",
            new RescheduleAppointmentRequest(slots[1].StartsAt, null, null, "Patient asked for a later day"));
        (await portal.GetAsync<List<PortalReceipt>>($"/api/v1/portal/receipts?appointmentId={moved.Id}")).Select(r => r.Id).ShouldBe([advance.ReceiptId]);

        // The receipt, and the hospital's PDF of it: its number, the amount, the gateway's reference and what it paid for.
        (await portal.GetAsync<PortalReceipt>($"/api/v1/portal/receipts/{advance.ReceiptId}")).ShouldBe(listed);
        var page = await PdfPageAsync(portal, $"/api/v1/portal/receipts/{advance.ReceiptId}/pdf");
        page.ShouldContain(advance.ReceiptNumber);
        page.ShouldContain("₹500.00");
        page.ShouldContain(paymentId);
        page.ShouldContain(booking.Number);
        page.ShouldContain(patient.Uhid);
        page.ShouldNotContain("Online payment (Billing)", Case.Sensitive, "who recorded it is the hospital's");
        (await AccessAuditsAsync(patient.Id)).ShouldContain(summary => summary.Contains(advance.ReceiptNumber) && summary.Contains("PDF"));

        // What the hospital keeps to itself never reaches the patient: the counter's notes on the receipt, the order id.
        var raw = await portal.Http.GetStringAsync($"/api/v1/portal/receipts/{advance.ReceiptId}", Ct);
        raw.ShouldNotContain("Online prepayment for appointment", Case.Sensitive, "the receipt's internal note");
    }

    [Fact]
    public async Task TPL_06_the_portal_receipt_prints_with_the_template_of_a_payment_receipt()
    {
        var desk = await server.SignInAsync(Users.FrontOffice);
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var doctor = await DoctorIdAsync(server);
        var (patient, phone) = await RegisterAsync(desk, "Tamarai");
        var slot = (await FreeSlotsAsync(desk, doctor, daysAhead: 27, count: 1))[0];
        var booking = await BookAsync(desk, patient.Id, doctor, slot.StartsAt);
        var paymentId = await PayOnlineAsync(booking.Id, Fee);
        var advance = await EventuallyAsync(() => AdvanceAsync(paymentId), "The online payment was not receipted as the patient's advance.");
        var portal = await server.SignInToPortalAsync(phone);
        var path = $"/api/v1/portal/receipts/{advance.ReceiptId}/pdf";
        (await PdfPageAsync(portal, path)).ShouldContain("Received (in words)", Case.Sensitive, "the amount in words prints unless the template hides it");

        // The facility's default payment receipt (receipt.payment, a type of the receipts kind): its footer line, and no
        // amount in words, as it says. A portal download prints with the default (print-templates.md).
        var tag = Guid.NewGuid().ToString("N")[..8];
        var created = await admin.PostAsync<DocumentTemplateDetail>($"/api/v1/admin/document-templates/{PrintTemplateCatalog.PaymentReceipt}/variants",
            new CreateDocumentTemplateRequest("Portal receipts " + tag, ForThisFacility: true,
                PrintTemplate.Default with { FooterText = $"Kept by the hospital {tag}", HiddenSections = [PrintTemplateCatalog.SectionAmountInWords] },
                MakeDefault: true));
        try
        {
            var page = await PdfPageAsync(portal, path);
            page.ShouldContain($"Kept by the hospital {tag}");
            page.ShouldNotContain("Received (in words)", Case.Sensitive);
            page.ShouldContain("₹500.00", customMessage: "the amount in figures always prints");
            page.ShouldContain(advance.ReceiptNumber);
        }
        finally
        {
            await admin.PostAsync<DocumentTemplateDetail>($"/api/v1/admin/document-templates/variants/{created.Variant.Id}/deactivate",
                new ChangeDocumentTemplateRequest(created.Variant.Version));
        }
    }

    [Fact]
    public async Task Authz_a_patient_is_refused_another_patients_receipt_by_its_id()
    {
        var desk = await server.SignInAsync(Users.FrontOffice);
        var billing = await server.SignInAsync(Users.Billing);
        var doctor = await DoctorIdAsync(server);
        var slots = await FreeSlotsAsync(desk, doctor, daysAhead: 26, count: 2);

        var (mine, myPhone) = await RegisterAsync(desk, "Meenakshi");
        var myBooking = await BookAsync(desk, mine.Id, doctor, slots[0].StartsAt);
        var myPayment = await PayOnlineAsync(myBooking.Id, Fee);
        var myAdvance = await EventuallyAsync(() => AdvanceAsync(myPayment), "My payment was not receipted.");

        var (theirs, _) = await RegisterAsync(desk, "Ponni");
        var theirBooking = await BookAsync(desk, theirs.Id, doctor, slots[1].StartsAt);
        var theirPayment = await PayOnlineAsync(theirBooking.Id, Fee);
        var theirAdvance = await EventuallyAsync(() => AdvanceAsync(theirPayment), "Their payment was not receipted.");
        var theirCounter = await PayAtCounterAsync(billing, await RegistrationBillAsync(billing, theirs.Id), 100m);

        var portal = await server.SignInToPortalAsync(myPhone);

        (await portal.GetAsync<List<PortalReceipt>>("/api/v1/portal/receipts")).Select(r => r.Id).ShouldBe([myAdvance.ReceiptId]);
        foreach (var path in new[]
                 {
                     $"/api/v1/portal/receipts/{theirAdvance.ReceiptId}",
                     $"/api/v1/portal/receipts/{theirAdvance.ReceiptId}/pdf",
                     $"/api/v1/portal/receipts/{theirCounter.Id}",
                     $"/api/v1/portal/receipts/{theirCounter.Id}/pdf",
                     $"/api/v1/portal/receipts?patientId={theirs.Id}",
                     $"/api/v1/portal/receipts?appointmentId={theirBooking.Id}",
                 })
        {
            using var denied = await portal.SendRawAsync(HttpMethod.Get, path);
            var body = await denied.Content.ReadAsStringAsync(Ct);
            denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden, $"GET {path}: {body}");
            JsonDocument.Parse(body).RootElement.GetProperty("code").GetString().ShouldBe("portal.patient_denied", $"GET {path}");
            body.ShouldNotContain(theirAdvance.ReceiptNumber);
            body.ShouldNotContain(theirPayment);
        }

        using (var missing = await portal.SendRawAsync(HttpMethod.Get, $"/api/v1/portal/receipts/{Guid.CreateVersion7()}"))
        {
            missing.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }

        (await AccessAuditsAsync(theirs.Id)).ShouldNotContain(summary => summary.Contains("patient portal"), "nothing of theirs was opened");
    }

    /// <summary>
    /// The booking paid online, as the gateway's confirmation records it: an order started for it and its payment captured.
    /// Billing receipts the money as the patient's advance through the outbox. Returns the gateway's payment id.
    /// </summary>
    private async Task<string> PayOnlineAsync(Guid appointmentId, decimal amount)
    {
        var (orderId, paymentId) = ("order_" + Letters(14), "pay_" + Letters(14));
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var booking = await db.Set<Appointment>().IgnoreQueryFilters().SingleAsync(a => a.Id == appointmentId, Ct);
        var now = DateTimeOffset.UtcNow;
        booking.AttachPaymentOrder("training", orderId, now).IsSuccess.ShouldBeTrue();
        booking.MarkPaidOnline(orderId, paymentId, amount, now).IsSuccess.ShouldBeTrue();
        await db.SaveChangesAsync(Ct);
        return paymentId;
    }

    private async Task<PatientAdvance?> AdvanceAsync(string paymentId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<PatientAdvance>().IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(a => a.GatewayPaymentId == paymentId, Ct);
    }

    /// <summary>The summaries of the record accesses audited for the patient.</summary>
    private async Task<List<string>> AccessAuditsAsync(Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().IgnoreQueryFilters().AsNoTracking()
            .Where(e => e.PatientId == patientId && e.Action == "patient.accessed")
            .Select(e => e.Summary ?? "")
            .ToListAsync(Ct);
    }

    /// <summary>The page a PDF was made from, as the test renderer keeps it (the server's own PDF otherwise).</summary>
    private static async Task<string> PdfPageAsync(ApiClient portal, string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add(TestPdfRenderer.Header, TestPdfRenderer.Made);
        using var response = await portal.Http.SendAsync(request, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, $"GET {path}: {await response.Content.ReadAsStringAsync(Ct)}");
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/pdf");
        return TestPdfRenderer.PageOf(await response.Content.ReadAsByteArrayAsync(Ct));
    }

    /// <summary>The patient's registration bill (₹100, REG-NEW), finalized.</summary>
    private static async Task<BillDetail> RegistrationBillAsync(ApiClient billing, Guid patientId)
    {
        var service = (await billing.GetAsync<List<ServiceItemDto>>("/api/v1/masters/lookups/services?search=REG-NEW")).Single(s => s.Code == "REG-NEW");
        await billing.PostAsync<ChargeDto>("/api/v1/billing/charges", new PostChargeRequest(patientId, null, null, service.Id, 1m, null, null, null, null, null));
        var draft = await billing.PostAsync<BillDetail>("/api/v1/billing/bills", new CreateBillRequest(null, patientId, null));
        return await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{draft.Id}/finalize", new BillVersionRequest(draft.Version));
    }

    /// <summary>The patient pays <paramref name="amount"/> of the bill by UPI at the billing desk's counter.</summary>
    private static async Task<ReceiptDto> PayAtCounterAsync(ApiClient billing, BillDetail bill, decimal amount)
    {
        using (var current = await billing.SendRawAsync(HttpMethod.Get, "/api/v1/billing/shifts/current"))
        {
            if (current.StatusCode == HttpStatusCode.NoContent)
            {
                await billing.PostAsync<ShiftDto>("/api/v1/billing/shifts/open", new OpenShiftRequest("OP counter 1", OpeningFloat: 0m));
            }
        }

        return await billing.PostAsync<ReceiptDto>("/api/v1/billing/receipts", new CollectPaymentRequest(
            bill.Id, [new PaymentLineInput(PaymentMode.Upi, amount, "UTR" + string.Concat(Enumerable.Range(0, 9).Select(_ => (char)('0' + Random.Shared.Next(10)))), null, null, null, null, null)], null));
    }

    private static async Task<T> EventuallyAsync<T>(Func<Task<T?>> read, string failure)
        where T : class
    {
        for (var waited = TimeSpan.Zero; waited < TimeSpan.FromMinutes(1); waited += TimeSpan.FromSeconds(1))
        {
            if (await read() is { } value)
            {
                return value;
            }

            await Task.Delay(TimeSpan.FromSeconds(1), Ct);
        }

        throw new ShouldAssertException(failure);
    }
}
