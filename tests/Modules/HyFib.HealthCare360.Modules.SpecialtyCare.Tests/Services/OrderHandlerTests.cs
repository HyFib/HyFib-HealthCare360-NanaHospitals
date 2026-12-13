using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.BloodBank;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Dialysis;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.OperationTheatre;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Physiotherapy;
using HyFib.HealthCare360.Modules.SpecialtyCare.Services;
using HyFib.HealthCare360.Modules.SpecialtyCare.Tests.Support;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Organization;

namespace HyFib.HealthCare360.Modules.SpecialtyCare.Tests.Services;

/// <summary>
/// EMR orders become work items; the order quantity carries units of blood and prescribed physiotherapy and dialysis sessions.
/// What a department charges by itself (the theatre's time, fees, implants and consumables, a cross-match, a new dialyzer) is
/// not ordered and makes no work item.
/// </summary>
public sealed class OrderHandlerTests
{
    private static ServiceOrderPlaced Order(ServiceCategory category, string code, int quantity = 1, OrderPriority priority = OrderPriority.Routine, string? notes = null) => new(
        Guid.CreateVersion7(), Guid.CreateVersion7(), "NHORD26000042", Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(),
        Guid.CreateVersion7(), code, "Service " + code, category, priority, Guid.CreateVersion7(), notes, TestData.Now, Quantity: quantity);

