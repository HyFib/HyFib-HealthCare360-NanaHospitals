using System.Drawing.Printing;
using HyFib.HealthCare360.Desktop.Bridge;
using Microsoft.Web.WebView2.Core;

namespace HyFib.HealthCare360.Desktop.Tests;

/// <summary>
/// How a print job is matched to the printer it goes to (<see cref="PrintPlan"/>): an 80 mm receipt sent to an A4 reception
/// printer must print on the A4 paper rather than fail, and a page image is never printed larger than its page.
/// </summary>
public sealed class PrintPlanTests
{
    // Papers as Windows lists them, in hundredths of an inch.
    private static readonly (int Width, int Height)[] InkjetA4 = [(827, 1169), (850, 1100), (583, 827), (400, 600)];
    private static readonly (int Width, int Height)[] ThermalRoll = [(315, 1169), (315, 12898), (283, 1169)];
    private static readonly (int Width, int Height)[] LabelPrinter = [(197, 98), (400, 600)];

    [Fact]
    public void An_A4_printer_has_paper_for_an_A4_bill_but_not_for_an_80mm_receipt()
    {
        PrintPlan.PaperFits(PrintService.PageSizes["A4"], InkjetA4).ShouldBe(true);
        PrintPlan.PaperFits(PrintService.PageSizes["Receipt80"], InkjetA4).ShouldBe(false);
    }

    [Fact]
    public void A_receipt_roll_has_paper_for_an_80mm_receipt_but_not_for_A4()
    {
        PrintPlan.PaperFits(PrintService.PageSizes["Receipt80"], ThermalRoll).ShouldBe(true);
        PrintPlan.PaperFits(PrintService.PageSizes["A4"], ThermalRoll).ShouldBe(false);
    }

    [Fact]
    public void A_label_printer_has_paper_for_its_label_whichever_way_round_it_is_listed()
    {
        PrintPlan.PaperFits(PrintService.PageSizes["Label50x25"], LabelPrinter).ShouldBe(true);
        PrintPlan.PaperFits(PrintService.PageSizes["Label50x25"], [(98, 197)]).ShouldBe(true);
    }

    [Fact]
    public void A_printer_that_lists_no_usable_paper_is_unknown_not_refused()
    {
        PrintPlan.PaperFits(PrintService.PageSizes["A4"], []).ShouldBeNull();
        PrintPlan.PaperFits(PrintService.PageSizes["A4"], [(0, 0)]).ShouldBeNull();
    }

    [Fact]
    public void The_requested_size_is_asked_for_first_only_where_the_printer_has_paper_for_it()
    {
        PrintPlan.Attempts(pageSizeKnown: true, paperFits: true).AsEnumerable()
            .ShouldBe([PageChoice.RequestedSize, PageChoice.PrinterPaperDefaultMargins]);

        // Papers unknown: the requested size as before, with the printer's own paper to fall back on.
        PrintPlan.Attempts(pageSizeKnown: true, paperFits: null).AsEnumerable()
            .ShouldBe([PageChoice.RequestedSize, PageChoice.PrinterPaperDefaultMargins]);

        // An 80 mm receipt to an A4 printer goes on the A4 paper rather than a page the driver refuses.
        PrintPlan.Attempts(pageSizeKnown: true, paperFits: false).AsEnumerable()
            .ShouldBe([PageChoice.PrinterPaper, PageChoice.PrinterPaperDefaultMargins]);
    }

    [Fact]
    public void A_document_with_no_page_size_prints_on_the_printers_paper()
    {
        PrintPlan.Attempts(pageSizeKnown: false, paperFits: null).AsEnumerable().ShouldBe([PageChoice.PrinterPaperDefaultMargins]);
    }

    [Fact]
    public void A_page_image_is_never_enlarged()
    {
        // An 80 mm receipt on A4: printed at its own size.
        PrintPlan.FitScale(315, 1100, 800, 1130).ShouldBe(1);
    }

    [Fact]
    public void A_page_larger_than_the_printable_area_is_shrunk_to_fit_it()
    {
        // A4 on a printer that cannot print to the edge.
        var scale = PrintPlan.FitScale(827, 1169, 800, 1130);
        scale.ShouldBeLessThan(1);
        (827 * scale).ShouldBeLessThanOrEqualTo(800.0001);
        (1169 * scale).ShouldBeLessThanOrEqualTo(1130.0001);
    }

