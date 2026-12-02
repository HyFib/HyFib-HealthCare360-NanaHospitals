using System.Text;
using HyFib.HealthCare360.Modules.Patients.Domain;

namespace HyFib.HealthCare360.Modules.Privacy.Domain;

/// <summary>
/// The data items of a consent manager's artefact for record sharing (<see cref="ConsentType.DataSharing"/>): each names a
/// kind of record HC360 shares through the FHIR API (<see cref="SharedRecordKind"/>), and the consent the artefact makes
/// shares those kinds and no others. An item is the kind's name (<see cref="NameOf"/>, for example <c>lab-results</c>),
/// in any case and with dashes, underscores or spaces between its words, or one of the few other names for the same kind
/// (<c>lab-reports</c>, <c>immunizations</c>). An item that names no kind, such as <c>discharge-summary</c> (discharge
/// summaries are shared with every document filed with the record, which the patient did not name), is refused: it is
/// never taken to mean the whole record.
/// </summary>
public static class SharingDataItems
{
    private static readonly IReadOnlyDictionary<SharedRecordKind, string[]> OtherNames = new Dictionary<SharedRecordKind, string[]>
    {
        [SharedRecordKind.Visits] = ["encounters"],
        [SharedRecordKind.Allergies] = ["allergy-intolerances"],
        [SharedRecordKind.Medicines] = ["medications", "prescriptions"],
        [SharedRecordKind.LabResults] = ["lab-reports"],
        [SharedRecordKind.VitalSigns] = ["vitals"],
        [SharedRecordKind.Immunisations] = ["immunizations", "vaccinations", "vaccination-record"],
        [SharedRecordKind.CounsellingNotes] = ["counseling-notes"],
    };

    private static readonly IReadOnlyDictionary<string, SharedRecordKind> Names = Enum.GetValues<SharedRecordKind>()
        .SelectMany(kind => OtherNames.GetValueOrDefault(kind, []).Prepend(NameOf(kind)).Select(name => (Key: Key(name), kind)))
        .ToDictionary(x => x.Key, x => x.kind, StringComparer.Ordinal);

    /// <summary>Each kind's name as an artefact gives it, in the order of <see cref="SharedRecordKind"/>.</summary>
    public static IReadOnlyList<string> All { get; } = [.. Enum.GetValues<SharedRecordKind>().Select(NameOf)];

    /// <summary>A kind's name in an artefact: its words in lower case, joined by dashes (<c>scans-and-heart-tests</c>).</summary>
    public static string NameOf(SharedRecordKind kind)
    {
        var name = kind.ToString();
        var words = new StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsUpper(name[i]))
            {
                words.Append('-');
            }

            words.Append(char.ToLowerInvariant(name[i]));
        }

        return words.ToString();
    }

    /// <summary>
    /// The kinds <paramref name="items"/> name, each once, in the order of <see cref="SharedRecordKind"/>, and the items
    /// that name none (as given).
    /// </summary>
    public static (IReadOnlyList<SharedRecordKind> Kinds, IReadOnlyList<string> Unknown) Read(IEnumerable<string> items)
    {
        var kinds = new HashSet<SharedRecordKind>();
        var unknown = new List<string>();
        foreach (var item in items)
        {
            if (Names.TryGetValue(Key(item), out var kind))
            {
                kinds.Add(kind);
            }
            else
            {
                unknown.Add(item);
            }
        }

        return ([.. kinds.Order()], unknown);
    }

    /// <summary>The item as compared: its letters and digits, in lower case.</summary>
    private static string Key(string item) => string.Concat(item.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant));
}
