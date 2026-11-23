using System.Linq.Expressions;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory;
using HyFib.HealthCare360.Platform.Numbering;
using HyFib.HealthCare360.Platform.Settings;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.Extensions.Logging;

namespace HyFib.HealthCare360.Modules.Diagnostics.Services;

/// <summary>
/// Which tube a tube number typed by staff, or sent back by an analyser, may find. Tube numbers end in a Damm check digit
/// (<see cref="DiagnosticsNumberSeries.LabSample"/>), so a number whose last digit does not match the others was typed or
/// read wrong: it finds no tube, and one digit typed wrong or two neighbouring digits swapped never reach another
/// patient's tube, such as the one drawn just before or after. Every place that finds a tube by a number someone typed or
/// an analyser sent goes through <see cref="MatchingAsync(string, CancellationToken)"/>: analyser results and host
/// queries, receipt at the lab counter, and the lab screens' look-up and search.
/// <para>
/// A database from before the check digit keeps the tubes it numbered without one. <see cref="CheckDigitSinceSetting"/>
/// says when its numbers gained the check digit, and for <see cref="LegacyGraceDaysSetting"/> days after that (3 when not
/// set; a negative value counts as 0) a tube made before then may still be found by its exact number, which does not
/// check, and only while no tube made since has a number it could be a mistyping of (<see cref="Near"/>). New numbers
/// start just above the old ones, so early in the grace period the first new tube's number typed with its last digit wrong
/// is often an old tube's: that finds neither, and a result an analyser sends for a number one slip from an old tube still
/// in the lab is held for a person (<see cref="NearOldTubeAsync"/>, for as long as the setting is set). A result found
/// through an old tube's number is never auto-validated, and the pathologist verifying it is told why
/// (<see cref="DoubtAsync"/>). After the grace period the exact number of an old tube finds nothing
/// (<see cref="BeforeCheckDigitCode"/>): the tube is found by its patient or its order on the lab screens that search by
/// those. A tube made since is never found by a number that does not check.
/// </para>
/// <para>
/// What a number finds is a filter on tubes that holds the number and a time as values, and nothing else: it goes into
/// the caller's own query (a search, a look-up) and is translated there, every source of that query keeping its filters.
/// Whether a tube made since is one slip away is read first, in a query of its own: that reads every facility's tubes,
/// and inside the caller's query EF Core would lift the facility filter from all of it, which QueryFilterGuard refuses
/// (once the setting was written, the lab's searches answered 500 and analyser results for such a number were refused).
/// </para>
/// </summary>
internal sealed class TubeNumbers(HospitalDbContext db, ISettingsService settings, TimeProvider time, ILogger<TubeNumbers>? logger = null)
{
    /// <summary>
    /// The hospital-wide setting holding when this database's tube numbers started ending in a check digit (UTC), which
    /// the Diagnostics seeder writes as it brings the tube numbers to it. Not set on a database that never numbered a tube
    /// without one.
    /// </summary>
    public const string CheckDigitSinceSetting = "lab.tubeCheckDigitSince";

    /// <summary>
    /// The hospital-wide setting holding for how many days after <see cref="CheckDigitSinceSetting"/> a number that does not
    /// check may still find a tube numbered before the check digit (<see cref="DefaultLegacyGraceDays"/> when not set). After
    /// that such a number finds no tube; the tube is still found by its patient or its order number on the worklist, and by its order on the lab orders list.
    /// </summary>
    public const string LegacyGraceDaysSetting = "lab.tubeLegacyGraceDays";

    /// <summary>Days after the switch to the check digit in which a number that does not check may still find an old tube.</summary>
    public const int DefaultLegacyGraceDays = 3;

    /// <summary>The longest grace period read from <see cref="LegacyGraceDaysSetting"/>: a larger value counts as this.</summary>
    public const int MaxLegacyGraceDays = 30;

    /// <summary>What the pathologist is told about a result for a tube numbered before the check digit (never auto-validated).</summary>
    public const string NoCheckDigitNotice = Domain.Laboratory.Rules.AutoValidationPolicy.NoCheckDigitNotice;

    /// <summary>What the pathologist is told about a result for a tube whose number is one slip from an old tube's, still in the lab.</summary>
    public const string NearOldTubeNotice = Domain.Laboratory.Rules.AutoValidationPolicy.NearOldTubeNotice;

    /// <summary>The error a lab screen gets for the exact number of a tube numbered before the check digit, once it can no longer be found by it.</summary>
    public const string BeforeCheckDigitCode = "lab.tube_number_before_check_digit";

    /// <summary>True when <paramref name="tube"/> was numbered before tube numbers had a check digit (made before <paramref name="checkDigitSince"/>).</summary>
    public static bool IsNumberedWithoutCheckDigit(LabSample tube, DateTimeOffset? checkDigitSince) =>
        checkDigitSince is { } since && tube.CreatedAt < since;

