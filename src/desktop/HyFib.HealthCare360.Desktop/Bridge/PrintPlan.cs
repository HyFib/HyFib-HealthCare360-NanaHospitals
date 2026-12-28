using System.Drawing.Printing;
using Microsoft.Web.WebView2.Core;

namespace HyFib.HealthCare360.Desktop.Bridge;

/// <summary>Which page a WebView2 print attempt asks the printer for.</summary>
internal enum PageChoice
{
    /// <summary>The page size the document asks for (A4, 80 mm receipt…) with its margins.</summary>
    RequestedSize,

    /// <summary>The printer's own paper, with the document's margins.</summary>
    PrinterPaper,

    /// <summary>The printer's own paper with WebView2's default margins: the settings least likely to be refused.</summary>
    PrinterPaperDefaultMargins,
}

/// <summary>
/// The rules behind <see cref="PrintService"/>'s attempts, which need no printer, spooler or WebView2.
/// <para>
/// A printer refuses a job whose page it has no paper for: WebView2 then ends the print with <c>OtherError</c> (or throws
/// <see cref="ArgumentException"/>) and nothing reaches paper. That is what happens when an 80 mm receipt is sent to an A4
/// printer such as a reception inkjet. So the requested size is asked for only where the printer lists a paper that fits,
/// a refused attempt is tried again with the printer's own paper, and a document WebView2 still cannot print goes through
/// the Windows print path as page images (<see cref="PdfPagePrinter"/>).
/// </para>
/// </summary>
internal static class PrintPlan
{
    /// <summary>How far a paper's width may differ from the page's, in inches (80 mm rolls are listed as 72–80 mm wide).</summary>
    internal const double WidthTolerance = 0.12;

    /// <summary>The largest side of a rendered page image, in pixels, so a long page cannot exhaust memory.</summary>
    internal const uint MaxRenderPixels = 6000;

    /// <summary>
    /// Whether a printer lists a paper for a page of <paramref name="page"/> inches. Papers are in hundredths of an inch, as
    /// Windows lists them; a paper as wide as the page and at least as tall fits (a receipt roll is taller than any slip).
    /// No usable paper listed means the printer's papers are unknown, which is <c>null</c>, not a refusal.
    /// </summary>
    internal static bool? PaperFits((double Width, double Height) page, IEnumerable<(int Width, int Height)> papers)
    {
        var usable = papers.Where(p => p.Width > 0 && p.Height > 0).ToList();
        if (usable.Count == 0)
        {
            return null;
        }

        return usable.Any(p => Fits(page, p.Width / 100.0, p.Height / 100.0) || Fits(page, p.Height / 100.0, p.Width / 100.0));
    }

    private static bool Fits((double Width, double Height) page, double width, double height) =>
        Math.Abs(width - page.Width) <= WidthTolerance && height >= page.Height - WidthTolerance;

    /// <summary>
    /// The WebView2 attempts for a job, in order. A document with a known page size asks for that size first where the
    /// printer has a paper for it (or its papers are unknown), and for the printer's own paper otherwise; the last attempt
    /// is always the printer's own paper with default margins.
    /// </summary>
    internal static IReadOnlyList<PageChoice> Attempts(bool pageSizeKnown, bool? paperFits) =>
        !pageSizeKnown
            ? new[] { PageChoice.PrinterPaperDefaultMargins }
            : paperFits == false
                ? new[] { PageChoice.PrinterPaper, PageChoice.PrinterPaperDefaultMargins }
                : new[] { PageChoice.RequestedSize, PageChoice.PrinterPaperDefaultMargins };

    /// <summary>The width of what an 80 mm receipt prints, in inches: 72 mm, as the web app lays out every slip for the roll.</summary>
    internal const double ReceiptContentWidth = 72 / 25.4;

    /// <summary>What a receipt keeps clear of the strip its printer cannot print, in inches (1 mm).</summary>
    private const double ReceiptClearance = 1 / 25.4;

    /// <summary>
    /// The margin of a receipt, in inches: its usual one, or wider where the printer cannot print that near the edge. An
    /// office printer leaves 3 to 4 mm of the paper blank, more than a receipt's usual margin, so it cut the first letter off
    /// every line on the left (Nana Hospitals' reception, 28 Dec 2026). It is never so wide that the receipt no longer fits
    /// the paper: on an 80 mm roll it stays centred, in the 72 mm such printers print.
    /// </summary>
    /// <param name="usual">The receipt's own margin.</param>
    /// <param name="unprintable">What the printer leaves blank at the paper's edge; 0 when it is not known.</param>
    /// <param name="paperWidth">The width of the paper the receipt goes on.</param>
    internal static double ReceiptMargin(double usual, double unprintable, double paperWidth)
    {
        var room = (paperWidth - ReceiptContentWidth) / 2;
        return Math.Max(usual, Math.Min(unprintable + ReceiptClearance, room));
    }

    /// <summary>
    /// How much a page image is shrunk to fit the printable area: never enlarged, so an 80 mm receipt on A4 prints at its
    /// own size, and shrunk only as far as needed when the page is larger than what the printer can print.
    /// </summary>
    internal static double FitScale(double width, double height, double availableWidth, double availableHeight)
    {
        if (width <= 0 || height <= 0 || availableWidth <= 0 || availableHeight <= 0)
        {
            return 1;
        }

        return Math.Min(1, Math.Min(availableWidth / width, availableHeight / height));
    }

    /// <summary>The pixel size to render a page of <paramref name="widthDips"/> × <paramref name="heightDips"/> (1/96 inch) at <paramref name="dpi"/>.</summary>
    internal static (uint Width, uint Height) RenderPixels(double widthDips, double heightDips, double dpi)
    {
        var width = Math.Max(1, Math.Ceiling(widthDips / 96 * dpi));
        var height = Math.Max(1, Math.Ceiling(heightDips / 96 * dpi));
        if (Math.Max(width, height) <= MaxRenderPixels)
        {
            return ((uint)width, (uint)height);
        }

        // Too large: the longer side is the cap and the other keeps the page's proportions.
        return width >= height
            ? (MaxRenderPixels, (uint)Math.Max(1, Math.Floor(height * MaxRenderPixels / width)))
            : ((uint)Math.Max(1, Math.Floor(width * MaxRenderPixels / height)), MaxRenderPixels);
    }

    /// <summary>The print dialog's duplex choice as WebView2's: vertical is the long edge, horizontal the short edge.</summary>
    internal static CoreWebView2PrintDuplex ToWebView2(Duplex duplex) => duplex switch
    {
        Duplex.Simplex => CoreWebView2PrintDuplex.OneSided,
        Duplex.Vertical => CoreWebView2PrintDuplex.TwoSidedLongEdge,
        Duplex.Horizontal => CoreWebView2PrintDuplex.TwoSidedShortEdge,
        _ => CoreWebView2PrintDuplex.Default,
    };

    /// <summary>The print dialog's colour choice as WebView2's; none chosen keeps the printer's default.</summary>
    internal static CoreWebView2PrintColorMode ToWebView2Color(bool? color) => color switch
    {
        true => CoreWebView2PrintColorMode.Color,
        false => CoreWebView2PrintColorMode.Grayscale,
        null => CoreWebView2PrintColorMode.Default,
    };

    /// <summary>The print dialog's collation choice as WebView2's; none chosen keeps the printer's default.</summary>
    internal static CoreWebView2PrintCollation ToWebView2Collation(bool? collate) => collate switch
    {
        true => CoreWebView2PrintCollation.Collated,
        false => CoreWebView2PrintCollation.Uncollated,
        null => CoreWebView2PrintCollation.Default,
    };
}
