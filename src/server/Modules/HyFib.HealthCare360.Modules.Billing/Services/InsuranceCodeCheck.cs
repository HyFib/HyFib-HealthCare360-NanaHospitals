using HyFib.HealthCare360.Modules.Billing.Domain;

namespace HyFib.HealthCare360.Modules.Billing.Services;

/// <summary>
/// The codes the insurance desk types on a pre-authorisation or a claim (MB-03), checked as Medical records' coding checks
/// its own (MRD-02), so that a claim carries codes Medical records can code and its primary code can match theirs (check C7
/// of <c>docs/design/insurance-claim-documents.md</c>).
/// <list type="bullet">
/// <item>A diagnosis must be in the hospital's ICD catalogue, in use, and a specific code, not a category with subdivisions.
/// The first diagnosis is the primary one, as Medical records' verified coding lists it, and cannot be an asterisk code.
/// A code that is not in the catalogue is refused with the nearest WHO ICD-10 code the catalogue has, when there is one:
/// most such codes are the US ICD-10-CM's (L03.115 for the WHO's L03.1).</item>
/// <item>A claim's procedure must be in use in the hospital's procedure catalogue, as Medical records' coding takes it
/// (ICD-10-PCS, or a code of another system Medical records added), or in the PM-JAY HBP master, from which a
/// pre-authorisation's procedures for a scheme are coded and which a claim takes.</item>
/// <item>A code the record already carries is kept as it is, so a record saved before this check, or before an import
/// withdrew one of its codes, can be saved again; such a code cannot be newly added. So is a code of Medical records'
/// verified coding of a claim's episode, which the claim screen offers as "Use these codes": the claim is to carry their
/// codes. An entry of either that starts with no code is kept too: the rest of a catalogue title cut at its semicolon or
/// line break, or words a record saved before this check carries. A text that has not changed is not read again.</item>
/// </list>
/// </summary>
public sealed class InsuranceCodeCheck(HospitalDbContext db, IDiagnosisCatalogue diagnoses, IProcedureCatalogue procedures)
{
    public const string DiagnosisField = "diagnosisCodes";
    public const string ProcedureField = "procedureCodes";

    /// <summary>
    /// The diagnosis codes text <paramref name="text"/>, which replaces <paramref name="saved"/> (null for a new record);
    /// <paramref name="verified"/> is Medical records' verified coding of a claim's episode, if any.
    /// </summary>
    public async Task<Result> DiagnosesAsync(string? text, string? saved, string? verified, CancellationToken ct)
    {
        if (Unchanged(text, saved))
        {
            return Result.Success();
        }

        var kept = KeptCodes.Of(InsuranceCodeKind.Diagnosis, saved, verified);
        var read = InsuranceCodeText.Read(text, InsuranceCodeKind.Diagnosis, DiagnosisField, kept.Uncoded);
        if (read.IsFailure)
        {
            return read.Error!;
        }

        var wanted = read.Value.Select(e => e.Code)
            .Concat(read.Value.Where(e => !kept.Codes.Contains(e.Code)).SelectMany(e => WhoParents(e.Code)))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var catalogue = wanted.Count == 0 ? new Dictionary<string, CataloguedDiagnosis>() : await diagnoses.FindAsync(wanted, ct);
        return CheckDiagnoses(read.Value, kept, catalogue);
    }

    /// <summary>
    /// A claim's procedure codes text <paramref name="text"/>, which replaces <paramref name="saved"/> (null for a new claim);
    /// <paramref name="verified"/> is Medical records' verified coding of the claim's episode, if any.
    /// </summary>
    public async Task<Result> ProceduresAsync(string? text, string? saved, string? verified, CancellationToken ct)
    {
        if (Unchanged(text, saved))
        {
            return Result.Success();
        }

        var kept = KeptCodes.Of(InsuranceCodeKind.Procedure, saved, verified);
        var read = InsuranceCodeText.Read(text, InsuranceCodeKind.Procedure, ProcedureField, kept.Uncoded);
        if (read.IsFailure)
        {
            return read.Error!;
        }

        var wanted = read.Value.Select(e => e.Code).Where(c => !kept.Codes.Contains(c)).Distinct(StringComparer.Ordinal).ToList();
        if (wanted.Count == 0)
        {
            return Result.Success();
        }

        var catalogue = await procedures.FindInAnySystemAsync(wanted, ct);
        var hbp = await db.Set<HbpProcedure>().AsNoTracking().Where(p => wanted.Contains(p.Code))
            .Select(p => new CataloguedProcedure(p.Code, p.ProcedureName, p.IsActive))
            .ToDictionaryAsync(p => p.Code, StringComparer.Ordinal, ct);
        return CheckProcedures(read.Value, kept, catalogue, hbp);
    }

