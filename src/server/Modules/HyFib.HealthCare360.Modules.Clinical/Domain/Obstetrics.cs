namespace HyFib.HealthCare360.Modules.Clinical.Domain;

/// <summary>
/// A pregnancy flag on the patient (<see cref="PatientAlert"/> of type <see cref="PatientAlertType.Pregnancy"/>) at the time
/// being scored (on then, though it may have been taken off since): when it was put on, its expected delivery date (the
/// flag's end date) and, once she has delivered, the day she did.
/// </summary>
/// <param name="RaisedAt">
/// When the flag was put on (<see cref="PatientAlert.EffectiveFrom"/>). A pregnancy flag put on by the day of her latest
/// recorded delivery was that pregnancy's, left on after it, and says nothing of a later day.
/// </param>
public sealed record PregnancyFlag(DateTimeOffset RaisedAt, DateOnly? ExpectedDelivery, DateOnly? DeliveredOn);

/// <summary>
/// Whether a woman is pregnant or within six weeks after a delivery on a given day, from what HC360 records: the pregnancy
/// flag a doctor or nurse puts on her (with the expected delivery date, or the day she delivered), the births of the
/// hospital's birth register recorded against her as the mother, and a maternity stay (a maternity admission, or a stay in
/// a maternity ward). Days are the hospital's calendar days (India time, <see cref="EarlyWarning.HospitalDay"/>).
/// </summary>
public static class Obstetrics
{
    /// <summary>Six weeks: how long after a delivery she stays on the maternity chart.</summary>
    public const int PostnatalDays = 42;

    /// <summary>The longest a pregnancy lasts (43 weeks): a delivery up to this long after a day means she was pregnant that day.</summary>
    public const int LongestPregnancyDays = 301;

    /// <summary>
    /// The obstetric stage at <paramref name="at"/> (<see cref="StageOn"/>), each instant read as the hospital's calendar day:
    /// a set taken at 00:30 in India is on that day, though it is still the day before in UTC.
    /// </summary>
    /// <param name="births">When each birth she gave was (the birth register's <c>BornAt</c>, not the ones entered in error).</param>
    /// <param name="maternityStaySince">When her maternity stay on that day began; null without one.</param>
    public static ObstetricStage? StageAt(
        IEnumerable<PregnancyFlag> activeFlags, IEnumerable<DateTimeOffset> births, DateTimeOffset? maternityStaySince, DateTimeOffset at) =>
        StageOn(activeFlags, births.Select(EarlyWarning.HospitalDay), maternityStaySince is { } since ? EarlyWarning.HospitalDay(since) : null,
            EarlyWarning.HospitalDay(at));

    /// <summary>
    /// The obstetric stage on <paramref name="on"/>, or null when neither applies:
    /// <list type="bullet">
    /// <item>postnatal for six weeks after a delivery (a birth of the register, or the day of delivery on her pregnancy
    /// flag), which wins over a pregnancy flag nobody took off;</item>
    /// <item>pregnant on a day before a delivery recorded since (observations entered for an earlier time);</item>
    /// <item>pregnant while a pregnancy flag without a delivery is on her, from the day it was put on (observations entered
    /// for a day before the flag existed are not moved by it) until six weeks after its expected delivery date (past that
    /// date she is overdue or has delivered unrecorded, the maternity chart either way), unless the flag was put on by the
    /// day of her latest recorded delivery: then it was that pregnancy's, and a new pregnancy needs a new flag;</item>
    /// <item>in a maternity stay that day: pregnant, or postnatal once she has delivered during it, with no flag needed.</item>
    /// </list>
    /// </summary>
    /// <param name="maternityStaySince">The day her maternity stay on <paramref name="on"/> began; null without one.</param>
    public static ObstetricStage? StageOn(IEnumerable<PregnancyFlag> activeFlags, IEnumerable<DateOnly> births, DateOnly? maternityStaySince, DateOnly on)
    {
        var flags = activeFlags.ToList();
        var deliveries = births.Concat(flags.Where(f => f.DeliveredOn is not null).Select(f => f.DeliveredOn!.Value)).ToList();
        if (deliveries.Any(d => d <= on && on.DayNumber - d.DayNumber <= PostnatalDays))
        {
            return ObstetricStage.Postnatal;
        }

        if (deliveries.Any(d => d > on && d.DayNumber - on.DayNumber <= LongestPregnancyDays))
        {
            return ObstetricStage.Pregnant;
        }

        DateOnly? latestDelivery = deliveries.Count == 0 ? null : deliveries.Max();
        if (flags.Any(f => f.DeliveredOn is null
                           && EarlyWarning.HospitalDay(f.RaisedAt) <= on
                           && (latestDelivery is not { } latest || EarlyWarning.HospitalDay(f.RaisedAt) > latest)
                           && (f.ExpectedDelivery is not { } expected || on.DayNumber - expected.DayNumber <= PostnatalDays)))
        {
            return ObstetricStage.Pregnant;
        }

        if (maternityStaySince is { } since)
        {
            return deliveries.Any(d => d >= since && d <= on) ? ObstetricStage.Postnatal : ObstetricStage.Pregnant;
        }

        return null;
    }
}
