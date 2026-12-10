using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Features.Inpatient;
using HyFib.HealthCare360.Modules.Billing.Services;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Organization;

namespace HyFib.HealthCare360.Modules.Billing.Tests;

/// <summary>
/// The provisional bill's arithmetic, from the final bill's lines as staged: every line under one head, the heads summing to
/// the lines, A to E, and the patient-share estimate.
/// </summary>
public sealed class ProvisionalStatementTests
{
    /// <summary>21 Sep 2026, midnight in India.</summary>
    private static readonly DateTimeOffset Day1 = new(2026, 9, 20, 18, 30, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset Day2 = Day1.AddDays(1);

    private static readonly IReadOnlyDictionary<Guid, RoomCharge?> NoRooms = new Dictionary<Guid, RoomCharge?>();

    [Fact]
    public void Lines_go_under_their_heads_in_the_forms_order_then_by_day_then_as_billed()
    {
        BillLineDto[] lines =
        [
            Line("LAB-CBC", ServiceCategory.Laboratory, 400m, Day2),
            Line("BED-GEN", ServiceCategory.BedCharge, 2_000m, Day2),
            Line("PHARM-MED", ServiceCategory.Consumable, 150m, Day1),
            Line("BED-GEN", ServiceCategory.BedCharge, 2_000m, Day1),
            Line("LAB-LFT", ServiceCategory.Laboratory, 600m, Day1),
            Line("LAB-RFT", ServiceCategory.Laboratory, 500m, Day1),
        ];

        var placed = ProvisionalStatement.Lines(lines, NoRooms, _ => "unused");

        placed.Select(l => (l.Head, l.Line.ServiceCode, l.Line.ServiceDate)).ShouldBe(
        [
            (ClaimHead.RoomNursingAndDiet, "BED-GEN", Day1),
            (ClaimHead.RoomNursingAndDiet, "BED-GEN", Day2),
            (ClaimHead.Investigations, "LAB-LFT", Day1),
            (ClaimHead.Investigations, "LAB-RFT", Day1),
            (ClaimHead.Investigations, "LAB-CBC", Day2),
            (ClaimHead.Medicines, "PHARM-MED", Day1),
        ]);
    }

    [Fact]
    public void A_bed_billed_as_critical_care_and_that_days_nursing_go_under_ICU()
    {
        var hdu = Line("BED-HDU", ServiceCategory.BedCharge, 6_000m, Day1);
        BillLineDto[] lines = [hdu, Line("NURS-DAY", ServiceCategory.Nursing, 800m, Day1), Line("NURS-DAY", ServiceCategory.Nursing, 800m, Day2)];

        var placed = ProvisionalStatement.Lines(lines, new Dictionary<Guid, RoomCharge?> { [hdu.ChargeId] = RoomCharge.IntensiveCare }, _ => "unused");

        placed.Select(l => (l.Head, l.Line.ServiceDate)).ShouldBe(
        [
            (ClaimHead.RoomNursingAndDiet, Day2),
            (ClaimHead.IntensiveCare, Day1),
            (ClaimHead.IntensiveCare, Day1),
        ]);
    }

    [Fact]
    public void Only_a_line_the_payer_excludes_carries_a_reason()
    {
        var gloves = Line("PHARM-CONS", ServiceCategory.Consumable, 90m, Day1, payable: false);
        BillLineDto[] lines = [Line("LAB-CBC", ServiceCategory.Laboratory, 400m, Day1), gloves];

        var placed = ProvisionalStatement.Lines(lines, NoRooms, line => $"IRDAI list I: {line.ServiceCode}");

        placed.Single(l => l.Line.ServiceCode == "LAB-CBC").NonPayableReason.ShouldBeNull();
        placed.Single(l => l.Line.ServiceCode == "PHARM-CONS").NonPayableReason.ShouldBe("IRDAI list I: PHARM-CONS");
    }

    [Fact]
    public void Every_head_is_listed_in_the_forms_order_and_sums_its_lines()
    {
        BillLineDto[] lines =
        [
            Line("BED-PVT", ServiceCategory.BedCharge, 5_900m, Day1, gross: 6_000m, tariffDiscount: 100m),
            Line("LAB-CBC", ServiceCategory.Laboratory, 380m, Day1, gross: 400m, lineDiscount: 15m, billDiscount: 5m),
            Line("PHARM-CONS", ServiceCategory.Consumable, 112m, Day1, gross: 100m, gst: 12m, payable: false),
            Line("PHARM-CONS", ServiceCategory.Consumable, 224m, Day2, gross: 200m, gst: 24m),
        ];

        var heads = ProvisionalStatement.Heads(ProvisionalStatement.Lines(lines, NoRooms, _ => "Not payable"));

        heads.Select(h => h.Head).ShouldBe(Enum.GetValues<ClaimHead>());
        var room = heads.Single(h => h.Head == ClaimHead.RoomNursingAndDiet);
        (room.Charges, room.Discount, room.Tax, room.Net, room.NonPayable, room.Presented).ShouldBe((6_000m, 100m, 0m, 5_900m, 0m, 5_900m));
        var tests = heads.Single(h => h.Head == ClaimHead.Investigations);
        (tests.Charges, tests.Discount, tests.Net).ShouldBe((400m, 20m, 380m));
        var consumables = heads.Single(h => h.Head == ClaimHead.Consumables);
        (consumables.Charges, consumables.Tax, consumables.Net, consumables.NonPayable, consumables.Presented).ShouldBe((300m, 36m, 336m, 112m, 224m));
        heads.Where(h => h.Head is ClaimHead.IntensiveCare or ClaimHead.Implants or ClaimHead.Package)
            .ShouldAllBe(h => h.Charges == 0m && h.Net == 0m && h.Presented == 0m);
    }

    [Fact]
    public void The_heads_add_up_to_A_B_and_C()
    {
        BillLineDto[] lines =
        [
            Line("BED-GEN", ServiceCategory.BedCharge, 2_000m, Day1),
            Line("OT-SURGEON-FEE", ServiceCategory.Surgery, 25_000m, Day1),
            Line("PHARM-CONS", ServiceCategory.Consumable, 112m, Day1, payable: false),
            Line("DIET-STD", ServiceCategory.Dietary, 300m, Day1, payable: false),
        ];
        var placed = ProvisionalStatement.Lines(lines, NoRooms, _ => "Not payable");

        var heads = ProvisionalStatement.Heads(placed);
        var (a, b, c, _, _) = ProvisionalStatement.Amounts(placed, 0m);

        (a, b, c).ShouldBe((27_412m, 412m, 27_000m));
        heads.Sum(h => h.Net).ShouldBe(a);
        heads.Sum(h => h.NonPayable).ShouldBe(b);
        heads.Sum(h => h.Presented).ShouldBe(c);
    }

    [Theory]
    [InlineData(0, 27_000)]
    [InlineData(20_000, 7_000)]
    [InlineData(27_000, 0)]
    [InlineData(30_000, 0)]
    public void E_is_what_is_presented_beyond_the_approval_so_far_and_never_below_nothing(int approvedSoFar, int further)
    {
        var placed = ProvisionalStatement.Lines([Line("OT-SURGEON-FEE", ServiceCategory.Surgery, 27_000m, Day1)], NoRooms, _ => "Not payable");

        var (_, _, c, d, e) = ProvisionalStatement.Amounts(placed, approvedSoFar);

        (c, d, e).ShouldBe((27_000m, (decimal)approvedSoFar, (decimal)further));
    }

    [Fact]
    public void The_family_is_estimated_the_non_payable_items_and_the_co_pay_on_what_is_presented_less_the_deposit()
    {
        var share = ProvisionalStatement.Share(nonPayable: 412m, presented: 27_000m, coPayPercent: 10m, depositHeld: 5_000m);

        share.ShouldBe(new ProvisionalPatientShare(412m, 10m, 2_700m, 3_112m, 5_000m, -1_888m));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(150, 1_000)]
    [InlineData(-5, 0)]
    public void The_co_pay_is_taken_as_the_final_bill_takes_it(int percent, int coPay)
    {
        ProvisionalStatement.Share(0m, 1_000m, percent, 0m).CoPay.ShouldBe(coPay);
        ProvisionalStatement.Share(0m, 0m, percent, 0m).CoPay.ShouldBe(0m);
    }

    private static BillLineDto Line(
        string code,
        ServiceCategory category,
        decimal net,
        DateTimeOffset day,
        bool payable = true,
        decimal? gross = null,
        decimal tariffDiscount = 0m,
        decimal lineDiscount = 0m,
        decimal billDiscount = 0m,
        decimal gst = 0m) => new(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), code, code, category, null, 1m, gross ?? net, gross ?? net, 0m, tariffDiscount, lineDiscount,
            billDiscount, gst == 0m ? 0m : 12m, (gross ?? net) - tariffDiscount - lineDiscount - billDiscount, gst / 2, gst / 2, 0m, net, true, payable, null,
            null, null, day, IsReturn: false);
}