    /// <summary>The error a lab screen gets for a mistyped tube number (<see cref="IsMistyped"/>), with <see cref="MistypedMessage"/>.</summary>
    public const string MistypedCode = "lab.tube_number_mistyped";

    /// <summary>True when <paramref name="number"/> is digits that end in their check digit, as every tube number now does.</summary>
    public static bool Verifies(string number) => number.Length > 1 && number.All(char.IsAsciiDigit) && DammCheckDigit.Verifies(number);

    /// <summary>
    /// True for a tube number with a digit typed wrong or two neighbouring digits swapped: 10 digits, the last of which does
    /// not match the others.
    /// </summary>
    public static bool IsMistyped(string number) => number.Length == 10 && number.All(char.IsAsciiDigit) && !DammCheckDigit.Verifies(number);

    /// <summary>
    /// When this database's tube numbers started ending in a check digit; null when every tube it has carries one, or when
    /// the setting holds no time (then no number that does not check finds a tube).
    /// </summary>
    public async Task<DateTimeOffset?> CheckDigitSinceAsync(CancellationToken ct)
    {
        try
        {
            return await settings.GetAsync<DateTimeOffset?>(CheckDigitSinceSetting, null, ct);
        }
        catch (JsonException ex)
        {
            logger?.LogWarning(ex, "{Setting} cannot be read as a time: tubes numbered before the check digit are not told apart from the others", CheckDigitSinceSetting);
            return null;
        }
    }

    /// <summary>
    /// How many days after <see cref="CheckDigitSinceSetting"/> a number that does not check may still find an old tube:
    /// <see cref="DefaultLegacyGraceDays"/> when not set or not a whole number, never below 0 or above
    /// <see cref="MaxLegacyGraceDays"/>. One bad value never stops the look-ups.
    /// </summary>
    public async Task<int> LegacyGraceDaysAsync(CancellationToken ct)
    {
        try
        {
            return ClampGraceDays(await settings.GetAsync<int?>(LegacyGraceDaysSetting, null, ct));
        }
        catch (JsonException ex)
        {
            logger?.LogWarning(ex, "{Setting} cannot be read as a whole number of days: {Default} days are used", LegacyGraceDaysSetting, DefaultLegacyGraceDays);
            return DefaultLegacyGraceDays;
        }
    }

    /// <summary>The grace period a stored value means: the default when none, within 0 to <see cref="MaxLegacyGraceDays"/> otherwise.</summary>
    public static int ClampGraceDays(int? stored) => Math.Clamp(stored ?? DefaultLegacyGraceDays, 0, MaxLegacyGraceDays);

    /// <summary>
    /// The tubes <paramref name="number"/> may find, as of this database: when its tube numbers gained their check digit,
    /// and whether any facility's tube made since has a number <paramref name="number"/> could be a mistyping of, which is
    /// read in a query of its own. The rule is
    /// <see cref="MatchingAsync(string, DateTimeOffset?, Func{Expression{Func{LabSample, bool}}, Task{bool}}, DateTimeOffset, int)"/>.
    /// A number that checks needs neither setting.
    /// </summary>
    public async Task<Expression<Func<LabSample, bool>>> MatchingAsync(string number, CancellationToken ct)
    {
        var since = Verifies(number) ? null : await CheckDigitSinceAsync(ct);
        var graceDays = since is null ? DefaultLegacyGraceDays : await LegacyGraceDaysAsync(ct);
        return await MatchingAsync(number, since, madeSince =>
            db.Set<LabSample>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AnyAsync(madeSince, ct),
            time.GetUtcNow(), graceDays);
    }

    /// <summary>
    /// What to tell the pathologist of a result that came for <paramref name="tube"/>, which an analyser or a person found
    /// by <paramref name="number"/>: that the tube was numbered before the check digit, or that its number is one slip from
    /// that of an old tube still in the lab (in a query of its own over every facility).
    /// </summary>
    public async Task<TubeNumberDoubt> DoubtAsync(LabSample tube, string number, CancellationToken ct)
    {
        if (await CheckDigitSinceAsync(ct) is not { } since)
        {
            return default;
        }

        if (IsNumberedWithoutCheckDigit(tube, since))
        {
            return new TubeNumberDoubt(NoCheckDigit: true, NearOldTube: false);
        }

        if (!Verifies(number))
        {
            return default;
        }

        var near = await NearOldTubeAsync(number, since, madeBefore =>
            db.Set<LabSample>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AnyAsync(madeBefore, ct));
        return new TubeNumberDoubt(NoCheckDigit: false, near);
    }

