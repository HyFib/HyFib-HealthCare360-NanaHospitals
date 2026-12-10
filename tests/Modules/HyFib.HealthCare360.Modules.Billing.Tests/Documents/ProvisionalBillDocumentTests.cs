using HyFib.HealthCare360.Modules.Billing.Documents;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Features.Inpatient;
using HyFib.HealthCare360.Modules.Billing.Services;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Documents;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.Modules.Billing.Tests.Documents;

/// <summary>
/// The provisional bill prints its blocks in the specimen's order (docs/design/insurance-claim-documents/
/// provisional-bill-specimen.html), says it is not a bill, stamps a preview, marks what HC360 does not record yet with the
/// gap's id, and prints A to E and every non-payable line with its reason as the statement computed them.
/// </summary>
public sealed class ProvisionalBillDocumentTests
{
    private const string Hostile = "<script>alert(1)</script>";

    /// <summary>1 Dec 2026, midnight in India, where Inpatient dates a day's bed.</summary>
    private static readonly DateTimeOffset Day1 = new(2026, 11, 30, 18, 30, 0, TimeSpan.Zero);

    /// <summary>6 Dec 2026, 9:00 am in India.</summary>
    private static readonly DateTimeOffset AsAt = new(2026, 12, 6, 3, 30, 0, TimeSpan.Zero);

    private static readonly DocumentLetterhead Letterhead = new(
        "Nana Hospitals", null, "12 Anna Salai, Chennai, Tamil Nadu, 600002", "044 2345 6789", null, null, "CE/TN/2024/0042", "H-2024-0001",
        "33AAACN1234F1Z5", null, null, null);

    [Fact]
    public void Its_blocks_print_in_the_specimens_order_under_a_title_that_says_it_is_no_bill()
    {
        var html = Render(Bill());

        html.ShouldContain(ProvisionalBillDocument.Title);
        string[] blocks =
        [
            "Patient and stay", "Payer and approvals", "Summary by head", "Room and ICU by day", "Totals", "Patient-share estimate",
            "Non-payable items", "Declarations and signatures", "Enclosures", "Break-up by head and day",
        ];
        blocks.Select(b => html.IndexOf($"</span>{b}", StringComparison.Ordinal)).ShouldBeInOrder(SortDirection.Ascending);
        html.ShouldNotContain("</span>Totals<span", Case.Sensitive);
        html.ShouldContain("This is not a tax invoice; the final bill will be issued as one and may differ for services after the time above.");
    }

    [Fact]
    public void A_preview_is_stamped_and_shows_the_number_it_would_take()
    {
        var document = ProvisionalBillDocument.Build(Bill(), Letterhead);
        var html = document.ToHtml();

        html.ShouldContain("PREVIEW — NOT RECORDED");
        html.ShouldContain("HSPIP26000123/PB/2 (preview, not recorded)");
        html.ShouldContain("not yet sent");
        document.Title.ShouldBe("Provisional bill of HSPIP26000123 (preview)");
        document.FileName.ShouldBe("provisional-bill-HSPIP26000123-preview");
    }

    [Fact]
    public void A_recorded_bill_carries_its_number_and_the_time_it_was_sent()
    {
        var document = ProvisionalBillDocument.Build(Bill() with { Number = "HSPIP26000123/PB/2" }, Letterhead);
        var html = document.ToHtml();

        html.ShouldNotContain("PREVIEW");
        html.ShouldContain("Number: <b>HSPIP26000123/PB/2</b>");
        html.ShouldContain("Final authorisation asked (this bill, HSPIP26000123/PB/2)");
        html.ShouldContain("<td>06 Dec 2026, 9:00 am</td>");
        document.Title.ShouldBe("Provisional bill HSPIP26000123/PB/2");
        document.FileName.ShouldBe("provisional-bill-HSPIP26000123-PB-2");
        document.Footer.ShouldBe("Provisional bill HSPIP26000123/PB/2 · IP no. HSPIP26000123 · as at 06 Dec 2026, 9:00 am · not a tax invoice");
    }

    [Fact]
    public void What_HC360_does_not_record_yet_is_marked_with_its_gap()
    {
        var html = Render(Bill());

        html.ShouldContain("ROHINI ID <span class=\"gap\">not recorded<b>G1</b></span>");
        html.ShouldContain("not recorded (the pre-auth asked ₹3,69,500.00 in all)<b>G2</b>");
        html.ShouldContain("the policy&#x27;s room and ICU limits are not recorded<b>G3</b>");
        html.ShouldContain("not estimated: the policy&#x27;s room and ICU limits are not recorded<b>G3</b>");
        html.ShouldContain("not linked to the implant in HC360<b>G8</b>");
        html.ShouldContain("cannot be named on its own<b>G13</b>");
        html.ShouldContain("the expiry and MRP of a medicine are not on its bill line<b>G14</b>");
        html.ShouldContain("NABH H-2024-0001 · HFR ID IN3310000123");
    }

