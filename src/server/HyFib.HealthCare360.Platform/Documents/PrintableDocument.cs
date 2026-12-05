using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using HyFib.HealthCare360.Platform.Localization;

namespace HyFib.HealthCare360.Platform.Documents;

[JsonConverter(typeof(JsonStringEnumConverter<DocumentPageSize>))]
public enum DocumentPageSize
{
    A4 = 0,
    A5,

    /// <summary>US Letter (8.5 × 11 inches), for a hospital that buys it.</summary>
    Letter,

    /// <summary>An 80 mm roll, as the receipt printers take.</summary>
    Receipt80,
}

/// <summary>
/// That a document is a reprint of one issued before (TPL-03): the word is printed across every page, and a line at the
/// top of each copy names the reprint, so it is never taken for the original.
/// </summary>
/// <param name="Number">Which reprint this is: 1 for the first print after the original.</param>
/// <param name="FirstIssuedAt">When the original was printed.</param>
/// <param name="PrintedAt">When this reprint was made.</param>
/// <param name="Watermark">The word printed across the page (<see cref="PrintTemplate.Watermark"/>).</param>
/// <param name="PrintedBy">Who printed it, when known.</param>
public sealed record DocumentReprint(int Number, DateTimeOffset FirstIssuedAt, DateTimeOffset PrintedAt, string Watermark, string? PrintedBy = null);

/// <summary>
/// A document laid out for paper: the page (size, margins, and a running footer with page numbers), the house style,
/// and the document's own body and styles. The same HTML is printed by the browser at the counter and turned into the
/// PDF that is downloaded or sent to the patient, so every copy of a document is the same.
/// </summary>
public sealed partial record PrintableDocument
{
    /// <summary>The page title: shown by the print dialog and as the PDF's title.</summary>
    public required string Title { get; init; }

    /// <summary>The download name without extension, for example "lab-report-NHLAB2600012". Made safe on the way in.</summary>
    public required string FileName
    {
        get => _fileName;
        init => _fileName = SafeFileName(value);
    }

    public required Html Body { get; init; }

    public DocumentPageSize PageSize { get; init; } = DocumentPageSize.A4;

    public bool Landscape { get; init; }

    /// <summary>The document's own CSS. It is written in the code, never built from data.</summary>
    public string? Styles { get; init; }

    /// <summary>
    /// Plain text printed at the foot of every page with the page numbers: who and what the page belongs to (for example
    /// the patient, UHID and report number), so a loose page can always be matched to its document.
    /// </summary>
    public string? Footer { get; init; }

    /// <summary>
    /// The document's language (the html lang attribute): "hi" for a document in Hindi, so the browser picks Hindi
    /// hyphenation and line breaking and screen readers a Hindi voice.
    /// </summary>
    public string Language { get; init; } = "en";

    /// <summary>
    /// How the hospital prints this kind of document (<see cref="PrintTemplate"/>): the paper and its orientation, the
    /// margins (on pre-printed stationery they leave its letterhead and footer blank), the text size, the footer line, and
    /// the signatories and closing note that end the document. The letterhead itself is part of the body, which leaves it
    /// out on pre-printed paper (<see cref="DocumentParts.Letterhead"/>).
    /// </summary>
    public PrintTemplate? Template { get; init; }

    /// <summary>
    /// The copies one print makes, each with the label printed at its top ("ORIGINAL FOR RECIPIENT", "Office copy"; null
    /// for none). Each copy starts on a new page. Null or empty prints one copy with no label.
    /// </summary>
    public IReadOnlyList<string?>? Copies { get; init; }

    /// <summary>Set when this print is a reprint of a document issued before: it is marked so on every page.</summary>
    public DocumentReprint? Reprint { get; init; }

    /// <summary>The paper it prints on: the template's choice, else the document's own.</summary>
    public DocumentPageSize PrintedPageSize => Template?.Paper ?? PageSize;

    /// <summary>Whether it prints landscape: the template's choice, else the document's own. An 80 mm roll prints upright.</summary>
    public bool PrintedLandscape => PrintedPageSize != DocumentPageSize.Receipt80 && (Template?.Landscape ?? Landscape);

    private readonly string _fileName = "document";