    /// <summary>
    /// True when <paramref name="number"/>, which checks, is one slip (a digit wrong, two neighbours swapped) from the number
    /// of a tube numbered before <paramref name="checkDigitSince"/> that is still Collected, Received or InProcess
    /// (<paramref name="anyTube"/> says whether any tube meets the condition it is given): the number may be that old tube's,
    /// typed with a digit wrong, and it would find a newer tube instead. Not bound by the grace period: the old tube is
    /// still in the lab, and its number no longer finds it, so a slip of it is as likely a mistake as ever. An old tube's
    /// number has no check digit, so a slip from it checks about one time in nine.
    /// </summary>
    public static async Task<bool> NearOldTubeAsync(
        string number, DateTimeOffset? checkDigitSince, Func<Expression<Func<LabSample, bool>>, Task<bool>> anyTube)
    {
        if (checkDigitSince is not { } since || !Verifies(number))
        {
            return false;
        }

        string[] slips = [.. Slips(number)];
        return slips.Length > 0 && await anyTube(t =>
            slips.Contains(t.Barcode) && t.CreatedAt < since
            && (t.Status == SampleStatus.Collected || t.Status == SampleStatus.Received || t.Status == SampleStatus.InProcess));
    }

    /// <summary>True when <paramref name="number"/> does not check and the grace period for tubes numbered before the check digit is over.</summary>
    public static bool GraceOver(string number, DateTimeOffset? checkDigitSince, DateTimeOffset now, int graceDays) =>
        !Verifies(number) && checkDigitSince is { } since && GracePassed(since, now, graceDays);

    /// <summary>
    /// True when <paramref name="graceDays"/> (0 to <see cref="MaxLegacyGraceDays"/>) have passed since
    /// <paramref name="since"/>. A difference, not <c>since.AddDays</c>, which throws for a time near the largest one.
    /// </summary>
    public static bool GracePassed(DateTimeOffset since, DateTimeOffset now, int graceDays) =>
        now - since >= TimeSpan.FromDays(Math.Clamp(graceDays, 0, MaxLegacyGraceDays));

    /// <summary>
    /// True when <paramref name="number"/> is the exact number of a tube numbered before the check digit that can no longer
    /// be found by it (the grace period is over): staff are then told to find the tube by its patient or its order, not
    /// that a digit was typed wrong. Reads the tubes the caller's facility sees, as a look-up by that number would.
    /// </summary>
    public async Task<bool> IsClosedOldNumberAsync(string number, CancellationToken ct)
    {
        if (Verifies(number) || await CheckDigitSinceAsync(ct) is not { } since
            || !GraceOver(number, since, time.GetUtcNow(), await LegacyGraceDaysAsync(ct)))
        {
            return false;
        }

        return await db.Set<LabSample>().AnyAsync(s => s.Barcode == number && s.CreatedAt < since, ct);
    }

    /// <summary>
    /// The numbers of the same length that differ from <paramref name="number"/> in one digit, or in two neighbouring digits
    /// swapped, whether or not they check.
    /// </summary>
    public static IReadOnlyList<string> Slips(string number)
    {
        var slips = new List<string>();
        if (number.Length < 2 || !number.All(char.IsAsciiDigit))
        {
            return slips;
        }

        var digits = number.ToCharArray();
        for (var place = 0; place < digits.Length; place++)
        {
            var own = digits[place];
            for (var digit = '0'; digit <= '9'; digit++)
            {
                if (digit != own)
                {
                    digits[place] = digit;
                    slips.Add(new string(digits));
                }
            }

            digits[place] = own;
        }

        for (var place = 0; place + 1 < digits.Length; place++)
        {
            if (digits[place] != digits[place + 1])
            {
                (digits[place], digits[place + 1]) = (digits[place + 1], digits[place]);
                slips.Add(new string(digits));
                (digits[place], digits[place + 1]) = (digits[place + 1], digits[place]);
            }
        }

        return [.. slips.Distinct(StringComparer.Ordinal)];
    }

    /// <summary>
    /// The tubes <paramref name="number"/> may find: the one with that number when it ends in its check digit. Otherwise
    /// only one numbered before tube numbers had a check digit (made before <paramref name="checkDigitSince"/>), and only
    /// when no tube made since has a number <paramref name="number"/> could be a mistyping of (<see cref="Near"/>), which
    /// <paramref name="anyTube"/> says: whether any tube meets the condition it is given. None in a database whose tubes
    /// all have a check digit, and none once <paramref name="graceDays"/> have passed since <paramref name="checkDigitSince"/>
    /// (<paramref name="now"/>): then a number that does not check finds no tube. The filter holds the number and the time as values only, so any query on tubes can take it.
    /// </summary>
    public static async Task<Expression<Func<LabSample, bool>>> MatchingAsync(
        string number, DateTimeOffset? checkDigitSince, Func<Expression<Func<LabSample, bool>>, Task<bool>> anyTube,
        DateTimeOffset now, int graceDays = DefaultLegacyGraceDays)
    {
        if (Verifies(number))
        {
            return s => s.Barcode == number;
        }

        if (checkDigitSince is not { } since)
        {
            return s => false;
        }

        if (GracePassed(since, now, graceDays))
        {
            return s => false;
        }

        string[] near = [.. Near(number)];
        if (near.Length > 0 && await anyTube(t => near.Contains(t.Barcode) && t.CreatedAt >= since))
        {
            return s => false;
        }

        return s => s.Barcode == number && s.CreatedAt < since;
    }

