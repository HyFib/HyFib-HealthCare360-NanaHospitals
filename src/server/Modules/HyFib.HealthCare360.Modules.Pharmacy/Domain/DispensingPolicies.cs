using System.Text.RegularExpressions;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;

namespace HyFib.HealthCare360.Modules.Pharmacy.Domain;

/// <summary>What the dispensing rules need to know about an item being sold.</summary>
public sealed record SaleCandidate(string ItemName, DrugSchedule Schedule, bool IsControlled)
{
    public bool RequiresPrescription => Item.NeedsPrescription(Schedule, IsControlled);

    public bool RequiresRegister => Item.NeedsRegister(Schedule, IsControlled);
}

/// <summary>
/// Drugs &amp; Cosmetics Rules at the counter (PH-02, ERX-06), pure and unit-tested:
/// Schedule H, H1, X and NDPS medicines are never sold without a prescription; H1/X sales also need the buyer's
/// identity for the register; and controlled medicines need an explicit confirmation before they are handed over.
/// </summary>
public static class SchedulePolicy
{
    public static Result CheckCounterSale(IReadOnlyCollection<SaleCandidate> items, bool hasPrescription, bool hasBuyerIdentity)
    {
        var prescriptionOnly = items.Where(i => i.RequiresPrescription).Select(i => i.ItemName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (prescriptionOnly.Count > 0 && !hasPrescription)
        {
            var required = Error.Rule("pharmacy.prescription_required", $"A prescription is required to sell {string.Join(", ", prescriptionOnly)} (Schedule H/H1/X).");
            return required with { Data = new { items = prescriptionOnly } };
        }

        if (items.Any(i => i.RequiresRegister) && !hasBuyerIdentity)
        {
            return Error.Rule("pharmacy.buyer_required", "Enter the patient's name and address: Schedule H1/X medicines are recorded in the register.");
        }

        return Result.Success();
    }

    public static Result CheckControlledConfirmation(IReadOnlyCollection<SaleCandidate> items, bool confirmed)
    {
        var controlled = items.Where(i => i.RequiresRegister).Select(i => i.ItemName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (controlled.Count == 0 || confirmed)
        {
            return Result.Success();
        }

        var unconfirmed = Error.Rule("pharmacy.controlled_confirmation_required", $"Confirm the controlled medicines before dispensing: {string.Join(", ", controlled)}.");
        return unconfirmed with { Data = new { items = controlled } };
    }
}

/// <summary>
/// A medicine as dispensing compares it with another: its dosage form (tablet, capsule, oral liquid, injection…) and its
/// release markers, read from the drug master's dosage form and every text the medicine goes by (its names, its generic name
/// and its strength, as in "500 mg SR"), since the master records no release of its own. The markers are those of the
/// generic names and of Indian brand names (<see cref="MarkerWords"/>): SR, ER, XR, XL, CR, MR, PR, DR, EC, LA, OD, CD, TR,
/// Retard, Continus, Chrono and Depot, and the words Sustained, Extended, Controlled, Modified, Prolonged and Delayed, each the
/// same marker as its letters; case-insensitive, and only standing alone (not inside a word). Two medicines match only when
/// both forms are known and the same and their markers are the same: a medicine with a marker the other lacks, or with
/// another marker, is no match ("Encorate Chrono 500" is not a plain valproate tablet, nor "MST Continus" plain morphine),
/// and a form nothing names is unknown and never matches. No marker on either side is not read as immediate release, only as
/// no release written: two such medicines of one form match.
/// </summary>
/// <param name="Form">The dosage form, in words ("tablet", "oral liquid"); null when neither the form nor a text says.</param>
/// <param name="Release">The release markers found, in the order of <see cref="MarkerWords"/> (empty: none is written).</param>
public sealed partial record MedicinePresentation(string? Form, IReadOnlyList<string> Release)
{
    /// <summary>The form of drops, syrups, suspensions, elixirs and oral solutions, whose concentration is their strength.</summary>
    public const string OralLiquid = "oral liquid";

    /// <summary>How a medicine with no release marker is described: nothing is written, which is not to say it is immediate.</summary>
    public const string NoMarker = "no release marker";

    /// <summary>
    /// Reads a medicine's presentation from its dosage form (the drug master's or the prescription line's, free text such as
    /// "Tablet (gastro-resistant)") and its other texts ("Glycomet SR 500 mg Tablet", the brand, the generic name, the
    /// strength): the form from the dosage form, else from a text; the release markers from all of them.
    /// </summary>
    public static MedicinePresentation Of(string? dosageForm, params string?[] texts)
    {
        var all = new[] { dosageForm }.Concat(texts).Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t!.Trim()).ToList();
        var form = FormOf(dosageForm) ?? texts.Select(Named).FirstOrDefault(f => f is not null);
        var release = Releases.Where(r => all.Any(r.Pattern.IsMatch)).Select(r => r.Marker).ToList();
        return new MedicinePresentation(form, release);
    }

    /// <summary>The same dosage form and the same release markers, both forms known.</summary>
    public bool Matches(MedicinePresentation other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Form is not null && other.Form is not null && string.Equals(Form, other.Form, StringComparison.Ordinal) && Release.SequenceEqual(other.Release);
    }

    /// <summary>Drops, a syrup, a suspension: a form whose concentration is its strength.</summary>
    public bool IsOralLiquid => string.Equals(Form, OralLiquid, StringComparison.Ordinal);

    /// <summary>In words, for the pharmacist and the audit trail: "tablet (SR)", "tablet (Chrono)", "tablet (no release marker)", "unknown form".</summary>
    public string Words => Form is null
        ? "unknown form" + (Release.Count == 0 ? string.Empty : $" ({string.Join(", ", Release)})")
        : $"{Form} ({(Release.Count == 0 ? NoMarker : string.Join(", ", Release))})";

    /// <summary>The form a dosage form names, or the dosage form itself as written when no known form fits it.</summary>
    private static string? FormOf(string? dosageForm)
    {
        if (string.IsNullOrWhiteSpace(dosageForm))
        {
            return null;
        }

        if (Named(dosageForm) is { } named)
        {
            return named;
        }

        var written = string.Join(' ', NotLetters().Split(ReleaseWords.Replace(dosageForm.ToLowerInvariant(), " ")).Where(word => word.Length > 0));
        return written.Length == 0 ? null : written;
    }

    /// <summary>The known form a text names (the first that fits, the more particular first), or null.</summary>
    private static string? Named(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : Forms.Where(f => f.Pattern.IsMatch(text)).Select(f => f.Form).FirstOrDefault();

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    /// <summary>The dosage forms, the more particular before the general: a dispersible tablet before a tablet.</summary>
    private static readonly (string Form, Regex Pattern)[] Forms =
    [
        ("orodispersible tablet", new(@"\bodt\b|oro-?dispersible|orally\s+disintegrating|mouth\s+dissolving", Options)),
        ("dispersible tablet", new(@"\bdispersible\b|\bdt\b", Options)),
        ("chewable tablet", new(@"\bchewable\b", Options)),
        ("effervescent tablet", new(@"\beffervescent\b", Options)),
        ("sublingual tablet", new(@"\bsublingual\b", Options)),
        ("injection", new(@"\binj(ection|ectable)?s?\b|\binj\.|infusion|\bvials?\b|\bamp(o)?ules?\b", Options)),
        ("inhaler", new(@"inhaler|\binhalation\b|rotacaps?|metered[- ]dose|dry[- ]powder|\bmdi\b|\bdpi\b", Options)),
        ("nebuliser solution", new(@"nebuli[sz]|respules?", Options)),
        ("eye ointment", new(@"\beye\s+ointment\b|ophthalmic\s+ointment", Options)),
        ("eye drops", new(@"\beye\s+drops?\b|ophthalmic", Options)),
        ("ear drops", new(@"\bear\s+drops?\b|\botic\b", Options)),
        ("nasal spray", new(@"\bnasal\s+spray\b", Options)),
        ("nasal drops", new(@"\bnasal\s+drops?\b", Options)),
        ("suppository", new(@"suppositor", Options)),
        ("pessary", new(@"pessar|vaginal\s+tablet", Options)),
        ("enema", new(@"\benema\b", Options)),
        ("transdermal patch", new(@"\bpatch(es)?\b|transdermal", Options)),
        ("cream", new(@"\bcream\b", Options)),
        ("ointment", new(@"\bointment\b", Options)),
        ("gel", new(@"\bgel\b|\bjelly\b", Options)),
        ("lotion", new(@"\blotion\b", Options)),
        ("lozenge", new(@"lozenge", Options)),
        ("mouthwash", new(@"mouth\s*wash|gargle", Options)),
        (OralLiquid, new(@"syrup|suspension|elixir|linctus|\boral\s+solution\b|\boral\s+drops\b|\bdrops\b|\bsyp\b|\bsusp\b", Options)),
        ("oral powder", new(@"sachets?\b|granules?\b|powder\s+for\s+oral", Options)),
        ("capsule", new(@"capsules?\b|\bcaps?\b|\bcap\.|softgels?\b", Options)),
        ("tablet", new(@"tablets?\b|\btabs?\b|\btab\.", Options)),
    ];

    /// <summary>
    /// The release markers, each with the ways it is written: its letters, and for the six written out (Sustained, Extended,
    /// Controlled, Modified, Prolonged, Delayed) the word, with "release" after it or not; enteric-coated and gastro-resistant
    /// are EC, slow-release SR, long-acting LA and once-daily OD.
    /// </summary>
    internal static readonly (string Marker, string Words)[] MarkerWords =
    [
        ("SR", @"sr|sustained(?:[- ]release)?|slow[- ]release"),
        ("ER", @"er|extended(?:[- ]release)?"),
        ("XR", @"xr"),
        ("XL", @"xl"),
        ("CR", @"cr|controlled(?:[- ]release)?"),
        ("MR", @"mr|modified(?:[- ]release)?"),
        ("PR", @"pr|prolonged(?:[- ]release)?"),
        ("DR", @"dr|delayed(?:[- ]release)?"),
        ("EC", @"ec|enteric(?:[- ]?coated)?|gastro[- ]?resistant"),
        ("LA", @"la|long[- ]acting"),
        ("OD", @"od|once[- ]daily"),
        ("CD", @"cd"),
        ("TR", @"tr"),
        ("Retard", @"retard"),
        ("Continus", @"continus"),
        ("Chrono", @"chrono"),
        ("Depot", @"depot"),
    ];

    /// <summary>A marker standing alone: not inside a word (so "SR" in "SR500" and "Glycomet-SR", but not in "MRP" or "Chronic").</summary>
    private static Regex Standing(string words) => new($@"(?<![a-z])(?:{words})(?![a-z])", Options);

    private static readonly (string Marker, Regex Pattern)[] Releases = [.. MarkerWords.Select(m => (m.Marker, Standing(m.Words)))];

    /// <summary>The words of a dosage form that say how it releases or is coated, not what form it is.</summary>
    private static readonly Regex ReleaseWords = Standing($@"(?:film|sugar)[- ]?coated|(?:un)?coated|{string.Join('|', MarkerWords.Select(m => m.Words))}");

    [GeneratedRegex(@"[^a-z]+", Options)]
    private static partial Regex NotLetters();
}

/// <param name="PrescribedItemId">Item the doctor picked from the drug master (null for a free-text or generic order).</param>
/// <param name="PrescribedGeneric">Generic name on the prescription (or of the prescribed item).</param>
/// <param name="Prescribed">The dosage form and release prescribed: the line's, and the prescribed item's.</param>
/// <param name="Dispensed">The dosage form and release of the item handed over.</param>
/// <param name="FormOverrideReason">
/// The pharmacist's clinical reason for handing over another dosage form or release than the one prescribed, one whose form
/// cannot be read, or an oral liquid whose strength is missing (at least <see cref="SubstitutionPolicy.MinimumOverrideReason"/>
/// characters); audited at Critical.
/// </param>
/// <param name="QueueLineId">The prescription line being dispensed, named in a refusal so the screen can ask about it.</param>
public sealed record SubstitutionCheck(
    Guid? PrescribedItemId,
    string? PrescribedGeneric,
    string? PrescribedStrength,
    MedicinePresentation Prescribed,
    Guid DispensedItemId,
    string? DispensedGeneric,
    string? DispensedStrength,
    MedicinePresentation Dispensed,
    string? Reason,
    bool PrescriberConsent,
    string? FormOverrideReason = null,
    Guid? QueueLineId = null);

/// <summary>
/// What handing over a line amounts to: whether it is a substitution, and the pharmacist's clinical reason for handing over a
/// dosage form or release other than the one prescribed (null when the form and release match), which is audited at Critical.
/// </summary>
public sealed record SubstitutionOutcome(bool IsSubstitution, string? FormOverrideReason = null);

/// <summary>A dispensing refused for its dosage form or release: the line, and both presentations in words.</summary>
public sealed record FormMismatch(Guid? QueueLineId, string Prescribed, string Dispensed);

/// <summary>
/// Generic substitution (PH-01 "substitution with doctor consent"), pure and unit-tested. Dispensing the
/// prescribed item — or any brand of a generically prescribed drug in the same strength, dosage form and release — is not
/// a substitution. Anything else is, and must be a generic equivalent (same generic and strength when known), with a reason
/// and the prescriber's consent recorded. A substitute must also be of the dosage form and release prescribed
/// (<see cref="MedicinePresentation"/>): a sustained-release tablet is not swapped for one with no release marker, nor
/// "Encorate Chrono" for a plain valproate tablet, nor a tablet for a syrup, and a form that cannot be read is no match. Oral
/// liquids (drops, syrups, suspensions) differ in concentration, so one whose strength is missing on either side is no match
/// either. Such a substitute is refused unless the pharmacist gives the clinical reason for handing it over (at least
/// <see cref="MinimumOverrideReason"/> characters), which is audited at Critical. The result says whether the line is a
/// substitution, and the reason when it was given.
/// </summary>
public static class SubstitutionPolicy
{
    /// <summary>The shortest clinical reason for handing over another dosage form or release (the product owner's override rule).</summary>
    public const int MinimumOverrideReason = 10;

    public const string FormMismatchCode = "pharmacy.substitution_form_mismatch";

    public static Result<SubstitutionOutcome> Evaluate(SubstitutionCheck check)
    {
        if (check.PrescribedItemId == check.DispensedItemId)
        {
            return new SubstitutionOutcome(false);
        }

        var equivalent = IsEquivalent(check);
        if (equivalent == false)
        {
            return Error.Rule("pharmacy.substitution_not_equivalent", "Only a generic equivalent of the same strength can be substituted.");
        }

        var sameForm = check.Prescribed.Matches(check.Dispensed) && !ConcentrationUnknown(check);
        if (check.PrescribedItemId is null && equivalent == true && sameForm)
        {
            // The doctor prescribed the generic; the pharmacist chose the brand in stock, in the form and release prescribed.
            return new SubstitutionOutcome(false);
        }

        string? formOverride = null;
        if (!sameForm)
        {
            var why = check.FormOverrideReason?.Trim();
            if (string.IsNullOrEmpty(why))
            {
                return FormMismatch(check);
            }

            if (why.Length < MinimumOverrideReason)
            {
                return Error.Field("formOverrideReason",
                    $"Give the clinical reason for giving another dosage form or release (at least {MinimumOverrideReason} characters).");
            }

            formOverride = why;
        }

        if (string.IsNullOrWhiteSpace(check.Reason))
        {
            return Error.Field("substitutionReason", "Give the reason for the substitution.");
        }

        return check.PrescriberConsent
            ? new SubstitutionOutcome(true, formOverride)
            : Error.Rule("pharmacy.substitution_consent", "Record the prescriber's consent before substituting.");
    }

    /// <summary>
    /// Two oral liquids of one generic, one with no strength: drops, syrups and suspensions differ in concentration
    /// (paediatric drops are often 100 mg/ml, a syrup 125 mg/5 ml), so the dose cannot be checked.
    /// </summary>
    internal static bool ConcentrationUnknown(SubstitutionCheck check) =>
        check.Prescribed.IsOralLiquid && check.Dispensed.IsOralLiquid
        && (string.IsNullOrWhiteSpace(check.PrescribedStrength) || string.IsNullOrWhiteSpace(check.DispensedStrength));

    /// <summary>The refusal of a substitute of another dosage form or release, naming both and the line, for the screen to ask about.</summary>
    private static Error FormMismatch(SubstitutionCheck check)
    {
        if (check.Prescribed.Matches(check.Dispensed) && ConcentrationUnknown(check))
        {
            var prescribed = $"{check.Prescribed.Words}, {Strength(check.PrescribedStrength)}";
            var dispensed = $"{check.Dispensed.Words}, {Strength(check.DispensedStrength)}";
            return new Error(FormMismatchCode,
                $"The strength of the oral liquid is missing (prescribed: {prescribed}; giving: {dispensed}), so its concentration cannot be checked: "
                + "drops, syrups and suspensions differ. Give the medicine as prescribed, or the clinical reason for giving this one: it is recorded and reviewed.")
            {
                Data = new FormMismatch(check.QueueLineId, prescribed, dispensed),
            };
        }

        return new Error(FormMismatchCode,
            check.Prescribed.Form is null || check.Dispensed.Form is null
                ? $"The dosage form cannot be read (prescribed: {check.Prescribed.Words}; giving: {check.Dispensed.Words}), so it cannot be checked. "
                  + "Give the medicine as prescribed, or the clinical reason for giving this one: it is recorded and reviewed."
                : $"This is not the dosage form and release prescribed (prescribed: {check.Prescribed.Words}; giving: {check.Dispensed.Words}). "
                  + "Give the form prescribed, or the clinical reason for giving this one: it is recorded and reviewed.")
        {
            Data = new FormMismatch(check.QueueLineId, check.Prescribed.Words, check.Dispensed.Words),
        };
    }

    private static string Strength(string? strength) => string.IsNullOrWhiteSpace(strength) ? "strength not given" : strength.Trim();

    /// <summary>null when equivalence cannot be judged (generic unknown on either side).</summary>
    internal static bool? IsEquivalent(SubstitutionCheck check)
    {
        if (string.IsNullOrWhiteSpace(check.PrescribedGeneric) || string.IsNullOrWhiteSpace(check.DispensedGeneric))
        {
            return null;
        }

        if (Normalize(check.PrescribedGeneric) != Normalize(check.DispensedGeneric))
        {
            return false;
        }

        return string.IsNullOrWhiteSpace(check.PrescribedStrength) || string.IsNullOrWhiteSpace(check.DispensedStrength)
            || Normalize(check.PrescribedStrength) == Normalize(check.DispensedStrength);
    }

    internal static string Normalize(string value) =>
        new(value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
}