    [Fact]
    public void A_sum_insured_the_policy_does_not_record_is_not_recorded()
    {
        var bill = Bill();

        Render(bill).ShouldContain("<div class=\"k\">Sum insured</div><div>₹5,00,000.00</div>");
        Render(bill with { Cover = bill.Cover with { SumInsured = null } })
            .ShouldContain("<div class=\"k\">Sum insured</div><div><span class=\"gap\">not recorded</span></div>");
    }

    [Fact]
    public void It_prints_A_to_E_and_the_final_bill_they_come_from()
    {
        var html = Render(Bill());

        html.ShouldContain("<td>A · Net charges</td><td class=\"n\">₹19,312.00</td>");
        html.ShouldContain("<td>B · Non-payable (block 7)</td><td class=\"n\">₹350.00</td>");
        html.ShouldContain("<td>C · Presented to the insurer (A − B)</td><td class=\"n\">₹18,962.00</td>");
        html.ShouldContain("<td>D · Approved so far</td><td class=\"n\">₹15,000.00</td>");
        html.ShouldContain("<td>E · Further approval requested (C − D)</td><td class=\"n\">₹3,962.00</td>");
        html.ShouldContain("Finalized at this time, the final bill would be ₹19,312.00 (round-off ₹0.00): the payer ₹15,000.00 and the patient ₹4,312.00.");
    }

    [Fact]
    public void The_family_is_shown_its_estimate_and_what_the_deposit_leaves()
    {
        Render(Bill()).ShouldContain("<td>Estimated refund of the deposit at discharge</td><td class=\"n\">₹1,650.00</td>");

        var short_ = Bill() with { PatientShare = ProvisionalStatement.Share(350m, 18_962m, 10m, 1_000m) };
        Render(short_).ShouldContain("<td>Co-pay (10% of C)</td><td class=\"n\">₹1,896.20</td>");
        Render(short_).ShouldContain("<td>Estimated balance at discharge</td><td class=\"n\">₹1,246.20</td>");
    }

    [Fact]
    public void Each_non_payable_line_carries_its_rules_reason_and_is_marked_in_the_break_up()
    {
        var html = Render(Bill());

        html.ShouldContain("<td>Examination gloves (box of 100)</td><td class=\"n\">350.00</td><td>IRDAI list I: items not payable</td>");
        html.ShouldContain("<td class=\"np\">NP</td>");
        html.ShouldContain("<td colspan=\"2\">B · Total</td><td class=\"n\">350.00</td>");
    }

    [Fact]
    public void Every_step_of_the_approval_prints_with_what_this_bill_asks()
    {
        var html = Render(Bill());

        html.ShouldContain("<td>Pre-auth HSPPA26000245 · approved</td><td class=\"n\">3,69,500.00</td><td class=\"n\">10,000.00</td>");
        html.ShouldContain("<td>Enhancement 1 · approved</td><td class=\"n\">8,000.00</td><td class=\"n\">5,000.00</td>");
        html.ShouldContain("<td>Approved so far (D)</td><td class=\"n\"></td><td class=\"n\">15,000.00</td>");
        html.ShouldContain("<td>Final authorisation asked (this bill, preview)</td><td class=\"n\">3,962.00</td>");

        Render(Bill() with { Cover = Bill().Cover with { PreAuth = null } }).ShouldContain("No pre-auth with this payer is recorded for the stay.");
    }

    [Fact]
    public void Each_days_bed_prints_with_the_ward_it_was_in()
    {
        var html = Render(Bill());

        html.ShouldContain("<td>01 Dec 2026</td><td>DLX · Deluxe suite</td><td class=\"n\">6,500.00</td>");
        html.ShouldContain("<td>02 Dec 2026</td><td>ICU · ICU bed</td><td class=\"n\">8,000.00</td>");
        html.ShouldContain("a bed day at each midnight census (facility setting)");
    }

    [Fact]
    public void Lines_print_under_their_heads_with_doctor_and_device()
    {
        var html = Render(Bill());

        html.ShouldContain("<tr class=\"head\"><td colspan=\"10\">Implants</td></tr>");
        html.ShouldContain("Consultant visit (in-patient) · Dr Meena Raghavan");
        html.ShouldContain("Brand Attune");
        html.ShouldContain("<td colspan=\"8\">Implants: total</td><td class=\"n\">1,500.00</td>");
    }

    [Theory]
    [InlineData(ProvisionalBillPurpose.Enhancement, "The treating doctor&#x27;s note of why the treatment or stay changed")]
    [InlineData(ProvisionalBillPurpose.FinalAuthorisation, "Discharge summary, signed")]
    [InlineData(ProvisionalBillPurpose.QueryReply, "The insurer&#x27;s query and the hospital&#x27;s reply")]
    public void The_enclosures_are_those_of_what_it_is_sent_for(ProvisionalBillPurpose purpose, string enclosure)
    {
        var html = Render(Bill() with { Purpose = purpose });

        html.ShouldContain($"<li>{enclosure}</li>");
        html.ShouldContain("Approvals so far: pre-auth HSPPA26000245 and 1 enhancement; provisional bill HSPIP26000123/PB/1");
    }

