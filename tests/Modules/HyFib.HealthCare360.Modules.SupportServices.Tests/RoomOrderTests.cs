using System.Globalization;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Canteen;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Dietary;
using HyFib.HealthCare360.Modules.SupportServices.Features.Canteen;

namespace HyFib.HealthCare360.Modules.SupportServices.Tests;

/// <summary>Food ordered from the QR code at a bed (CAN-05): the bed's code, an order's steps, the limits and what is charged.</summary>
public sealed class RoomOrderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 7, 30, 0, TimeSpan.Zero);

    [Fact]
    public void A_beds_code_holds_a_url_safe_token_and_a_new_token_retires_the_printed_card()
    {
        var point = RoomOrderPoint.For(Guid.NewGuid(), Guid.NewGuid(), Now);

        point.Token.Length.ShouldBe(22);
        RoomOrderPoint.IsWellFormed(point.Token).ShouldBeTrue();
        point.IsActive.ShouldBeTrue();
        point.IssuedAt.ShouldBe(Now);

        var printed = point.Token;
        point.Rotate(Now.AddDays(1));

        point.Token.ShouldNotBe(printed);
        RoomOrderPoint.IsWellFormed(point.Token).ShouldBeTrue();
        point.IssuedAt.ShouldBe(Now.AddDays(1));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("AAAAAAAAAAAAAAA", false)]
    [InlineData("AAAAAAAAAAAAAAAA", true)]
    [InlineData("Ab-_0123456789xyzQRS", true)]
    [InlineData("AAAAAAAAAAAAAAAAAAAA/AA", false)]
    [InlineData("AAAAAAAAAAAAAAAAAAAA+AA", false)]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAA==", false)]
    [InlineData("AAAAAAAAAAAA AAAAAAAAA", false)]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAé", false)]
    [InlineData("../../../../etc/passwd", false)]
    public void A_token_is_checked_for_its_shape_before_any_lookup(string? token, bool wellFormed) =>
        RoomOrderPoint.IsWellFormed(token).ShouldBe(wellFormed);

    [Fact]
    public void A_token_is_at_most_64_characters()
    {
        RoomOrderPoint.IsWellFormed(new string('A', RoomOrderPoint.TokenMaxLength)).ShouldBeTrue();
        RoomOrderPoint.IsWellFormed(new string('A', RoomOrderPoint.TokenMaxLength + 1)).ShouldBeFalse();
    }

    [Fact]
    public void An_order_goes_from_the_kitchen_to_the_bed_and_is_charged_when_handed_over()
    {
        var order = Order(40m, 60m);

        order.Accept(Now.AddMinutes(2)).IsSuccess.ShouldBeTrue();
        order.Status.ShouldBe(RoomOrderStatus.Accepted);
        order.AcceptedAt.ShouldBe(Now.AddMinutes(2));
        order.CanCancelFromRoom.ShouldBeFalse();

        order.Dispatch(Now.AddMinutes(20)).IsSuccess.ShouldBeTrue();
        order.Status.ShouldBe(RoomOrderStatus.OnTheWay);
        order.DispatchedAt.ShouldBe(Now.AddMinutes(20));

        order.Lines[0].Charged(Guid.NewGuid(), 40m);
        order.Lines[1].Charged(Guid.NewGuid(), 59.99m);
        order.Deliver("Ravi K", Now.AddMinutes(30)).IsSuccess.ShouldBeTrue();

        order.Status.ShouldBe(RoomOrderStatus.Delivered);
        order.DeliveredAt.ShouldBe(Now.AddMinutes(30));
        order.DeliveredByName.ShouldBe("Ravi K");
        order.ChargedAmount.ShouldBe(99.99m);
        order.IsOpen.ShouldBeFalse();
    }

    [Fact]
    public void Sending_or_handing_over_an_order_straight_away_records_the_steps_it_skipped()
    {
        var sent = Order(40m);
        sent.Dispatch(Now.AddMinutes(5)).IsSuccess.ShouldBeTrue();
        sent.AcceptedAt.ShouldBe(Now.AddMinutes(5));

        var handedOver = Order(40m);
        handedOver.Deliver(null, Now.AddMinutes(9)).IsSuccess.ShouldBeTrue();
        handedOver.AcceptedAt.ShouldBe(Now.AddMinutes(9));
        handedOver.DispatchedAt.ShouldBe(Now.AddMinutes(9));
        handedOver.ChargedAmount.ShouldBe(0m);
    }

    [Theory]
    [InlineData(RoomOrderStatus.Accepted, "accept", "roomorder.moved_on")]
    [InlineData(RoomOrderStatus.OnTheWay, "accept", "roomorder.moved_on")]
    [InlineData(RoomOrderStatus.OnTheWay, "dispatch", "roomorder.moved_on")]
    [InlineData(RoomOrderStatus.Delivered, "accept", "roomorder.delivered")]
    [InlineData(RoomOrderStatus.Delivered, "deliver", "roomorder.delivered")]
    [InlineData(RoomOrderStatus.Delivered, "cancel", "roomorder.delivered")]
    [InlineData(RoomOrderStatus.Cancelled, "dispatch", "roomorder.cancelled")]
    [InlineData(RoomOrderStatus.Cancelled, "deliver", "roomorder.cancelled")]
    [InlineData(RoomOrderStatus.Cancelled, "cancel", "roomorder.cancelled")]
    public void A_step_an_order_has_moved_past_is_refused_and_changes_nothing(RoomOrderStatus status, string step, string code)
    {
        var order = Order(40m);
        order.Status = status;

        var result = step switch
        {
            "accept" => order.Accept(Now),
            "dispatch" => order.Dispatch(Now),
            "deliver" => order.Deliver("Ravi K", Now),
            _ => order.Cancel(RoomOrderCancellation.Kitchen, "Out of idli batter", "Ravi K", Now),
        };

        result.IsFailure.ShouldBeTrue();
        result.Error!.Code.ShouldBe(code);
        order.Status.ShouldBe(status);
        order.DeliveredAt.ShouldBeNull();
        order.CancelledAt.ShouldBeNull();
    }

    [Fact]
    public void The_orderer_may_cancel_until_the_kitchen_takes_the_order_on()
    {
        var order = Order(40m);

        order.CanCancelFromRoom.ShouldBeTrue();
        order.CancelFromRoom(Now.AddMinutes(1)).IsSuccess.ShouldBeTrue();

        order.Status.ShouldBe(RoomOrderStatus.Cancelled);
        order.CancelledAs.ShouldBe(RoomOrderCancellation.Orderer);
        order.CancelledAt.ShouldBe(Now.AddMinutes(1));
        order.CancelReason.ShouldBe("Cancelled from the room.");
        order.CancelledByName.ShouldBeNull();
    }

    [Theory]
    [InlineData(RoomOrderStatus.Accepted)]
    [InlineData(RoomOrderStatus.OnTheWay)]
    [InlineData(RoomOrderStatus.Delivered)]
    public void Once_the_kitchen_has_the_order_the_orderer_is_told_to_ask_the_canteen(RoomOrderStatus status)
    {
        var order = Order(40m);
        order.Status = status;

        var result = order.CancelFromRoom(Now);

        result.Error!.Code.ShouldBe("roomorder.taken_on");
        result.Error.Message.ShouldBe(RoomOrderRules.TakenOn.Message);
        order.Status.ShouldBe(status);
    }

    [Fact]
    public void Cancelling_from_the_room_an_order_the_canteen_cancelled_leaves_it_as_the_canteen_left_it()
    {
        var order = Order(40m);
        order.Cancel(RoomOrderCancellation.Kitchen, "Kitchen closed", "Ravi K", Now).IsSuccess.ShouldBeTrue();

        order.CancelFromRoom(Now.AddMinutes(1)).IsSuccess.ShouldBeTrue();

        order.CancelledAs.ShouldBe(RoomOrderCancellation.Kitchen);
        order.CancelReason.ShouldBe("Kitchen closed");
        order.CancelledAt.ShouldBe(Now);
    }

    [Fact]
    public void Food_not_accepted_at_the_bed_must_have_gone_out_and_costs_nothing()
    {
        var notSent = Order(40m);
        notSent.Cancel(RoomOrderCancellation.NotAccepted, "Nobody ordered it", "Ravi K", Now).Error!.Code.ShouldBe("roomorder.not_sent");
        notSent.Status.ShouldBe(RoomOrderStatus.Placed);

        var sent = Order(40m);
        sent.Dispatch(Now).IsSuccess.ShouldBeTrue();
        sent.Cancel(RoomOrderCancellation.NotAccepted, "  Nobody at the bed ordered it  ", "Ravi K", Now.AddMinutes(15)).IsSuccess.ShouldBeTrue();

        sent.Status.ShouldBe(RoomOrderStatus.Cancelled);
        sent.CancelledAs.ShouldBe(RoomOrderCancellation.NotAccepted);
        sent.CancelReason.ShouldBe("Nobody at the bed ordered it");
        sent.CancelledByName.ShouldBe("Ravi K");
        sent.ChargedAmount.ShouldBeNull();
        sent.Lines.ShouldAllBe(l => l.ChargeId == null);
    }

    [Fact]
    public void The_canteen_never_cancels_as_the_orderer() =>
        Should.Throw<ArgumentOutOfRangeException>(() => Order(40m).Cancel(RoomOrderCancellation.Orderer, "x", null, Now));

    [Theory]
    [InlineData(null, 2000.0)]
    [InlineData(1500.0, 1500.0)]
    [InlineData(0.0, null)]
    [InlineData(-1.0, null)]
    public void The_daily_limit_is_two_thousand_rupees_unless_the_hospital_sets_another_and_zero_removes_it(double? setting, double? limit) =>
        RoomOrderRules.DailyLimit(setting is null ? null : (decimal)setting).ShouldBe(limit is null ? null : (decimal)limit);

    [Theory]
    [InlineData(1500.0, 500.0, 2000.0, true)]
    [InlineData(1500.0, 500.01, 2000.0, false)]
    [InlineData(0.0, 2000.01, 2000.0, false)]
    [InlineData(99999.0, 1.0, null, true)]
    public void An_order_keeps_the_stays_day_within_the_limit(double orderedToday, double amount, double? limit, bool allowed)
    {
        var result = RoomOrderRules.WithinDailyLimit((decimal)orderedToday, (decimal)amount, limit is null ? null : (decimal)limit);

        result.IsSuccess.ShouldBe(allowed);
        if (!allowed)
        {
            result.Error!.Code.ShouldBe("roomorder.daily_limit");
        }
    }

    [Fact]
    public void Each_gst_slab_a_menu_item_may_have_has_a_service_to_charge_it_under()
    {
        var validator = new SaveMenuItemRequestValidator();
        for (var rate = 0m; rate <= 30m; rate += 0.5m)
        {
            var request = new SaveMenuItemRequest("IDLI", "Idli", MenuCategory.Breakfast, 40m, rate, null, true, true, true, false, 0, null, null);
            var accepted = !validator.Validate(request).Errors.Any(e => e.PropertyName == nameof(SaveMenuItemRequest.GstRate));

            RoomOrderRules.GstRates.Contains(rate).ShouldBe(accepted, $"GST {rate}%");
        }
    }

    [Fact]
    public void A_services_code_and_name_are_written_the_same_in_every_culture()
    {
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");

            RoomOrderRules.ServiceCode(5m).ShouldBe("FOOD-ROOM-5");
            RoomOrderRules.ServiceCode(0m).ShouldBe("FOOD-ROOM-0");
            RoomOrderRules.ServiceCode(12.00m).ShouldBe("FOOD-ROOM-12");
            RoomOrderRules.ServiceCode(2.5m).ShouldBe("FOOD-ROOM-2.5");
            RoomOrderRules.ServiceName(18m).ShouldBe("Food ordered to the room (GST 18%)");
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    [Fact]
    public void A_line_on_the_bill_says_what_was_ordered_and_from_which_order()
    {
        var line = new RoomOrderLine { ItemName = "Masala dosa", Quantity = 2 };

        RoomOrderRules.ChargeDescription(line, "NHRO26000123").ShouldBe("Masala dosa × 2 (room order NHRO26000123)");
        var orderId = Guid.NewGuid();
        RoomOrderRules.ChargeReference(orderId, line.Id).ShouldBe($"{orderId}:{line.Id}");
    }

    [Theory]
    [InlineData(DietCategory.NilByMouth, true)]
    [InlineData(DietCategory.Enteral, true)]
    [InlineData(DietCategory.Regular, false)]
    [InlineData(DietCategory.Therapeutic, false)]
    [InlineData(DietCategory.ModifiedConsistency, false)]
    public void Food_is_kept_from_a_patient_who_is_nil_by_mouth_or_on_tube_feeds(DietCategory category, bool kept) =>
        RoomOrderRules.KeepsFromFood(category).ShouldBe(kept);

    [Fact]
    public void A_line_is_never_charged_more_than_the_menu_said_nor_less_than_a_paisa_short()
    {
        var checkedLines = 0;
        foreach (var rate in RoomOrderRules.GstRates)
        {
            foreach (var includesGst in new[] { true, false })
            {
                foreach (var quantity in new[] { 1, 2, 3, 7, RoomOrderRules.MaxQuantity })
                {
                    for (var price = 0.50m; price <= 250m; price += 0.37m)
                    {
                        var menu = RoomOrderPricing.MenuAmount(quantity, price, rate, includesGst);
                        var chargePrice = RoomOrderPricing.ChargePrice(quantity, price, rate, includesGst);
                        var charged = RoomOrderPricing.Charged(chargePrice, rate);

                        charged.ShouldBeLessThanOrEqualTo(menu, $"{quantity} × {price} at {rate}% (GST included: {includesGst})");
                        (menu - charged).ShouldBeLessThanOrEqualTo(0.01m, $"{quantity} × {price} at {rate}% (GST included: {includesGst})");
                        chargePrice.ShouldBeGreaterThan(0m);
                        checkedLines++;
                    }
                }
            }
        }

        checkedLines.ShouldBeGreaterThan(30_000);
    }

    [Fact]
    public void A_price_with_gst_added_is_charged_at_the_menus_own_amount()
    {
        RoomOrderPricing.ChargePrice(2, 50m, 5m, priceIncludesGst: false).ShouldBe(100m);
        RoomOrderPricing.Charged(100m, 5m).ShouldBe(105m);
        RoomOrderPricing.MenuAmount(2, 50m, 5m, priceIncludesGst: false).ShouldBe(105m);
    }

    [Fact]
    public void A_price_that_includes_gst_is_charged_with_the_gst_taken_out()
    {
        RoomOrderPricing.ChargePrice(1, 105m, 5m, priceIncludesGst: true).ShouldBe(100m);
        RoomOrderPricing.Charged(100m, 5m).ShouldBe(105m);
        RoomOrderPricing.ChargePrice(3, 20m, 0m, priceIncludesGst: true).ShouldBe(60m);
    }

    [Fact]
    public void Where_billings_rounding_would_add_a_paisa_the_line_is_charged_a_paisa_less()
    {
        // ₹40 with 5% GST in it: taxable ₹38.10, on which Billing's 5% comes to ₹1.91, ₹40.01 in all. Charged at ₹38.09,
        // it comes to ₹39.99.
        RoomOrderPricing.MenuAmount(1, 40m, 5m, priceIncludesGst: true).ShouldBe(40m);
        RoomOrderPricing.ChargePrice(1, 40m, 5m, priceIncludesGst: true).ShouldBe(38.09m);
        RoomOrderPricing.Charged(38.09m, 5m).ShouldBe(39.99m);
    }

    [Fact]
    public void An_order_from_the_room_names_each_item_once_within_the_limits()
    {
        var validator = new PlaceRoomOrderRequestValidator();
        var idli = Guid.NewGuid();
        var tea = Guid.NewGuid();

        validator.Validate(new PlaceRoomOrderRequest(RoomOrderFor.Patient, [new(idli, 2), new(tea, 1)], "Less sugar")).IsValid.ShouldBeTrue();
        validator.Validate(new PlaceRoomOrderRequest(RoomOrderFor.Attendant, [], null)).IsValid.ShouldBeFalse();
        validator.Validate(new PlaceRoomOrderRequest(RoomOrderFor.Patient, [new(idli, 1), new(idli, 2)], null)).IsValid.ShouldBeFalse();
        validator.Validate(new PlaceRoomOrderRequest(RoomOrderFor.Patient, [new(idli, 0)], null)).IsValid.ShouldBeFalse();
        validator.Validate(new PlaceRoomOrderRequest(RoomOrderFor.Patient, [new(idli, RoomOrderRules.MaxQuantity + 1)], null)).IsValid.ShouldBeFalse();
        validator.Validate(new PlaceRoomOrderRequest(RoomOrderFor.Patient, [new(Guid.Empty, 1)], null)).IsValid.ShouldBeFalse();
        validator.Validate(new PlaceRoomOrderRequest((RoomOrderFor)9, [new(idli, 1)], null)).IsValid.ShouldBeFalse();
        validator.Validate(new PlaceRoomOrderRequest(RoomOrderFor.Patient, [new(idli, 1)], new string('a', RoomOrderRules.NotesMaxLength + 1))).IsValid.ShouldBeFalse();

        var tooMany = Enumerable.Range(0, RoomOrderRules.MaxLines + 1).Select(_ => new RoomOrderLineRequest(Guid.NewGuid(), 1)).ToList();
        validator.Validate(new PlaceRoomOrderRequest(RoomOrderFor.Patient, tooMany, null)).IsValid.ShouldBeFalse();
        validator.Validate(new PlaceRoomOrderRequest(RoomOrderFor.Patient, [.. tooMany.Take(RoomOrderRules.MaxLines)], null)).IsValid.ShouldBeTrue();
    }

    private static RoomOrder Order(params decimal[] amounts) => new()
    {
        FacilityId = Guid.NewGuid(),
        OrderNumber = "NHRO26000001",
        PointId = Guid.NewGuid(),
        BedId = Guid.NewGuid(),
        AdmissionId = Guid.NewGuid(),
        PatientId = Guid.NewGuid(),
        Status = RoomOrderStatus.Placed,
        PlacedAt = Now,
        BusinessDate = new DateOnly(2026, 12, 22),
        Amount = amounts.Sum(),
        Lines = [.. amounts.Select(a => new RoomOrderLine { MenuItemId = Guid.NewGuid(), ItemName = "Idli", Quantity = 1, UnitPrice = a, GstRate = 5m, PriceIncludesGst = true, Amount = a })],
    };
}