    /// <summary>
    /// A search's condition on a tube: one <paramref name="byNumber"/> finds
    /// (<see cref="MatchingAsync(string, CancellationToken)"/>), or one <paramref name="otherwise"/> finds (by its patient,
    /// by its order). One condition with one parameter, made by putting the tube of <paramref name="byNumber"/> in place of
    /// that of <paramref name="otherwise"/>, not by calling either: EF translates it in the search's own query.
    /// </summary>
    public static Expression<Func<LabSample, bool>> Or(Expression<Func<LabSample, bool>> byNumber, Expression<Func<LabSample, bool>> otherwise)
    {
        var tube = byNumber.Parameters[0];
        return Expression.Lambda<Func<LabSample, bool>>(
            Expression.OrElse(byNumber.Body, ReplacingExpressionVisitor.Replace(otherwise.Parameters[0], tube, otherwise.Body)), tube);
    }

    /// <summary>
    /// The numbers that end in their check digit and differ from <paramref name="number"/> in one digit, or in two
    /// neighbouring digits swapped: the tube numbers it can be a mistyping of. One in each place for a wrong digit (the check
    /// digit decides which), and one for each swap that checks.
    /// </summary>
    public static IReadOnlyList<string> Near(string number)
    {
        var near = new List<string>();
        if (number.Length < 2 || !number.All(char.IsAsciiDigit))
        {
            return near;
        }

        var digits = number.ToCharArray();
        for (var place = 0; place < digits.Length; place++)
        {
            var own = digits[place];
            for (var digit = '0'; digit <= '9'; digit++)
            {
                digits[place] = digit;
                if (digit != own && DammCheckDigit.Verifies(digits))
                {
                    near.Add(new string(digits));
                }
            }

            digits[place] = own;
        }

        for (var place = 0; place + 1 < digits.Length; place++)
        {
            if (digits[place] != digits[place + 1])
            {
                (digits[place], digits[place + 1]) = (digits[place + 1], digits[place]);
                if (DammCheckDigit.Verifies(digits))
                {
                    near.Add(new string(digits));
                }

                (digits[place], digits[place + 1]) = (digits[place + 1], digits[place]);
            }
        }

        return [.. near.Distinct(StringComparer.Ordinal)];
    }

    /// <summary>What staff are told when they type the exact number of a tube numbered before the check digit, after the grace period (<see cref="IsClosedOldNumberAsync"/>).</summary>
    public static string BeforeCheckDigitMessage(string number) =>
        $"{number} is the number of a tube made before tube numbers had a check digit. It can no longer be found by that number, " +
        "because a number typed with a digit wrong could find another patient's tube. Find the tube by its patient or its order.";

    /// <summary>Why an analyser's results for the number of an old tube, after the grace period (<see cref="IsClosedOldNumberAsync"/>), are kept for the lab.</summary>
    public static string BeforeCheckDigitByAnalyser(string instrumentCode, string number) =>
        $"{instrumentCode} sent sample {number}, the number of a tube made before tube numbers had a check digit. A tube like that is no " +
        "longer found by its number, so no tube was changed. Find the tube by its patient or its order and put these results on its tests.";

    /// <summary>What staff are told when they type a mistyped tube number (<see cref="IsMistyped"/>).</summary>
    public static string MistypedMessage(string number) =>
        $"{number} is not a tube number: its last digit, the check digit, does not match the others. A digit was typed wrong, " +
        "or two were swapped. Check the number written on the tube and type it again.";

    /// <summary>Why an analyser's results for a mistyped tube number (<see cref="IsMistyped"/>) are kept for the lab.</summary>
    public static string MistypedByAnalyser(string instrumentCode, string number) =>
        $"{instrumentCode} sent sample {number}, which is not a tube number: its last digit, the check digit, does not match the " +
        "others, so a digit was typed wrong on the analyser or two were swapped. No tube was changed. Find the tube that was run " +
        "and put these results on its tests.";
}

/// <summary>What may make a result's tube the wrong one (<see cref="TubeNumbers.DoubtAsync"/>): the result is never auto-validated.</summary>
internal readonly record struct TubeNumberDoubt(bool NoCheckDigit, bool NearOldTube);
