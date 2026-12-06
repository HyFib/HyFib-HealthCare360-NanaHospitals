using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Integrations.Domain;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Gateway;
using HyFib.HealthCare360.Modules.Billing.Features.Portal;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.Scheduling.Domain;
using HyFib.HealthCare360.Modules.Scheduling.Features.Availability;
using HyFib.HealthCare360.Modules.Scheduling.Features.Portal;
using HyFib.HealthCare360.Modules.Scheduling.Services;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Where the gateway's own payment page sends the patient back, the portal asks the server which payment was started last
/// (PP-03, PortalPaymentEndpoints), and keeps nothing about it in the browser. The answer is the bill with its gateway
/// order, or the appointment, whichever the patient's number started last: not a payment started more than an hour ago,
/// not one of another number's patients, and not a link the counter sent (that patient is thanked, and the gateway's
/// webhook records the payment).
/// </summary>
public sealed class PortalReturnFromGatewayTests(HospitalServer server)
{
    private const string Latest = "/api/v1/portal/payments/latest";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Is_the_bill_or_the_appointment_whose_payment_the_number_started_last()
    {
        await using var gateway = await BookingPaidTwiceTests.PaymentsToSimulatorAsync(server);
        var family = await FamilyAsync();
        (await LatestAsync(family.Portal)).ShouldBeNull("nothing was started yet");

        var bill = await BillAsync(family.PatientId);
        var first = await family.Portal.PostAsync<PortalPaymentOrder>($"/api/v1/portal/bills/{bill}/pay");
        (await LatestAsync(family.Portal)).ShouldBe((PortalPaymentKind.Bill, bill, first.Id, null));

        var booking = await BookOnlineAsync(family);
        (await LatestAsync(family.Portal)).ShouldBe((PortalPaymentKind.Appointment, null, null, booking.Id), "the booking's payment, started at booking");

        var again = await family.Portal.PostAsync<PortalPaymentOrder>($"/api/v1/portal/bills/{bill}/pay");
        (await LatestAsync(family.Portal)).ShouldBe((PortalPaymentKind.Bill, bill, again.Id, null), "the bill's new order");

        // The patient left the booking's checkout unpaid and starts its payment again ("Pay now").
        await BookingPaidTwiceTests.SetSimulatorAsync(server, booking.OrderId, SimulatorTransactionStatus.Created);
        await family.Portal.PostAsync<PaymentCheckout>($"/api/v1/portal/appointments/{booking.Id}/payment");
        (await LatestAsync(family.Portal)).ShouldBe((PortalPaymentKind.Appointment, null, null, booking.Id));
    }

    [Fact]
    public async Task Is_none_once_the_payment_was_started_more_than_an_hour_ago()
    {
        await using var gateway = await BookingPaidTwiceTests.PaymentsToSimulatorAsync(server);
        var family = await FamilyAsync();
        var booking = await BookOnlineAsync(family);

        await StartedAgoAsync(booking.Id, TimeSpan.FromMinutes(59));
        (await LatestAsync(family.Portal)).ShouldBe((PortalPaymentKind.Appointment, null, null, booking.Id), "59 minutes ago is within the hour");
        await StartedAgoAsync(booking.Id, TimeSpan.FromMinutes(61));
        (await LatestAsync(family.Portal)).ShouldBeNull("the booking's payment was started more than an hour ago");

        var bill = await BillAsync(family.PatientId);
        var order = await family.Portal.PostAsync<PortalPaymentOrder>($"/api/v1/portal/bills/{bill}/pay");
        (await LatestAsync(family.Portal)).ShouldBe((PortalPaymentKind.Bill, bill, order.Id, null));
        await OrderedAgoAsync(order.Id, TimeSpan.FromMinutes(61));
        (await LatestAsync(family.Portal)).ShouldBeNull("the bill's order was made more than an hour ago too");
    }