    /// <summary>The complete page. Scripts and network access are forbidden by its own content security policy.</summary>
    public string ToHtml()
    {
        var landscape = PrintedLandscape ? " landscape" : "";
        var template = Template ?? PrintTemplate.Default;
        var (size, top, side, bottom) = PrintedPageSize switch
        {
            DocumentPageSize.A5 => ("A5", 10, 10, 14),
            DocumentPageSize.Letter => ("letter", 12, 12, 16),
            DocumentPageSize.Receipt80 => ("80mm 297mm", 3, 3, 6),
            _ => ("A4", 12, 12, 16),
        };
        (top, side, bottom) = (template.MarginTopMm ?? top, template.MarginSideMm ?? side, template.MarginBottomMm ?? bottom);
        var (topSpace, bottomSpace) = template.ReservesStationery
            ? (Math.Clamp(template.TopSpaceMm, 0, PrintTemplate.MaxSpaceMm), Math.Clamp(template.BottomSpaceMm, 0, PrintTemplate.MaxSpaceMm))
            : (0, 0);
        var margin = string.Create(CultureInfo.InvariantCulture, $"{top + topSpace}mm {side}mm {bottom + bottomSpace}mm");
        var closing = template.ClosingNote is { Length: > 0 } note ? Html.Of($"<div class=\"closing-note\">{Html.Lines(note)}</div>") : Html.Empty;
        var end = (Signatories(template) + closing).ToString();

        // The running footer keeps to the document's own band, above the stationery's printed footer. The template's footer
        // line comes first, on a line of its own.
        var footerBox = bottomSpace > 0 ? string.Create(CultureInfo.InvariantCulture, $"padding-bottom: {bottomSpace}mm; ") : "";
        var footerText = string.Join('\n', new[] { template.FooterText, Footer }.Where(t => !string.IsNullOrEmpty(t)));
        var footerLines = footerText.Contains('\n', StringComparison.Ordinal) ? "white-space: pre-wrap; " : "";
        var footer = footerText.Length > 0
            ? $"@bottom-left {{ content: {CssString(footerText)}; {footerBox}{footerLines}{FooterFont} }}"
            : "";

        // Hindi or Tamil text (a translated document, the directions on a prescription, a name typed in its own script)
        // brings its own font, so it prints the same on every computer.
        var pages = Pages(Body.ToString(), end, Copies is { Count: > 0 } copies ? copies : [null]);
        var fonts = DocumentFonts.For(string.Concat(Title, footerText, pages));
        var zoom = template.BaseFontSizePt is { } points && points != PrintTemplate.HouseFontSizePt
            ? string.Create(CultureInfo.InvariantCulture, $"body {{ zoom: {points / (decimal)PrintTemplate.HouseFontSizePt:0.###}; }}\n")
            : "";
        var html = new StringBuilder(pages.Length + fonts.Length + 4096);
        html.Append("<!doctype html>\n<html lang=\"").Append(Html.Encode(Language)).Append("\">\n<head>\n<meta charset=\"utf-8\">\n")
            .Append("<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; img-src data:; style-src 'unsafe-inline'; font-src data:\">\n")
            .Append("<title>").Append(Html.Encode(Title)).Append("</title>\n<style>\n")
            .Append(fonts)
            .Append(CultureInfo.InvariantCulture, $"@page {{ size: {size}{landscape}; margin: {margin}; {footer} ")
            .Append(CultureInfo.InvariantCulture, $"@bottom-right {{ content: {PageNumbers(Language)}; {footerBox}{FooterFont} }} }}\n")
            .Append(HouseStyle)
            .Append(zoom)
            .Append(Styles)
            .Append("\n</style>\n</head>\n<body>\n")
            .Append(pages)
            .Append("\n</body>\n</html>\n");
        return html.ToString();
    }

    /// <summary>
    /// The body once for each copy, each copy on new pages with its label at the top and the template's signatories and
    /// closing note at its end. A reprint is marked across every page and at the top of each copy.
    /// </summary>
    private string Pages(string body, string end, IReadOnlyList<string?> copies)
    {
        if (copies.Count == 1 && copies[0] is null && Reprint is null)
        {
            return body + end;
        }

        var pages = new StringBuilder((body.Length + end.Length + 512) * copies.Count);
        if (Reprint is { } reprint)
        {
            pages.Append(Html.Of($"<div class=\"tpl-watermark\" aria-hidden=\"true\">{reprint.Watermark}</div>").ToString());
        }

        for (var index = 0; index < copies.Count; index++)
        {
            pages.Append(index == 0 ? "<section class=\"tpl-copy\">" : "<section class=\"tpl-copy tpl-next\">")
                .Append(copies[index] is { Length: > 0 } label ? Html.Of($"<div class=\"tpl-copy-label\">{label}</div>").ToString() : "")
                .Append(ReprintLine())
                .Append(body)
                .Append(end)
                .Append("</section>");
        }

        return pages.ToString();
    }

    private string ReprintLine()
    {
        if (Reprint is not { } reprint)
        {
            return "";
        }

        var by = reprint.PrintedBy is { Length: > 0 } name ? Html.Of($" by {name}") : Html.Empty;
        return Html.Of($"""<div class="tpl-reprint">{reprint.Watermark} · REPRINT {reprint.Number} of a document first issued on {DocumentFormat.DateTime(reprint.FirstIssuedAt)} · printed on {DocumentFormat.DateTime(reprint.PrintedAt)}{by}. This is not the original.</div>""").ToString();
    }

    /// <summary>The template's signature blocks: space to sign, then the label, the name and the designation.</summary>
    private static Html Signatories(PrintTemplate template) =>
        template.Signatories is not { Count: > 0 } signatories
            ? Html.Empty
            : Html.Of($"""<section class="tpl-signs">{signatories.Select(Signatory)}</section>""");

