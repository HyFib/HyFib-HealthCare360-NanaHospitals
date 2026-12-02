using System.Text;
using HyFib.HealthCare360.Modules.Patients.Domain;

namespace HyFib.HealthCare360.Modules.Privacy.Domain;

/// <summary>
/// The data items of a consent manager's artefact for record sharing (<see cref="ConsentType.DataSharing"/>): each names
/// kinds of records HC360 shares through the FHIR API (<see cref="SharedRecordKind"/>), and the consent the artefact makes
/// shares those kinds and no others. An item is compared by its letters and digits, in any case and whatever stands between
/// its words, and is one of:
/// <list type="bullet">
/// <item>a kind's name (<see cref="NameOf"/>, for example <c>lab-results</c>), plural or singular, or another name for the
/// same kind (<c>lab-reports</c>, <c>immunizations</c>, <c>vaccination</c>);</item>
/// <item>a FHIR resource type that is one kind: <c>AllergyIntolerance</c>, <c>MedicationRequest</c>, <c>Immunization</c>,
/// <c>Procedure</c>, <c>Encounter</c> (a visit, with the diagnoses made in it);</item>
/// <item>an ABDM health-information type HC360 sends: <c>Prescription</c> (medicines), <c>ImmunizationRecord</c>
/// (immunisations) and <c>DiagnosticReport</c>, which is two kinds: lab results, and scans and heart tests.</item>
/// </list>
/// Any other item is refused, never taken to mean the whole record. One that names records HC360 shares only within a wider
/// kind, or not at all, is refused with what to name instead (<see cref="WhyRefused"/>), so the patient agrees to what is
/// shared: discharge summaries are shared only with every other document filed with the record (a narrower kind of their
/// own is a follow-up), diagnoses only with the visits they were made in.
/// </summary>
public static class SharingDataItems
{
    private static readonly IReadOnlyDictionary<SharedRecordKind, string[]> OtherNames = new Dictionary<SharedRecordKind, string[]>
    {
        [SharedRecordKind.Visits] = ["visit", "encounters", "encounter"],
        [SharedRecordKind.Allergies] = ["allergy", "allergy-intolerances", "allergy-intolerance"],
        [SharedRecordKind.Medicines] = ["medicine", "medications", "medication", "medication-requests", "medication-request", "prescriptions", "prescription"],
        [SharedRecordKind.LabResults] = ["lab-result", "lab-reports", "lab-report"],
        [SharedRecordKind.VitalSigns] = ["vital-sign", "vitals"],
        [SharedRecordKind.Documents] = ["document"],
        [SharedRecordKind.Immunisations] =
            ["immunisation", "immunizations", "immunization", "immunization-record", "immunization-records", "vaccinations", "vaccination", "vaccination-record"],
        [SharedRecordKind.ClinicalNotes] = ["clinical-note"],
        [SharedRecordKind.CounsellingNotes] = ["counselling-note", "counseling-notes", "counseling-note"],
        [SharedRecordKind.Procedures] = ["procedure"],
    };

    /// <summary>Items that are more than one kind: a diagnostic report is a lab report, or a scan's or a heart test's.</summary>
    private static readonly IReadOnlyDictionary<string, SharedRecordKind[]> Groups = new Dictionary<string, SharedRecordKind[]>
    {
        ["diagnostic-reports"] = [SharedRecordKind.LabResults, SharedRecordKind.ScansAndHeartTests],
        ["diagnostic-report"] = [SharedRecordKind.LabResults, SharedRecordKind.ScansAndHeartTests],
    };

    private const string DischargeSummaries = "discharge summaries are shared only with the record's other documents: name documents";
    private const string Consultations = "an outpatient consultation is a visit, its notes and its prescription: name visits, clinical-notes and medicines";
    private const string Diagnoses = "diagnoses are shared only with the visits they were made in: name visits";
    private const string Observations = "an observation is a lab result or a vital sign: name lab-results or vital-signs";
    private const string DocumentReferences = "documents, clinical notes and counselling notes are named apart: name documents, clinical-notes or counselling-notes";
    private const string Bills = "bills are not shared with other providers";

    /// <summary>Items that name records shared only within a wider kind, or not shared, and what to name instead.</summary>
    private static readonly IReadOnlyDictionary<string, string> Refusals = new Dictionary<string, string>
    {
        ["discharge-summary"] = DischargeSummaries,
        ["discharge-summaries"] = DischargeSummaries,
        ["op-consultation"] = Consultations,
        ["op-consultations"] = Consultations,
        ["health-document-record"] = "a health document can be any document: name documents or clinical-notes",
        ["wellness-record"] = "readings taken at home go with vital signs, lab results, or scans and heart tests: name those",
        ["invoice"] = Bills,
        ["invoices"] = Bills,
        ["condition"] = Diagnoses,
        ["conditions"] = Diagnoses,
        ["diagnosis"] = Diagnoses,
        ["diagnoses"] = Diagnoses,
        ["observation"] = Observations,
        ["observations"] = Observations,
        ["document-reference"] = DocumentReferences,
        ["document-references"] = DocumentReferences,
    };

    private static readonly IReadOnlyDictionary<string, SharedRecordKind[]> Names = Enum.GetValues<SharedRecordKind>()
        .SelectMany(kind => OtherNames.GetValueOrDefault(kind, []).Prepend(NameOf(kind)).Select(name => (Key: Key(name), Kinds: new[] { kind })))
        .Concat(Groups.Select(group => (Key: Key(group.Key), Kinds: group.Value)))
        .ToDictionary(x => x.Key, x => x.Kinds, StringComparer.Ordinal);

    private static readonly IReadOnlyDictionary<string, string> Refused = Refusals.ToDictionary(r => Key(r.Key), r => r.Value, StringComparer.Ordinal);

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
            if (Names.TryGetValue(Key(item), out var named))
            {
                kinds.UnionWith(named);
            }
            else
            {
                unknown.Add(item);
            }
        }

        return ([.. kinds.Order()], unknown);
    }

    /// <summary>
    /// Why an item that names no kind is refused, and what to name instead, for one that names records shared only within a
    /// wider kind or not shared at all; null for any other.
    /// </summary>
    public static string? WhyRefused(string item) => Refused.GetValueOrDefault(Key(item));

    /// <summary>The item as compared: its letters and digits, in lower case.</summary>
    private static string Key(string item) => string.Concat(item.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant));
}
