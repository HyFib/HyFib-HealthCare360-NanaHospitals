using System.Globalization;
using System.Text.Json.Serialization;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.Platform.Documents;

/// <summary>A copy of a document staff may print (TPL-04): its key, as the print request names it, and its label.</summary>
public sealed record CopyChoice(string Key, string Label)
{
    /// <summary>For a copy the law names, what it is for ("FOR RECIPIENT"), as a reprint says it.</summary>
    internal string? Purpose { get; init; }

    /// <summary>For a copy the template names, the template's label; null for a copy it leaves unlabelled.</summary>
    internal string? TemplateLabel { get; init; }

    /// <summary>The first copy of a print, which a financial document's original names as the original.</summary>
    internal bool First { get; init; }
}

/// <summary>Whether a print is the original of a registered document, a reprint of one, or of a document not registered.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CopyStatus>))]
public enum CopyStatus
{
    /// <summary>Not a financial document: no original, no reprints.</summary>
    Unregistered = 0,

    /// <summary>The first print of a financial document (TPL-03).</summary>
    Original,

    /// <summary>Any later print of it.</summary>
    Reprint,
}

/// <summary>
/// The copies a print makes and the label on each (TPL-02, TPL-03, TPL-05). A tax invoice is made in the copies rule 48 of
/// the CGST Rules names: in duplicate for a supply of services, "ORIGINAL FOR RECIPIENT" and "DUPLICATE FOR SUPPLIER"; in
/// triplicate for goods, with "DUPLICATE FOR TRANSPORTER" between. Other documents print the template's number of copies
/// with its labels. On a financial document's original the first copy says ORIGINAL; on a reprint every copy carries the
/// reprint word instead, and none says it is the original.
/// </summary>
public static class DocumentCopies
{
    /// <summary>The key that prints every copy.</summary>
    public const string All = "all";

    public const string Recipient = "recipient";
    public const string Transporter = "transporter";
    public const string Supplier = "supplier";

    public const int MaxKeyLength = 20;

    /// <summary>The copies staff may choose from for a document of <paramref name="definition"/> printed with <paramref name="template"/>.</summary>
    public static IReadOnlyList<CopyChoice> Available(PrintTemplateDefinition definition, PrintTemplate template)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(template);
        return definition.StatutoryCopies switch
        {
            StatutoryCopies.Services =>
            [
                new(Recipient, "ORIGINAL FOR RECIPIENT") { Purpose = "FOR RECIPIENT", First = true },
                new(Supplier, "DUPLICATE FOR SUPPLIER") { Purpose = "FOR SUPPLIER" },
            ],
            StatutoryCopies.Goods =>
            [
                new(Recipient, "ORIGINAL FOR RECIPIENT") { Purpose = "FOR RECIPIENT", First = true },
                new(Transporter, "DUPLICATE FOR TRANSPORTER") { Purpose = "FOR TRANSPORTER" },
                new(Supplier, "TRIPLICATE FOR SUPPLIER") { Purpose = "FOR SUPPLIER" },
            ],
            _ =>
            [
                .. Enumerable.Range(0, Math.Max(template.Copies, template.CopyLabels?.Count ?? 0)).Select(index =>
                {
                    var label = template.CopyLabels?.ElementAtOrDefault(index);
                    var number = (index + 1).ToString(CultureInfo.InvariantCulture);
                    return new CopyChoice(number, label ?? $"Copy {number}") { TemplateLabel = label, First = index == 0 };
                }),
            ],
        };
    }

    /// <summary>
    /// The copies one print makes: the one <paramref name="copy"/> names, every copy for <see cref="All"/>, or the template's
    /// number of copies when it names none. A copy the document does not have is 422.
    /// </summary>
    public static Result<IReadOnlyList<CopyChoice>> Choose(PrintTemplateDefinition definition, PrintTemplate template, string? copy)
    {
        var available = Available(definition, template);
        if (string.IsNullOrWhiteSpace(copy))
        {
            return Result<IReadOnlyList<CopyChoice>>.Ok([.. available.Take(Math.Max(1, template.Copies))]);
        }

        if (string.Equals(copy.Trim(), All, StringComparison.OrdinalIgnoreCase))
        {
            return Result<IReadOnlyList<CopyChoice>>.Ok(available);
        }

        return available.FirstOrDefault(c => string.Equals(c.Key, copy.Trim(), StringComparison.OrdinalIgnoreCase)) is { } one
            ? Result<IReadOnlyList<CopyChoice>>.Ok([one])
            : Error.Rule("document.copy_unknown",
                $"These documents have no copy \"{(copy.Length > MaxKeyLength ? copy[..MaxKeyLength] : copy)}\". Choose {string.Join(", ", available.Select(c => c.Key))} or {All}.");
    }

    /// <summary>The label printed at the top of each of <paramref name="copies"/>, as <paramref name="status"/> has it.</summary>
    public static IReadOnlyList<string?> Labels(IReadOnlyList<CopyChoice> copies, CopyStatus status, PrintTemplate template)
    {
        ArgumentNullException.ThrowIfNull(copies);
        ArgumentNullException.ThrowIfNull(template);
        return [.. copies.Select(copy => Label(copy, status, template))];
    }

    private static string? Label(CopyChoice copy, CopyStatus status, PrintTemplate template)
    {
        if (copy.Purpose is { } purpose)
        {
            // A copy the law names keeps its name on the original; a reprint says what it is for, under the reprint word. A
            // print that is not issued (an estimate, a bill cancelled before it was printed) is no copy of a tax invoice.
            return status switch
            {
                CopyStatus.Original => copy.Label,
                CopyStatus.Reprint => $"{template.Watermark} {purpose}",
                _ => null,
            };
        }

        return status switch
        {
            CopyStatus.Original when copy.First => copy.TemplateLabel is { } label ? $"ORIGINAL · {label}" : "ORIGINAL",
            CopyStatus.Reprint => copy.TemplateLabel is { } label ? $"{template.Watermark} · {label}" : template.Watermark,
            _ => copy.TemplateLabel,
        };
    }
}