    private static Html Signatory(TemplateSignatory signatory) => Html.Of($"""
        <div class="tpl-sign"><div class="tpl-sign-space"></div><div class="tpl-sign-label">{signatory.Label}</div>{(signatory.Name is { } name ? Html.Of($"<div class=\"tpl-sign-name\">{name}</div>") : Html.Empty)}{(signatory.Designation is { } designation ? Html.Of($"<div class=\"muted\">{designation}</div>") : Html.Empty)}</div>
        """);

    public PdfSource ToPdfSource() => new(ToHtml());

    /// <summary>
    /// A CSS string literal. Quotes and backslashes are escaped, and so are angle brackets and control characters, so
    /// the text can neither end the string nor the surrounding style element.
    /// </summary>
    internal static string CssString(string text)
    {
        var css = new StringBuilder(text.Length + 2).Append('"');
        foreach (var ch in text)
        {
            if (ch is '"' or '\\' or '<' or '>' or '&' || char.IsControl(ch))
            {
                css.Append('\\').Append(((int)ch).ToString("X", CultureInfo.InvariantCulture)).Append(' ');
            }
            else
            {
                css.Append(ch);
            }
        }

        return css.Append('"').ToString();
    }

    /// <summary>
    /// "Page 2 of 3" in the document's language, as CSS content: <c>"Page " counter(page) " of " counter(pages)</c>.
    /// </summary>
    internal static string PageNumbers(string language)
    {
        var text = PatientTexts.Catalog.Text(language, "doc.page_of");
        var parts = PagePlaceholder().Split(text)
            .Select((part, index) => index % 2 == 1 ? $"counter({part})" : part.Length == 0 ? null : CssString(part));
        return string.Join(' ', parts.Where(part => part is not null));
    }

    internal static string SafeFileName(string? name)
    {
        var safe = UnsafeFileNameCharacters().Replace((name ?? "").Trim(), "-").Trim('-', '.');
        return safe.Length == 0 ? "document" : safe.Length > 120 ? safe[..120] : safe;
    }

    private const string FooterFont = "font: 7.5pt " + DocumentFonts.Families + ", sans-serif; color: #555;";

    // Matches the staff app's print base (packages/core printDocument) so documents look the same wherever they print.
    private const string HouseStyle = """
        * { box-sizing: border-box; }
        html { -webkit-print-color-adjust: exact; print-color-adjust: exact; }
        body { margin: 0; font-family: "Segoe UI", "HC360 Devanagari", "HC360 Tamil", "Nirmala UI", system-ui, sans-serif; font-size: 10pt; line-height: 1.35; color: #111; }
        h1, h2, h3 { margin: 0; break-after: avoid; }
        p { margin: 0 0 4px; }
        table { width: 100%; border-collapse: collapse; }
        th, td { text-align: left; vertical-align: top; padding: 3px 4px; }
        thead { display: table-header-group; }
        tr, .keep { break-inside: avoid; }
        .keep-next { break-after: avoid; }
        img { max-width: 100%; }
        .muted { color: #555; }
        .small { font-size: 8.5pt; color: #444; }
        .right { text-align: right; }
        .center { text-align: center; }
        .nowrap { white-space: nowrap; }
        .mono { font-family: Consolas, "Cascadia Mono", monospace; }
        .closing-note { margin-top: 10px; font-size: 8.5pt; color: #333; break-inside: avoid; }
        .tpl-lines { text-align: center; font-size: 8.5pt; color: #333; margin-top: 3px; }
        .tpl-copy-label { text-align: right; font-size: 8.5pt; font-weight: 700; letter-spacing: 0.5px; text-transform: uppercase; margin-bottom: 2px; }
        .tpl-next { break-before: page; }
        .tpl-reprint { border: 1.5px solid #B10E1C; color: #B10E1C; text-align: center; font-weight: 700; font-size: 8.5pt; padding: 2px 4px; margin-bottom: 6px; }
        .tpl-watermark { position: fixed; top: 42%; left: 0; right: 0; text-align: center; transform: rotate(-30deg); font-size: 60pt; font-weight: 700; letter-spacing: 6px; color: rgba(177, 14, 28, 0.13); z-index: 0; pointer-events: none; }
        .tpl-signs { display: flex; gap: 24px; justify-content: flex-end; flex-wrap: wrap; margin-top: 14px; break-inside: avoid; }
        .tpl-sign { text-align: center; min-width: 45mm; }
        .tpl-sign-space { height: 14mm; border-bottom: 1px solid #666; margin-bottom: 2px; }
        .tpl-sign-label { font-weight: 700; }

        """;

    [GeneratedRegex(@"[^A-Za-z0-9._-]+", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex UnsafeFileNameCharacters();

    // Split keeps the captured name: "Page {page} of {pages}" → "Page ", "page", " of ", "pages", "".
    [GeneratedRegex(@"\{(page|pages)\}", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex PagePlaceholder();
}
