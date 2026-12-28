using System.Drawing.Printing;
using Microsoft.Web.WebView2.Core;
using Serilog;

namespace HyFib.HealthCare360.Desktop.Bridge;

internal sealed record PrinterInfo(string Name, bool IsDefault);

/// <summary>
/// The printer a job goes to and how: copies, and the duplex, colour and collation chosen in the print dialog's preferences
/// (<c>null</c> or <see cref="Duplex.Default"/>: the printer's own default).
/// </summary>
internal sealed record PrintChoices(string Printer, int Copies, Duplex Duplex = Duplex.Default, bool? Color = null, bool? Collate = null);

/// <summary>What the print dialog is to open with: the printer and copies to offer.</summary>
internal sealed record ChoosePrinterRequest(string? PrinterName = null, int? Copies = null);

/// <summary>
/// The person's answer to the print dialog, for the page to send back in the <see cref="PrintHtmlRequest"/> of the document
/// it then prints.
/// </summary>
internal sealed record ChosenPrinter(string PrinterName, int Copies, Duplex Duplex, bool? Color, bool? Collate)
{
    public static ChosenPrinter? From(PrintChoices? choices) =>
        choices is null ? null : new(choices.Printer, choices.Copies, choices.Duplex, choices.Color, choices.Collate);
}

/// <param name="Duplex">With <paramref name="Color"/> and <paramref name="Collate"/>, as the person chose (<see cref="ChosenPrinter"/>).</param>
internal sealed record PrintHtmlRequest(
    string Html,
    string? PrinterName,
    bool? Silent,
    int? Copies,
    string? PageSize,
    bool? Landscape,
    Duplex? Duplex = null,
    bool? Color = null,
    bool? Collate = null)
{
    /// <summary>How a silent job prints: to the printer it names, with the choices it carries.</summary>
    public PrintChoices NamedChoices() => new(
        PrinterName!,
        Math.Clamp(Copies ?? 1, 1, 20),
        Duplex is { } duplex && Enum.IsDefined(duplex) ? duplex : System.Drawing.Printing.Duplex.Default,
        Color,
        Collate);
}

/// <summary>
/// Prints HTML documents (bills, token slips, wristbands, reports) through an invisible WebView2 with scripts
/// disabled. Silent jobs go straight to the printer they name, which is what counters and wards need (the staff app
/// names the printer this computer uses for that kind of print). A silent job that names no printer gets the Windows
/// print dialog, so nothing is printed on whichever printer happens to be the Windows default.
/// <para>
/// Every job is printed to a known printer and awaited until the spooler has it (<see cref="PrintToAsync"/>). A printer that
/// has no paper for the page, or refuses WebView2's settings, gets the job on its own paper, and failing that through the
/// Windows print path (<see cref="PrintPlan"/>), so a bill is not lost to a driver quirk.
/// </para>
/// <para>
/// The spooler accepts a job for a paused or offline printer and holds it, so a job accepted is not a job on paper. Once
/// it is accepted the printer's state is read (<see cref="PrinterStatus"/>), and a printer that is paused, offline or
/// reporting a fault is told to the screen as a queued job (<see cref="PrintOutcome"/>), not as a print.
/// </para>
/// </summary>
internal sealed class PrintService(CoreWebView2Environment environment, IntPtr ownerWindow)
{
    // Width × height in inches for the page sizes the web app uses (see packages/core/src/print/print.ts). The wristband
    // is an adult band, 1 × 11 inches, printed along its length.
    internal static readonly IReadOnlyDictionary<string, (double Width, double Height)> PageSizes =
        new Dictionary<string, (double Width, double Height)>(StringComparer.OrdinalIgnoreCase)
        {
            ["A4"] = (8.27, 11.69),
            ["A5"] = (5.83, 8.27),
            ["Receipt80"] = (3.15, 11.0),
            ["Label50x25"] = (1.97, 0.98),
            ["Wristband"] = (1.0, 11.0),
        };

    /// <summary>Thermal stock (receipts, labels, wristbands) prints almost to the edge; paper keeps a 0.4 inch margin.</summary>
    internal static double Margin(string pageSize) =>
        pageSize.StartsWith("Receipt", StringComparison.OrdinalIgnoreCase)
        || pageSize.StartsWith("Label", StringComparison.OrdinalIgnoreCase)
        || pageSize.Equals("Wristband", StringComparison.OrdinalIgnoreCase)
            ? 0.05
            : 0.4;