    [Fact]
    public async Task Is_never_another_numbers_payment_or_a_link_the_counter_sent()
    {
        await using var gateway = await BookingPaidTwiceTests.PaymentsToSimulatorAsync(server);
        var mine = await FamilyAsync();
        var theirs = await FamilyAsync();
        var myBill = await BillAsync(mine.PatientId);
        var theirBill = await BillAsync(theirs.PatientId);

        await theirs.Portal.PostAsync<PortalPaymentOrder>($"/api/v1/portal/bills/{theirBill}/pay");
        await BookOnlineAsync(theirs);
        (await LatestAsync(mine.Portal)).ShouldBeNull("another number's payments are not this number's");

        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        await billing.PostAsync<GatewayOrderDto>("/api/v1/billing/payment-links", new CreatePaymentLinkRequest(myBill, null, null, false, false));
        (await LatestAsync(mine.Portal)).ShouldBeNull("a link the counter sent was not started in the portal");

        // The staff app's address does not serve the portal's API at all (ListenerPaths, ASVS V3.5.4).
        using var staff = await billing.SendRawAsync(HttpMethod.Get, Latest);
        staff.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    /// <summary>What the portal is told about the payment started last, or null when it is told there is none (204).</summary>
    private static async Task<(PortalPaymentKind, Guid?, Guid?, Guid?)?> LatestAsync(ApiClient portal)
    {
        using var response = await portal.SendRawAsync(HttpMethod.Get, Latest);
        var body = await response.Content.ReadAsStringAsync(Ct);
        if (response.StatusCode == HttpStatusCode.NoContent)
        {
            body.ShouldBeEmpty();
            return null;
        }

        response.StatusCode.ShouldBe(HttpStatusCode.OK, body);
        var payment = JsonSerializer.Deserialize<PortalStartedPayment>(body, ApiClient.Json).ShouldNotBeNull();
        payment.StartedAt.ShouldBeInRange(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddMinutes(1));
        return (payment.Kind, payment.BillId, payment.OrderRowId, payment.AppointmentId);
    }

    /// <summary>A new patient registered on a mobile number of their own, and the portal signed in with that number.</summary>
    private async Task<Family> FamilyAsync()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var phone = "8" + string.Concat(Enumerable.Range(0, 9).Select(_ => Random.Shared.Next(10)));
        var patient = await TestPatients.RegisterAsync(frontOffice, new RegisterPatientRequest(
            Title: "Ms.", FirstName: TestPatients.FirstName("Meena"), MiddleName: null, LastName: "Return" + Letters(8), Gender: Gender.Female,
            DateOfBirth: new DateOnly(1985, 1, 1).AddDays(Random.Shared.Next(365 * 20)), AgeYears: null, AgeMonths: null,
            Phone: phone, AlternatePhone: null, Email: null, Address: null, BloodGroup: null, MaritalStatus: null, GuardianName: null,
            GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null, EmergencyContactRelation: null, Occupation: null,
            Religion: null, Nationality: null, PreferredLanguage: null, Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null,
            PhotoFileId: null, IsVip: false, Notes: null, ConfirmedNotDuplicate: true, NotDuplicateReason: TestPatients.NotDuplicateReason));
        return new Family(patient.Id, await server.SignInToPortalAsync(phone));
    }

    /// <summary>A finalised bill of the patient with a balance to pay (two dressings, ₹500).</summary>
    private async Task<Guid> BillAsync(Guid patientId)
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        var bill = await AbdmInvoiceExportTests.FinalizedBillAsync(frontOffice, billing, patientId, dressings: 2);
        bill.DueAmount.ShouldBeGreaterThan(0m);
        return bill.Id;
    }

    /// <summary>The patient books the doctor's next free slot in the portal and pays online: the booking's payment starts.</summary>
    private async Task<Booking> BookOnlineAsync(Family family)
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var practitionerId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var today = server.Services.GetRequiredService<TimeProvider>().Today();
        var availability = await frontOffice.GetAsync<List<PractitionerAvailability>>(
            $"/api/v1/scheduling/slots?practitionerId={practitionerId}&from={today:yyyy-MM-dd}&to={today.AddDays(6):yyyy-MM-dd}&mode=InPerson&includeFull=false");
        var slot = availability.SelectMany(a => a.Slots).Where(s => s.Available > 0 && s.StartsAt > DateTimeOffset.UtcNow.AddHours(1)).MinBy(s => s.StartsAt)
                   ?? throw new InvalidOperationException("The doctor has no free slot in the coming week.");
        var booked = await family.Portal.PostAsync<PortalBookingResult>("/api/v1/portal/appointments", new PortalBookAppointmentRequest(
            family.PatientId, practitionerId, slot.StartsAt, AppointmentVisitType.New, IsTelehealth: false, "Cough for a week", PayOnline: true));
        return new Booking(booked.Appointment.Id, booked.Payment.ShouldNotBeNull("The training gateway takes online payments.").OrderId);
    }

    /// <summary>The booking's payment was started <paramref name="ago"/> ago.</summary>
    private async Task StartedAgoAsync(Guid appointmentId, TimeSpan ago)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var at = DateTimeOffset.UtcNow - ago;
        (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Appointment>().IgnoreQueryFilters()
            .Where(a => a.Id == appointmentId)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.PaymentStartedAt, at), Ct)).ShouldBe(1);
    }

    /// <summary>The bill's gateway order was made <paramref name="ago"/> ago.</summary>
    private async Task OrderedAgoAsync(Guid orderRowId, TimeSpan ago)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var at = DateTimeOffset.UtcNow - ago;
        (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<GatewayOrder>().IgnoreQueryFilters()
            .Where(o => o.Id == orderRowId)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.CreatedAt, at), Ct)).ShouldBe(1);
    }

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));

    private sealed record Family(Guid PatientId, ApiClient Portal);

    private sealed record Booking(Guid Id, string OrderId);
}
