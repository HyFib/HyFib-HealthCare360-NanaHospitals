using System.IO;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Printing;
using Pdf = global::Windows.Data.Pdf;
using WinStreams = global::Windows.Storage.Streams;

namespace HyFib.HealthCare360.Desktop.Bridge;

/// <summary>One page of a document rendered to an image, with the page's size in inches.</summary>
internal sealed class RenderedPage(Bitmap image, double widthInches, double heightInches) : IDisposable
{
    public Bitmap Image { get; } = image;

    public double WidthInches { get; } = widthInches;

    public double HeightInches { get; } = heightInches;

    public void Dispose() => Image.Dispose();
}

/// <summary>
/// The fallback print path: the document WebView2 made as a PDF is rendered page by page (Windows' own PDF renderer) and
/// printed through the ordinary Windows print path, as any desktop program prints. It is used only when WebView2 cannot
/// print to a printer itself, so a driver that refuses WebView2's print settings still gets the bill.
/// </summary>
internal static class PdfPagePrinter
{
    private const double RenderDpi = 200;

    public static async Task<IReadOnlyList<RenderedPage>> RenderAsync(Stream pdf)
    {
        using var buffer = new MemoryStream();
        await pdf.CopyToAsync(buffer);
        buffer.Position = 0;

        using var source = buffer.AsRandomAccessStream();
        var document = await Pdf.PdfDocument.LoadFromStreamAsync(source);
        var pages = new List<RenderedPage>();
        try
        {
            for (uint i = 0; i < document.PageCount; i++)
            {
                using var page = document.GetPage(i);
                var size = page.Size;
                var (width, height) = PrintPlan.RenderPixels(size.Width, size.Height, RenderDpi);

                using var output = new WinStreams.InMemoryRandomAccessStream();
                await page.RenderToStreamAsync(output, new Pdf.PdfPageRenderOptions { DestinationWidth = width, DestinationHeight = height });
                using var png = output.GetInputStreamAt(0).AsStreamForRead();
                using var decoded = Image.FromStream(png);
                pages.Add(new RenderedPage(new Bitmap(decoded), size.Width / 96, size.Height / 96));
            }
        }
        catch
        {
            foreach (var page in pages)
            {
                page.Dispose();
            }

            throw;
        }

        if (pages.Count == 0)
        {
            throw new BridgeException("print_failed", "The document had no pages to print.");
        }

        return pages;
    }

    /// <summary>Prints the pages at their own size, shrunk only where a page is larger than the printer's printable area.</summary>
    /// <exception cref="BridgeException">The printer is not installed.</exception>
    public static void Print(PrintChoices chosen, bool landscape, IReadOnlyList<RenderedPage> pages)
    {
        var printerName = chosen.Printer;
        using var document = new PrintDocument
        {
            DocumentName = "HyFib HealthCare360",
            // No "Printing page 1 of 1" window of its own: the screen already says what is printing.
            PrintController = new StandardPrintController(),
        };
        document.PrinterSettings.PrinterName = printerName;
        document.PrinterSettings.Copies = (short)Math.Clamp(chosen.Copies, 1, 20);
        if (!document.PrinterSettings.IsValid)
        {
            throw new BridgeException("printer_not_found", $"The printer '{printerName}' is not installed on this computer.");
        }

        document.DefaultPageSettings.Landscape = landscape;

        // What the person chose in the print dialog's preferences; a choice not made keeps the printer's default.
        if (chosen.Duplex != Duplex.Default && document.PrinterSettings.CanDuplex)
        {
            document.PrinterSettings.Duplex = chosen.Duplex;
        }

        if (chosen.Color is { } color)
        {
            document.DefaultPageSettings.Color = color;
        }

        if (chosen.Collate is { } collate)
        {
            document.PrinterSettings.Collate = collate;
        }

        var index = 0;
        document.BeginPrint += (_, _) => index = 0;
        document.PrintPage += (_, e) =>
        {
            if (e.Graphics is not { } graphics)
            {
                e.HasMorePages = false;
                return;
            }

            // Page units are hundredths of an inch; the visible area is what the printer can print, in this orientation.
            var page = pages[index];
            var area = graphics.VisibleClipBounds;
            var width = page.WidthInches * 100;
            var height = page.HeightInches * 100;
            var scale = PrintPlan.FitScale(width, height, area.Width, area.Height);

            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.DrawImage(page.Image, area.X, area.Y, (float)(width * scale), (float)(height * scale));

            index++;
            e.HasMorePages = index < pages.Count;
        };

        document.Print();
    }
}
