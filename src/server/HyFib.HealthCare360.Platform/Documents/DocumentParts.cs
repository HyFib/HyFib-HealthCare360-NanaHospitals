namespace HyFib.HealthCare360.Platform.Documents;

/// <summary>Someone who signs a document: their name, qualification and council registration (UX-09), and signature image.</summary>
public sealed record DocumentSignatory(string Name, string? Qualification, string? RegistrationNumber, ImageData? Signature);

/// <summary>
/// Parts shared by the hospital's documents, in the house layout of the A4 reports: letterhead, a two-column block of
/// labelled values, signatories and the QR verification block. Documents that use them add <see cref="Styles"/>.
/// </summary>
public static class DocumentParts
{
    /// <summary>The CSS for these parts.</summary>
    public const string Styles = """
        .lh { display: flex; gap: 12px; align-items: center; border-bottom: 2px solid #045E80; padding-bottom: 6px; }
        .lh .logo { max-height: 18mm; max-width: 40mm; object-fit: contain; }
        .lh .facility { font-size: 15pt; font-weight: 700; color: #045E80; }
        .lh .aside { margin-left: auto; text-align: right; }
        .doc-title { text-align: center; font-size: 12pt; letter-spacing: 1px; text-transform: uppercase; margin: 8px 0 6px; }
        .banner { border: 1.5px solid #B10E1C; color: #B10E1C; text-align: center; font-weight: 700; padding: 3px; margin-bottom: 6px; }
        .fields { display: grid; grid-template-columns: 1fr 1fr; gap: 2px 16px; border: 1px solid #999; border-radius: 4px; padding: 6px 8px; margin-bottom: 8px; }
        .fields .cell { display: flex; gap: 6px; }
        .fields .label { color: #555; min-width: 30mm; }
        .fields .value { font-weight: 600; }
        .signs { display: flex; gap: 24px; justify-content: flex-end; flex-wrap: wrap; }
        .sign { text-align: center; min-width: 45mm; }
        .sign .sign-img { max-height: 14mm; max-width: 45mm; }
        .sign .sign-space { height: 14mm; }
        .sign .sign-name { font-weight: 700; border-top: 1px solid #666; padding-top: 2px; }
        .verify { display: flex; gap: 8px; align-items: center; margin-top: 10px; break-inside: avoid; }
        .verify .qr { width: 24mm; height: 24mm; }
        .verify .verify-text { font-size: 8.5pt; }
        .verify .url { word-break: break-all; }
        .end { text-align: center; margin-top: 8px; font-size: 8.5pt; color: #555; }

        """;

    /// <summary>
    /// The letterhead: logo, name, address, "Phone · e-mail", accreditation and the facility's own letterhead line, then
    /// the template's header lines. <paramref name="aside"/> goes on the right (a doctor's block, say). On pre-printed
    /// stationery, or with no letterhead, only the aside and the header lines are printed: the paper has the rest. Its few
    /// words are in <paramref name="text"/>'s language (English by default).
    /// </summary>
    public static Html Letterhead(DocumentLetterhead letterhead, Html aside = default, DocumentText? text = null)
    {
        ArgumentNullException.ThrowIfNull(letterhead);
        text ??= DocumentText.English;
        var lines = HeaderLines(letterhead.Template);
        if (!letterhead.Template.PrintsLetterhead)
        {
            return aside.IsEmpty ? lines : Html.Of($"<header class=\"lh preprinted\"><div class=\"aside\">{aside}</div></header>{lines}");
        }

        var contact = string.Join(" · ", new[] { letterhead.Phone is { } phone ? text.Format("doc.phone", ("phone", phone)) : null, letterhead.Email }.Where(c => c is not null));
        return Html.Of($"""
            <header class="lh">
              {Html.Image(letterhead.Logo, "", "logo")}
              <div>
                <div class="facility">{letterhead.Name}</div>
                {Line(letterhead.Address)}
                {Line(contact)}
                {Line(letterhead.NabhNumber is { } nabh ? text.Format("doc.nabh_accreditation", ("number", nabh)) : null)}
                {Line(letterhead.Note)}
              </div>
              {(aside.IsEmpty ? Html.Empty : Html.Of($"<div class=\"aside\">{aside}</div>"))}
            </header>
            {lines}
            """);
    }

    /// <summary>
    /// The template's header lines (TPL-02), centred under the letterhead: plain text, one line each. Documents with a
    /// letterhead of their own put them under it too.
    /// </summary>
    public static Html HeaderLines(PrintTemplate? template) =>
        template?.HeaderLines is { Count: > 0 } lines
            ? Html.Of($"<div class=\"tpl-lines\">{Html.Join(lines.Select(line => Html.Of($"<div>{line}</div>")))}</div>")
            : Html.Empty;

    /// <summary>The document's title, centred under the letterhead.</summary>
    public static Html Title(string title) => Html.Of($"<h1 class=\"doc-title\">{title}</h1>");

    /// <summary>A warning across the page, for a copy that must not be taken for the final document.</summary>
    public static Html Banner(string? text) => text is null ? Html.Empty : Html.Of($"<div class=\"banner\">{text}</div>");

    /// <summary>Labelled values in two columns (patient, numbers, dates). A missing value prints as a dash.</summary>
    public static Html Fields(IEnumerable<(string Label, string? Value)> fields) =>
        Html.Of($"""<section class="fields">{fields.Select(f => Html.Of($"<div class=\"cell\"><span class=\"label\">{f.Label}</span><span class=\"value\">{f.Value ?? DocumentFormat.Missing}</span></div>"))}</section>""");

    /// <summary>Signature (or space to sign), name, qualification and registration number of each signatory.</summary>
    public static Html Signatories(IEnumerable<DocumentSignatory> signatories, DocumentText? text = null)
    {
        text ??= DocumentText.English;
        var signs = signatories.Select(s => Html.Of($"""
            <div class="sign">
              {(s.Signature is null ? Html.Of($"<div class=\"sign-space\"></div>") : Html.Image(s.Signature, "", "sign-img"))}
              <div class="sign-name">{s.Name}</div>
              {Line(s.Qualification)}
              {Line(s.RegistrationNumber is { } number ? text.Format("doc.registration_number", ("number", number)) : null)}
            </div>
            """)).ToList();
        return signs.Count == 0 ? Html.Empty : Html.Of($"<section class=\"signs\">{signs}</section>");
    }

    /// <summary>
    /// The QR code with its explanation: scanning it opens the public page that confirms the document is genuine.
    /// The caption defaults to "Scan to verify this report" in <paramref name="text"/>'s language.
    /// </summary>
    public static Html Verification(string url, string code, string? caption = null, DocumentText? text = null)
    {
        text ??= DocumentText.English;
        return Html.Of($"""
            <div class="verify">
              {Html.Image(DocumentAssets.QrCode(url), text["doc.verify.qr_alt"], "qr")}
              <div class="verify-text"><strong>{caption ?? text["doc.verify.report"]}</strong><div class="muted">{text.Format("doc.verify.code", ("code", code))}</div><div class="muted url">{url}</div></div>
            </div>
            """);
    }

    /// <summary>The closing line of a report, "— End of report —" in <paramref name="text"/>'s language by default.</summary>
    public static Html End(string? line = null, DocumentText? text = null) =>
        Html.Of($"<div class=\"end\">{line ?? (text ?? DocumentText.English)["doc.report.end"]}</div>");

    private static Html Line(string? text) => string.IsNullOrWhiteSpace(text) ? Html.Empty : Html.Of($"<div class=\"muted\">{text}</div>");
}