    [Fact]
    public void Text_from_records_is_encoded()
    {
        var bill = Bill() with
        {
            Patient = Bill().Patient with { Name = Hostile },
            Cover = Bill().Cover with { Payer = Hostile, TariffPlan = Hostile },
            PreparedBy = Hostile,
        };

        Render(bill).ShouldNotContain("<script>");
    }

    private static string Render(ProvisionalBillDto bill) => ProvisionalBillDocument.Build(bill, Letterhead).ToHtml();

    private static ProvisionalBillDto Bill()
    {
        var doctor = Guid.NewGuid();
        BillLineDto[] lines =
        [
            Line("BED-DLX", "Bed charges — deluxe suite (per day)", ServiceCategory.BedCharge, 6_500m, Day1),
            Line("BED-ICU", "Bed charges — ICU (per day)", ServiceCategory.BedCharge, 8_000m, Day1.AddDays(1)),
            Line("VISIT-DR", "Consultant visit (in-patient)", ServiceCategory.DoctorVisit, 875m, Day1) with { PractitionerId = doctor, PractitionerName = "Dr Meena Raghavan" },
            Line("PHARM-MED", "Inj. Cefuroxime 1.5 g (batch CFX2609B)", ServiceCategory.Consumable, 855m, Day1.AddDays(1)),
            Line("PHARM-CONS", "Examination gloves (box of 100)", ServiceCategory.Consumable, 350m, Day1) with { IsPayerPayable = false },
            Line("OT-IMPLANT", "Knee implant", ServiceCategory.Surgery, 1_500m, Day1.AddDays(1)) with
            {
                Device = new DeviceDetails("Attune", "DePuy", null, "B-1", null, 1_600m, null),
            },
            Line("LAB-CBC", "Complete blood count", ServiceCategory.Laboratory, 1_232m, Day1),
        ];
        var placed = ProvisionalStatement.Lines(lines, new Dictionary<Guid, RoomCharge?>(), _ => "IRDAI list I: items not payable");
        var (a, b, c, d, e) = ProvisionalStatement.Amounts(placed, 15_000m);
        return new ProvisionalBillDto(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            "IN3310000123",
            Number: null,
            Sequence: 2,
            ProvisionalBillPurpose.FinalAuthorisation,
            AsAt,
            new ProvisionalPatient(Guid.NewGuid(), "HSP26004512", "Specimen Patient", "64 years", Gender.Female),
            new ProvisionalStay(
                "HSPIP26000123",
                Day1.AddHours(10),
                StayAdmissionKind.Elective,
                null,
                new DateOnly(2026, 12, 6),
                [
                    new StayBedPeriod("DLX", "DLX-4", "Deluxe suite", false, Day1.AddHours(10), Day1.AddDays(1).AddHours(7), null),
                    new StayBedPeriod("ICU", "ICU-2", "ICU bed", true, Day1.AddDays(1).AddHours(7), null, "After surgery"),
                ],
                new StayDays(5, 1, CalendarDays: false),
                "Dr Arun Prakash",
                [new CodedEntry("M17.1", "Primary osteoarthritis, right knee", true)],
                [new CodedEntry("0SRC0J9", "Replacement of right knee joint", true)],
                AsAt.AddHours(-1),
                null),
            new ProvisionalCover(
                Guid.NewGuid(), PayerType.Insurance, "Star Health", "Medi Assist", "•••• 1234", "M-77", 500_000m, 0m, "Star PPN 2026",
                new ProvisionalPreAuth(
                    Guid.NewGuid(), "HSPPA26000245", PreAuthStatus.Approved, 369_500m, Day1.AddDays(-3), 10_000m, Day1.AddDays(-3).AddHours(1), "AUTH-1",
                    [new ProvisionalEnhancement(8_000m, Day1.AddDays(3), EnhancementStatus.Approved, 5_000m, Day1.AddDays(3).AddHours(6), "AUTH-2")],
                    null, null, 15_000m)),
            placed,
            ProvisionalStatement.Heads(placed),
            new ProvisionalTotals(a, 0m, 0m, 0m, 0m, 0m, 0m, 0m, a, 15_000m, a - 15_000m, 0m, b, a, b, c, d, e),
            ProvisionalStatement.Share(b, c, 0m, 2_000m),
            null,
            [new ProvisionalBillSummary(Guid.NewGuid(), "HSPIP26000123/PB/1", 1, ProvisionalBillPurpose.Enhancement, Day1.AddDays(3), 1m, 0m, 1m, 0m, 1m, Guid.NewGuid(), "pb1.pdf", null)],
            "Billing officer");
    }

    private static BillLineDto Line(string code, string description, ServiceCategory category, decimal net, DateTimeOffset day) => new(
        Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), code, description, category, null, 1m, net, net, 0m, 0m, 0m, 0m, 0m, net, 0m, 0m, 0m, net, true,
        true, null, null, null, day, IsReturn: false);
}