    [Fact]
    public void An_empty_page_or_area_leaves_the_page_as_it_is()
    {
        PrintPlan.FitScale(0, 1169, 800, 1130).ShouldBe(1);
        PrintPlan.FitScale(827, 1169, 0, 0).ShouldBe(1);
    }

    [Theory]
    [InlineData(0.125)] // 3.2 mm, an inkjet
    [InlineData(0.167)] // 4.2 mm, a laser printer
    public void A_receipt_on_A4_starts_inside_what_the_printer_can_print(double unprintable)
    {
        var margin = PrintPlan.ReceiptMargin(PrintService.Margin("Receipt80"), unprintable, paperWidth: 8.27);

        margin.ShouldBeGreaterThan(unprintable);
        (margin + PrintPlan.ReceiptContentWidth).ShouldBeLessThan(8.27 - unprintable);
    }

    [Fact]
    public void A_receipt_on_its_roll_stays_centred_and_whole()
    {
        // An 80 mm thermal printer prints 72 mm, 4 mm from each edge.
        var roll = PrintService.PageSizes["Receipt80"].Width;
        var margin = PrintPlan.ReceiptMargin(PrintService.Margin("Receipt80"), 0.157, roll);

        margin.ShouldBe((roll - PrintPlan.ReceiptContentWidth) / 2, 0.0001);
        (margin * 2 + PrintPlan.ReceiptContentWidth).ShouldBeLessThanOrEqualTo(roll + 0.0001);
    }

    [Theory]
    [InlineData(0.0, 8.27)] // a printer that prints to the edge of its paper
    [InlineData(0.157, 2.83)] // paper no wider than the receipt: there is no room for more
    public void A_receipts_margin_is_never_less_than_its_usual_one(double unprintable, double paperWidth)
    {
        PrintPlan.ReceiptMargin(PrintService.Margin("Receipt80"), unprintable, paperWidth).ShouldBe(PrintService.Margin("Receipt80"));
    }

    [Fact]
    public void Pages_are_rendered_at_the_print_resolution()
    {
        // Letter is 816 × 1056 DIPs (1/96 inch); at 200 dpi that is 1700 × 2200 pixels.
        PrintPlan.RenderPixels(816, 1056, 200).ShouldBe((1700u, 2200u));
    }

    [Fact]
    public void A_very_long_page_is_rendered_no_larger_than_the_cap()
    {
        var (width, height) = PrintPlan.RenderPixels(3.15 * 96, 9600, 200);
        height.ShouldBe(PrintPlan.MaxRenderPixels);
        width.ShouldBeGreaterThan(0u);
        width.ShouldBeLessThan(PrintPlan.MaxRenderPixels);
    }

    [Theory]
    [InlineData(Duplex.Default, CoreWebView2PrintDuplex.Default)]
    [InlineData(Duplex.Simplex, CoreWebView2PrintDuplex.OneSided)]
    [InlineData(Duplex.Vertical, CoreWebView2PrintDuplex.TwoSidedLongEdge)]
    [InlineData(Duplex.Horizontal, CoreWebView2PrintDuplex.TwoSidedShortEdge)]
    public void The_sides_chosen_in_the_print_dialog_reach_the_print(Duplex chosen, CoreWebView2PrintDuplex printed)
    {
        PrintPlan.ToWebView2(chosen).ShouldBe(printed);
    }

    [Fact]
    public void Colour_and_collation_chosen_in_the_print_dialog_reach_the_print()
    {
        PrintPlan.ToWebView2Color(false).ShouldBe(CoreWebView2PrintColorMode.Grayscale);
        PrintPlan.ToWebView2Color(true).ShouldBe(CoreWebView2PrintColorMode.Color);
        PrintPlan.ToWebView2Color(null).ShouldBe(CoreWebView2PrintColorMode.Default);
        PrintPlan.ToWebView2Collation(false).ShouldBe(CoreWebView2PrintCollation.Uncollated);
        PrintPlan.ToWebView2Collation(true).ShouldBe(CoreWebView2PrintCollation.Collated);
        PrintPlan.ToWebView2Collation(null).ShouldBe(CoreWebView2PrintCollation.Default);
    }
}
