namespace HyFib.HealthCare360.Platform.Documents;

/// <summary>
/// A document of sample data printed with a template (TPL-08): the facility's own letterhead, a title, sample details and
/// lines, and a block for each of the type's sections, so an administrator sees the paper, margins, letterhead, text size,
/// header and footer lines, sections, signatories, copies and reprint marks before saving. Nothing in it is a patient's.
/// </summary>
internal static class TemplatePreview
{
    private const string Styles = """
        .preview-note { border: 1px dashed #888; color: #555; text-align: center; font-size: 8.5pt; padding: 2px; margin: 6px 0; }
        .preview-lines th { border-bottom: 1px solid #999; }
        .preview-lines td { border-bottom: 1px solid #eee; }
        .preview-section { border: 1px solid #ccc; border-radius: 4px; padding: 4px 8px; margin-top: 6px; break-inside: avoid; }
        .preview-section .name { font-weight: 700; }

        """;

    public static PrintableDocument Build(PrintTemplateDefinition definition, DocumentLetterhead letterhead, PrintTemplate template)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(letterhead);
        ArgumentNullException.ThrowIfNull(template);
        var sections = definition.Sections.Where(s => s.Statutory || template.Shows(s.Key)).Select(Section);
        var body = Html.Of($"""
            {DocumentParts.Letterhead(letterhead)}
            {DocumentParts.Title(definition.Name)}
            <div class="preview-note">Preview with sample data: nothing here is a patient's.</div>
            {DocumentParts.Fields([("Patient", "Sample Patient"), ("UHID", "SAMPLE-000001"), ("Document no.", "SAMPLE-0001"), ("Date", DocumentFormat.Date(new DateOnly(2026, 4, 1)))])}
            <table class="preview-lines">
              <thead><tr><th>#</th><th>Description</th><th class="right">Qty</th><th class="right">Amount</th></tr></thead>
              <tbody>
                <tr><td>1</td><td>Sample line one</td><td class="right">1</td><td class="right">{DocumentFormat.Amount(500m)}</td></tr>
                <tr><td>2</td><td>Sample line two</td><td class="right">2</td><td class="right">{DocumentFormat.Amount(1250m)}</td></tr>
              </tbody>
            </table>
            {Html.Join(sections)}
            """);
        return new PrintableDocument
        {
            Title = $"Preview: {definition.Name}",
            FileName = "template-preview",
            Body = body,
            Styles = DocumentParts.Styles + Styles,
            Footer = "Sample Patient · UHID SAMPLE-000001 · SAMPLE-0001",
            Template = template,
            PageSize = definition.Papers.Count > 0 ? definition.Papers[0] : DocumentPageSize.A4,
        };
    }

    private static Html Section(DocumentSection section) => Html.Of($"""
        <div class="preview-section"><span class="name">{section.Name}</span>{(section.Statutory ? Html.Of($" <span class=\"muted\">(always printed: the law asks for it)</span>") : Html.Empty)}</div>
        """);
}