    private static bool IsReceipt(string? pageSize) => pageSize?.StartsWith("Receipt", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Silent only to a named printer: without one the person chooses in the print dialog.</summary>
    internal static bool PrintsSilently(PrintHtmlRequest request) => request.Silent == true && !string.IsNullOrWhiteSpace(request.PrinterName);

    private readonly SemaphoreSlim _gate = new(1, 1);

    public static IReadOnlyList<PrinterInfo> ListPrinters()
    {
        var defaultName = new PrinterSettings().PrinterName;
        return PrinterSettings.InstalledPrinters.Cast<string>()
            .Select(name => new PrinterInfo(name, string.Equals(name, defaultName, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(p => p.IsDefault)
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// The installed printer a job names, as Windows spells it. Pages may print only to printers installed on this
    /// computer: a name Windows does not list, a shared queue on another computer (<c>\\host\queue</c>) among them,
    /// is refused rather than opened, so a page cannot send printer commands anywhere on the network.
    /// </summary>
    /// <exception cref="BridgeException">The printer is not installed on this computer.</exception>
    internal static string InstalledPrinter(string? name, IEnumerable<string> installed)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new BridgeException("bad_request", "Choose a printer.");
        }

        return installed.FirstOrDefault(p => string.Equals(p, name, StringComparison.OrdinalIgnoreCase))
               ?? throw new BridgeException(
                   "printer_not_found",
                   name.StartsWith(@"\\", StringComparison.Ordinal)
                       ? $"The printer '{name}' is not installed on this computer. "
                         + "Add it in Windows Settings › Printers and scanners first."
                       : $"The printer '{name}' is not installed on this computer.");
    }

    /// <summary>
    /// Asks the person which printer, in the Windows print dialog, before there is a document to print: the staff app then
    /// fetches the document (which enters a bill in the server's issued-document register) only once somebody chose to
    /// print it. <c>null</c> when they closed the dialog.
    /// </summary>
    public async Task<ChosenPrinter?> ChooseAsync(ChoosePrinterRequest request)
    {
        await _gate.WaitAsync();
        try
        {
            // The name is only what the dialog opens on, so one that is not installed is left out, not refused.
            var offered = PrinterSettings.InstalledPrinters.Cast<string>()
                .FirstOrDefault(p => string.Equals(p, request.PrinterName, StringComparison.OrdinalIgnoreCase));
            var chosen = ChoosePrinter(offered, request.Copies);
            if (chosen is null)
            {
                Log.Information("The print dialog was closed without printing");
            }

            return ChosenPrinter.From(chosen);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Prints a document and says whether it reached a printer that can print it. A job with no printer named (or not
    /// silent) first asks the person which printer, in the Windows print dialog; closing that dialog prints nothing and
    /// returns <c>null</c>.
    /// </summary>
    public async Task<PrintOutcome?> PrintHtmlAsync(PrintHtmlRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Html) || request.Html.Length > 1_500_000)
        {
            throw new BridgeException("bad_request", "The document is empty or too large to print.");
        }

        if (request.PrinterName is { } name && !PrinterSettings.InstalledPrinters.Cast<string>().Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            throw new BridgeException("printer_not_found", $"The printer '{name}' is not installed on this computer.");
        }

        // One job at a time keeps slips from interleaving on shared counter printers.
        await _gate.WaitAsync();
        CoreWebView2Controller? controller = null;
        PrintOutcome? outcome = null;
        try
        {
            controller = await environment.CreateCoreWebView2ControllerAsync(ownerWindow);
            controller.IsVisible = false;
            var view = controller.CoreWebView2;
            view.Settings.IsScriptEnabled = false;
            view.Settings.AreDefaultContextMenusEnabled = false;

            var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            view.NavigationCompleted += (_, e) => loaded.TrySetResult(e.IsSuccess);
            view.NavigateToString(request.Html);
            if (!await loaded.Task.WaitAsync(TimeSpan.FromSeconds(20)))
            {
                throw new BridgeException("print_failed", "The document could not be prepared for printing.");
            }

            // The printer is the one the job names, or the one the person picks. WebView2's own print dialog is not used: it
            // returns before anything is printed, so the document could be closed while the person was still choosing or
            // while the job spooled, and nothing reached paper.
            var chosen = PrintsSilently(request)
                ? request.NamedChoices()
                : ChoosePrinter(request.PrinterName, request.Copies);
            if (chosen is not null)
            {
                await PrintToAsync(view, request, chosen);

                // The spooler took the job. Whether it can reach paper is the queue's state, read now.
                var printer = chosen.Printer;
                var condition = await Task.Run(() => PrinterStatus.Read(printer)) ?? PrinterCondition.Ready;
                outcome = PrinterStatus.Outcome(printer, condition);
            }
            else
            {
                Log.Information("The print dialog was closed without printing");
            }
        }
        finally
        {
            controller?.Close();
            _gate.Release();
        }

        if (outcome is not null && outcome.Status != PrintOutcome.Printed)
        {
            Log.Warning("Print to {Printer} queued but not printing: {Status}", outcome.Printer, outcome.Status);
        }

        return outcome;
    }

    /// <summary>
    /// The Windows print dialog, owned by the app's window: the printer, copies and preferences chosen (single- or
    /// double-sided, colour, collation), or <c>null</c> if closed.
    /// </summary>
    private PrintChoices? ChoosePrinter(string? printerName, int? copies)
    {
        // The classic dialog, not the extended one: Windows 11 replaces the extended one with its own, whose preview pane says
        // "This app doesn't support print preview" for a desktop app, which reads as a fault to the person printing.
        using var dialog = new System.Windows.Forms.PrintDialog
        {
            UseEXDialog = false,
            AllowSomePages = false,
            AllowSelection = false,
            AllowCurrentPage = false,
            AllowPrintToFile = false,
        };
        if (printerName is { } named)
        {
            dialog.PrinterSettings.PrinterName = named;
        }

        dialog.PrinterSettings.Copies = (short)Math.Clamp(copies ?? 1, 1, 20);
        if (dialog.ShowDialog(new OwnerWindow(ownerWindow)) != System.Windows.Forms.DialogResult.OK)
        {
            return null;
        }

        var chosen = dialog.PrinterSettings;
        bool? color = null;
        try
        {
            color = chosen.DefaultPageSettings.Color;
        }
        catch (InvalidPrinterException ex)
        {
            Log.Warning(ex, "Could not read the colour chosen for {Printer}", chosen.PrinterName);
        }

        return new PrintChoices(chosen.PrinterName, Math.Clamp((int)chosen.Copies, 1, 20), chosen.Duplex, color, chosen.Collate);
    }

    /// <summary>
    /// Prints the loaded document to <paramref name="printer"/> and returns once the spooler has the job. WebView2 is tried
    /// first, with the attempts <see cref="PrintPlan.Attempts"/> gives; if the printer refuses every one, the same document
    /// is printed as page images through the Windows print path (<see cref="PdfPagePrinter"/>).
    /// </summary>
    /// <exception cref="BridgeException">No path could print the document.</exception>
    private async Task PrintToAsync(CoreWebView2 view, PrintHtmlRequest request, PrintChoices chosen)
    {
        var printer = chosen.Printer;
        var sizeKnown = PageSizes.TryGetValue(request.PageSize ?? string.Empty, out var size);
        var fits = sizeKnown ? await Task.Run(() => PaperFitsPrinter(printer, size)) : null;
        var edge = IsReceipt(request.PageSize) ? await Task.Run(() => PaperEdge(printer)) : null;

        CoreWebView2PrintStatus? last = null;
        foreach (var choice in PrintPlan.Attempts(sizeKnown, fits))
        {
            try
            {
                var status = await view.PrintAsync(Settings(request, chosen, choice, size, edge));
                Log.Information("Print to {Printer} ({PageSize}, {Choice}) ended with {Status}", printer, request.PageSize ?? "(printer's)", choice, status);
                if (status == CoreWebView2PrintStatus.Succeeded)
                {
                    return;
                }

                last = status;
            }
            catch (ArgumentException ex)
            {
                // WebView2 throws when the printer cannot take these settings (a page size or margins it has no paper for).
                Log.Warning(ex, "The printer {Printer} refused the print settings ({PageSize}, {Choice})", printer, request.PageSize ?? "(printer's)", choice);
            }
        }

        try
        {
            using var pdf = await view.PrintToPdfStreamAsync(Settings(request, null, sizeKnown ? PageChoice.RequestedSize : PageChoice.PrinterPaperDefaultMargins, size, null));
            var pages = await PdfPagePrinter.RenderAsync(pdf);
            try
            {
                await Task.Run(() => PdfPagePrinter.Print(chosen, request.Landscape == true, pages));
            }
            finally
            {
                foreach (var page in pages)
                {
                    page.Dispose();
                }
            }

            Log.Information("Printed {Pages} page(s) to {Printer} through the Windows print path after WebView2 ended with {Status}", pages.Count, printer, last);
        }
        catch (Exception ex) when (ex is not BridgeException)
        {
            Log.Error(ex, "Printing to {Printer} failed on every path; WebView2 last ended with {Status}", printer, last);
            throw last == CoreWebView2PrintStatus.PrinterUnavailable
                ? new BridgeException("printer_unavailable", "The printer is offline or out of paper.")
                : new BridgeException("print_failed", "Printing failed. Check that the printer is on and has paper, then try again.");
        }
    }

    /// <summary>
    /// WebView2's settings for one attempt; with no <paramref name="chosen"/> printer, for making the PDF, which is drawn
    /// inside the printer's printable area anyway.
    /// </summary>
    private CoreWebView2PrintSettings Settings(
        PrintHtmlRequest request, PrintChoices? chosen, PageChoice choice, (double Width, double Height) size, (double Unprintable, double PaperWidth)? edge)
    {
        var settings = environment.CreatePrintSettings();
        settings.ShouldPrintBackgrounds = true;
        settings.ShouldPrintHeaderAndFooter = false;
        settings.Orientation = request.Landscape == true ? CoreWebView2PrintOrientation.Landscape : CoreWebView2PrintOrientation.Portrait;
        if (chosen is not null)
        {
            settings.PrinterName = chosen.Printer;
            settings.Copies = chosen.Copies;
            settings.Duplex = PrintPlan.ToWebView2(chosen.Duplex);
            settings.ColorMode = PrintPlan.ToWebView2Color(chosen.Color);
            settings.Collation = PrintPlan.ToWebView2Collation(chosen.Collate);
        }

        if (choice == PageChoice.RequestedSize)
        {
            settings.PageWidth = size.Width;
            settings.PageHeight = size.Height;
        }

        if (choice != PageChoice.PrinterPaperDefaultMargins && request.PageSize is not null)
        {
            var margin = Margin(request.PageSize);
            if (edge is { } paper)
            {
                margin = PrintPlan.ReceiptMargin(margin, paper.Unprintable, choice == PageChoice.RequestedSize ? size.Width : paper.PaperWidth);
            }

            settings.MarginTop = settings.MarginBottom = settings.MarginLeft = settings.MarginRight = margin;
        }

        return settings;
    }

    /// <summary>Whether the printer lists a paper for the page, or <c>null</c> when its papers cannot be read.</summary>
    private static bool? PaperFitsPrinter(string printer, (double Width, double Height) size)
    {
        try
        {
            var settings = new PrinterSettings { PrinterName = printer };
            if (!settings.IsValid)
            {
                return null;
            }

            var papers = settings.PaperSizes.Cast<PaperSize>().Select(p => (p.Width, p.Height)).ToList();
            var fits = PrintPlan.PaperFits(size, papers);
            if (fits == false)
            {
                Log.Information("The printer {Printer} lists no {Width}×{Height} in paper; its own paper is used", printer, size.Width, size.Height);
            }

            return fits;
        }
        catch (Exception ex) when (ex is InvalidPrinterException or System.ComponentModel.Win32Exception)
        {
            Log.Warning(ex, "Could not read the papers of {Printer}", printer);
            return null;
        }
    }

    /// <summary>
    /// What a printer leaves blank at the edge of its own paper, and that paper's width, in inches; <c>null</c> when it does
    /// not say. The wider of its two blank strips, since a driver may report them for the paper turned.
    /// </summary>
    private static (double Unprintable, double PaperWidth)? PaperEdge(string printer)
    {
        try
        {
            var settings = new PrinterSettings { PrinterName = printer };
            if (!settings.IsValid)
            {
                return null;
            }

            var page = settings.DefaultPageSettings;
            var edge = Math.Max(page.HardMarginX, page.HardMarginY) / 100.0;
            var width = page.PaperSize.Width / 100.0;
            Log.Information("The printer {Printer} leaves {Edge} in blank at the edge of its {Width} in wide paper", printer, edge, width);
            return (edge, width);
        }
        catch (Exception ex) when (ex is InvalidPrinterException or System.ComponentModel.Win32Exception)
        {
            Log.Warning(ex, "Could not read what {Printer} leaves blank at the edge of its paper", printer);
            return null;
        }
    }

    private sealed class OwnerWindow(IntPtr handle) : System.Windows.Forms.IWin32Window
    {
        public IntPtr Handle => handle;
    }
}