    /// <summary>
    /// The rule of <see cref="DiagnosesAsync"/>, given the catalogue's entries of the codes (and of their WHO parents), in
    /// the order Medical records' coding checks them: each code in turn, the first as the primary diagnosis.
    /// </summary>
    internal static Result CheckDiagnoses(
        IReadOnlyList<InsuranceCodeEntry> entries,
        KeptCodes kept,
        IReadOnlyDictionary<string, CataloguedDiagnosis> catalogue)
    {
        for (var i = 0; i < entries.Count; i++)
        {
            var code = entries[i].Code;
            var found = catalogue.GetValueOrDefault(code);
            if (!kept.Codes.Contains(code))
            {
                if (found is null)
                {
                    var parent = WhoParents(code).Select(catalogue.GetValueOrDefault).FirstOrDefault(c => c is { IsActive: true, IsBillable: true });
                    return Error.Field(DiagnosisField, parent is null
                        ? $"{code} is not in the hospital's ICD catalogue. Use the WHO ICD-10 code medical records would use."
                        : $"{code} is not in the hospital's ICD catalogue. Did you mean {parent.Code} {parent.Title}?");
                }

                if (!found.IsActive)
                {
                    return Error.Field(DiagnosisField, $"{code} is no longer in use in the ICD catalogue. Choose a current code.");
                }

                if (!found.IsBillable)
                {
                    return Error.Field(DiagnosisField, $"{code} is a category with subdivisions; choose the specific code.");
                }
            }

            // A primary diagnosis the record already had stays, as any code it carries does.
            if (i == 0 && found is { IsAsterisk: true } && !kept.Primaries.Contains(code))
            {
                return Error.Field(DiagnosisField,
                    $"{code}* is an asterisk code: it records how a disease shows in an organ. Put the underlying disease (its dagger code) first, as the primary diagnosis, and {code} after it.");
            }
        }

        return Result.Success();
    }

    /// <summary>The rule of <see cref="ProceduresAsync"/>, given the entries of the codes in the procedure catalogue and the HBP master.</summary>
    internal static Result CheckProcedures(
        IReadOnlyList<InsuranceCodeEntry> entries,
        KeptCodes kept,
        IReadOnlyDictionary<string, CataloguedProcedure> catalogue,
        IReadOnlyDictionary<string, CataloguedProcedure> hbp)
    {
        foreach (var code in entries.Select(e => e.Code).Where(c => !kept.Codes.Contains(c)))
        {
            // A code in both is a procedure while either has it in use.
            var coded = catalogue.GetValueOrDefault(code);
            var package = hbp.GetValueOrDefault(code);
            if (coded is null && package is null)
            {
                return Error.Field(ProcedureField, $"{code} is not in the hospital's procedure catalogue or the PM-JAY HBP master.");
            }

            if (coded is not { IsActive: true } && package is not { IsActive: true })
            {
                return Error.Field(ProcedureField, coded is not null
                    ? $"{code} is no longer in use in the procedure catalogue. Choose a current code."
                    : $"{code} was retired from the HBP master; choose the procedure that replaced it.");
            }
        }

        return Result.Success();
    }

    /// <summary>
    /// The WHO ICD-10 codes an ICD-10 code could stand for, nearest first: its parents in the classification (L03.115:
    /// L03.11, L03.1 and L03), or the code with its dot (K358: K35.8, then K35). None for a code of another form.
    /// </summary>
    internal static IEnumerable<string> WhoParents(string code)
    {
        if (code.Length <= 3 || !InsuranceCodeText.IsIcd10Like(code))
        {
            yield break;
        }

        var dotted = code[3] == '.';
        var rest = dotted ? code[4..] : code[3..];
        for (var length = dotted ? rest.Length - 1 : rest.Length; length >= 0; length--)
        {
            yield return length == 0 ? code[..3] : $"{code[..3]}.{rest[..length]}";
        }
    }

    /// <summary>
    /// What a record keeps as it is, wherever the catalogue stands now, from the texts it is checked against (its saved
    /// codes; Medical records' verified coding): their codes, the code each of them lists first (its primary diagnosis), and
    /// their entries that start with no code (the rest of a title cut at its semicolon or line break).
    /// </summary>
    internal sealed record KeptCodes(IReadOnlySet<string> Codes, IReadOnlySet<string> Primaries, IReadOnlySet<string> Uncoded)
    {
        public static KeptCodes Of(InsuranceCodeKind kind, params string?[] texts)
        {
            var lists = texts.Select(t => InsuranceCodeText.Entries(t, kind)).ToList();
            return new(
                lists.SelectMany(l => l).Select(e => e.Code).ToHashSet(StringComparer.Ordinal),
                lists.Where(l => l.Count > 0).Select(l => l[0].Code).ToHashSet(StringComparer.Ordinal),
                texts.SelectMany(t => InsuranceCodeText.Uncoded(t, kind)).ToHashSet(StringComparer.Ordinal));
        }
    }

    private static bool Unchanged(string? text, string? saved) => string.Equals(Clean(text), Clean(saved), StringComparison.Ordinal);

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