    [Fact]
    public void Blood_order_quantity_is_the_number_of_units_requested()
    {
        var order = Order(ServiceCategory.BloodBank, "BB-PRBC", quantity: 3, notes: "Hb 6.2, symptomatic anaemia");

        var request = BloodOrderHandler.NewRequest(order, BloodComponentType.PRBC);

        request.UnitsRequested.ShouldBe(3);
        request.ComponentType.ShouldBe(BloodComponentType.PRBC);
        request.OrderItemId.ShouldBe(order.OrderItemId);
        request.AdmissionId.ShouldBe(order.AdmissionId);
        request.Indication.ShouldBe("Hb 6.2, symptomatic anaemia");
        request.Status.ShouldBe(BloodRequestStatus.Pending);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-2)]
    public void Blood_order_without_a_valid_quantity_requests_one_unit(int quantity) =>
        BloodOrderHandler.NewRequest(Order(ServiceCategory.BloodBank, "BB-FFP", quantity), BloodComponentType.FFP).UnitsRequested.ShouldBe(1);

    [Theory]
    [InlineData(OrderPriority.Stat, BloodRequestUrgency.Emergency)]
    [InlineData(OrderPriority.Urgent, BloodRequestUrgency.Urgent)]
    [InlineData(OrderPriority.Routine, BloodRequestUrgency.Routine)]
    public void Order_priority_maps_to_blood_request_urgency(OrderPriority priority, BloodRequestUrgency urgency) =>
        BloodOrderHandler.NewRequest(Order(ServiceCategory.BloodBank, "BB-PRBC", priority: priority), BloodComponentType.PRBC).Urgency.ShouldBe(urgency);

    [Theory]
    [InlineData("BB-WB", BloodComponentType.WholeBlood)]
    [InlineData("bb-prbc", BloodComponentType.PRBC)]
    [InlineData("BB-PLT", BloodComponentType.PlateletConcentrate)]
    [InlineData("BB-CRYO", BloodComponentType.Cryoprecipitate)]
    public void Blood_service_codes_map_to_components(string code, BloodComponentType component) =>
        BloodBankServiceCodes.ComponentFor(code).ShouldBe(component);

    [Fact]
    public void Crossmatch_order_code_is_not_a_component_request() => BloodBankServiceCodes.ComponentFor("BB-CROSSMATCH").ShouldBeNull();

    [Fact]
    public void A_blood_order_asks_for_its_component_and_a_cross_match_asks_for_no_blood()
    {
        BloodOrderHandler.ComponentRequested(Order(ServiceCategory.BloodBank, "BB-PRBC")).ShouldBe(BloodComponentType.PRBC);
        BloodOrderHandler.ComponentRequested(Order(ServiceCategory.BloodBank, BloodBankServiceCodes.CrossMatch))
            .ShouldBeNull("the blood bank charges a cross-match for each unit it cross-matches; no doctor orders one");
        BloodOrderHandler.ComponentRequested(Order(ServiceCategory.Laboratory, "BB-PRBC")).ShouldBeNull("only a blood bank order asks the blood bank for blood");
    }

    [Fact]
    public void A_cross_match_is_charged_by_the_blood_bank_and_not_ordered() =>
        new BloodBankChargeOnlyServices().Codes.Keys.ShouldBe([BloodBankServiceCodes.CrossMatch]);

    [Theory]
    [InlineData(OtServiceCodes.MajorTheatreHour)]
    [InlineData(OtServiceCodes.MinorTheatreHour)]
    [InlineData(OtServiceCodes.SurgeonFee)]
    [InlineData(OtServiceCodes.AnaesthetistFee)]
    [InlineData(OtServiceCodes.Implant)]
    [InlineData(OtServiceCodes.Consumable)]
    public void The_theatres_own_charge_ordered_as_surgery_books_no_operation(string code) =>
        SurgeryOrderHandler.Books(Order(ServiceCategory.Surgery, code)).ShouldBeFalse();

    [Fact]
    public void An_operation_ordered_goes_on_the_ot_list()
    {
        SurgeryOrderHandler.Books(Order(ServiceCategory.Surgery, "PROC-HERNIA")).ShouldBeTrue();
        SurgeryOrderHandler.Books(Order(ServiceCategory.Procedure, "PROC-HERNIA")).ShouldBeFalse("a bedside procedure is not the theatre's");
    }

    [Fact]
    public void The_theatre_charges_its_whole_tariff_and_none_of_it_is_ordered() =>
        new OtChargeOnlyServices().Codes.Keys.ShouldBe(
            [
                OtServiceCodes.MajorTheatreHour, OtServiceCodes.MinorTheatreHour, OtServiceCodes.SurgeonFee, OtServiceCodes.AnaesthetistFee,
                OtServiceCodes.Implant, OtServiceCodes.Consumable,
            ],
            ignoreOrder: true);

    [Fact]
    public void Physio_order_quantity_is_the_number_of_sessions_prescribed()
    {
        var order = Order(ServiceCategory.Physiotherapy, "PHY-IFT", quantity: 10, priority: OrderPriority.Urgent, notes: "Post TKR day 2");

        var referral = PhysioOrderHandler.NewReferral(order);

        referral.SessionsOrdered.ShouldBe(10);
        referral.Priority.ShouldBe(OrderPriority.Urgent);
        referral.Reason.ShouldBe("Post TKR day 2");
        referral.OrderItemId.ShouldBe(order.OrderItemId);
        referral.Status.ShouldBe(PhysioReferralStatus.New);
    }

    [Fact]
    public void Physio_order_without_notes_uses_the_service_name_as_reason() =>
        PhysioOrderHandler.NewReferral(Order(ServiceCategory.Physiotherapy, "PHY-SESSION")).Reason.ShouldBe("Service PHY-SESSION");

    [Fact]
    public void Dialysis_order_quantity_is_the_number_of_sessions_ordered()
    {
        var order = Order(ServiceCategory.Dialysis, "DIA-SESSION", quantity: 6, priority: OrderPriority.Urgent, notes: "  K+ 6.4, fluid overload  ");

        var request = DialysisOrderHandler.NewOrder(order);

        request.SessionsOrdered.ShouldBe(6);
        request.Priority.ShouldBe(OrderPriority.Urgent);
        request.Notes.ShouldBe("K+ 6.4, fluid overload");
        (request.OrderItemId, request.OrderNumber, request.PatientId, request.VisitId, request.AdmissionId, request.FacilityId)
            .ShouldBe((order.OrderItemId, order.OrderNumber, order.PatientId, order.VisitId, order.AdmissionId, order.FacilityId));
        (request.ServiceItemId, request.ServiceName, request.OrderedByPractitionerId, request.OrderedAt)
            .ShouldBe((order.ServiceItemId, order.ServiceName, order.OrderingPractitionerId, order.OrderedAt));
        request.Status.ShouldBe(DialysisOrderStatus.Open);
        request.StartedAt.ShouldBeNull();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Dialysis_order_without_a_valid_quantity_asks_for_one_session(int quantity) =>
        DialysisOrderHandler.NewOrder(Order(ServiceCategory.Dialysis, "DIA-SESSION", quantity)).SessionsOrdered.ShouldBe(1);

    [Fact]
    public void Dialysis_order_notes_are_kept_only_when_written_and_cut_to_their_length()
    {
        DialysisOrderHandler.NewOrder(Order(ServiceCategory.Dialysis, "DIA-SESSION", notes: "   ")).Notes.ShouldBeNull();
        DialysisOrderHandler.NewOrder(Order(ServiceCategory.Dialysis, "DIA-SESSION", notes: new string('x', DialysisOrder.MaxNotes + 500)))
            .Notes!.Length.ShouldBe(DialysisOrder.MaxNotes);
    }

    [Fact]
    public void A_new_dialyzer_is_charged_by_the_unit_and_not_ordered() =>
        new DialysisChargeOnlyServices().Codes.Keys.ShouldBe([DialysisServiceCodes.Dialyzer]);

    [Fact]
    public void Treatment_plan_defaults_to_the_sessions_prescribed_on_the_order()
    {
        TreatmentPlan.SessionsToPlan(null, 10).Value.ShouldBe(10);
        TreatmentPlan.SessionsToPlan(12, 10).Value.ShouldBe(12, "the therapist's number wins");
        TreatmentPlan.SessionsToPlan(null, null).Error!.Fields!.ShouldContainKey("sessionsPlanned");
    }
}
