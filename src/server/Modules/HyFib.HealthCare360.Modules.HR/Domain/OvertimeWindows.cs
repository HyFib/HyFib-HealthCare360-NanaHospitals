namespace HyFib.HealthCare360.Modules.HR.Domain;

/// <summary>What a punch means for the day's attendance, read from the key pressed on the terminal (<see cref="OvertimeWindows.KindOf"/>).</summary>
public enum PunchKind
{
    /// <summary>
    /// Any key but the two overtime keys, and every corrected time: read as a day's punches always were, the first in and the
    /// last out.
    /// </summary>
    Regular = 0,

    /// <summary>OT-In (punch state 4): overtime begins, on the premises or on leaving for an overtime job (a camp, a patient transfer).</summary>
    OvertimeStart,

    /// <summary>OT-Out (punch state 5): the overtime is over, or the employee is back from the job.</summary>
    OvertimeEnd,
}

/// <summary>A punch in local (IST) wall-clock time, with what its key means.</summary>
public sealed record DayPunch(DateTime At, PunchKind Kind);

/// <summary>
/// Overtime the employee marked on the terminal: from an OT-In to the punch that closed it, in local time. An OT-In nothing
/// closed is unclosed (<see cref="End"/> null): it tells when the overtime began but not when it ended, so it is worth no
/// minutes of its own until the return time is known. A missed-punch regularisation with that time adds it as a punch, which
/// closes the window (<see cref="OvertimeWindows.Pair"/>), so the correction needs nothing of its own.
/// </summary>
/// <param name="StartInferred">
/// No OT-In was pressed: an OT-Out with no window open closed one taken to begin at the punch before it (the employee stayed on
/// after the out-punch). The end is marked and the start is not, so the day is flagged for the approvers to check
/// (<see cref="AttendanceFlags.OvertimeStartInferred"/>).
/// </param>
public sealed record OvertimeWindow(DateTime Start, DateTime? End, bool StartInferred = false)
{
    /// <summary>Whether a punch closed the window.</summary>
    public bool IsClosed => End is not null;

    /// <summary>Whole minutes from start to end; 0 while unclosed.</summary>
    public int Minutes => End is { } end && end > Start ? (int)(end - Start).TotalMinutes : 0;
}

/// <summary>
/// Overtime read from the terminal's overtime keys (HR-04). Staff press OT-In (ZKTeco punch state 4) when overtime begins,
/// including when they leave the hospital for an overtime job (a camp, an ambulance transfer), and OT-Out (state 5) when it ends
/// or they are back. Only these two keys are given a meaning. The in/out states of the others cannot be relied on: staff press
/// whichever key is nearest, the ADMS parser reads a missing state as 0 and the training simulator sends 255, so every other
/// punch is read as punches always were, the first of the day in and the last out. A deliberate press of an overtime key is the
/// one signal that can be trusted, and it is what lets attendance tell an overtime job from time spent at home: worked time is
/// the union of the regular span and the overtime windows (<see cref="AttendanceCalculator"/>), so the evening at home between
/// a day's duty and a night's call-in is not counted, and an overtime window inside the duty is not counted twice.
/// <list type="bullet">
/// <item><see cref="KindOf"/> reads a punch's key; <see cref="Pair"/> turns a day's punches into its regular punches and its
/// overtime windows;</item>
/// <item><see cref="AttachOpenEnds"/> gives a day the punch that ends an overtime begun on it when the punch windows
/// (<see cref="PunchAllocator"/>) put that punch on no day or on the next one: an overtime job that runs past midnight, or past
/// the end of the day's window.</item>
/// </list>
/// </summary>
public static class OvertimeWindows
{
    /// <summary>The terminal's punch state for OT-In.</summary>
    public const int OvertimeInState = 4;

    /// <summary>The terminal's punch state for OT-Out.</summary>
    public const int OvertimeOutState = 5;

    /// <summary>
    /// The longest an overtime may run for its end to be looked for beyond its day's punches (<see cref="AttachOpenEnds"/>): no
    /// overtime runs longer than 16 hours, so a punch later than that is the next duty's, not this overtime's end.
    /// </summary>
    public static readonly TimeSpan MaxWindow = TimeSpan.FromHours(16);

    /// <summary>
    /// What a punch with the terminal's raw <paramref name="statusCode"/> (<see cref="AttendancePunch.StatusCode"/>) means: OT-In
    /// and OT-Out for states 4 and 5, a regular punch for anything else (check-in 0, check-out 1, the break keys 2 and 3, the
    /// simulator's 255, or no state at all).
    /// </summary>
    public static PunchKind KindOf(int? statusCode) => statusCode switch
    {
        OvertimeInState => PunchKind.OvertimeStart,
        OvertimeOutState => PunchKind.OvertimeEnd,
        _ => PunchKind.Regular,
    };

    /// <summary>
    /// A day's regular punches and overtime windows, read from its punches in time order:
    /// <list type="bullet">
    /// <item>an OT-In opens a window. One already open is closed at it and a new one opened, unless the OT-In comes within
    /// <see cref="ShiftDetector.RepeatedPunch"/> of the press before it: then it is the same key pressed again, and is
    /// ignored;</item>
    /// <item>an OT-Out closes the open window. With none open (an "orphan": the employee stayed on after the day's out-punch and
    /// pressed OT-Out going home) it closes a window that began at the punch before it, of any kind; as the day's first punch it
    /// has nothing to close and is read as a regular punch. Pressed again within <see cref="ShiftDetector.RepeatedPunch"/>, it is
    /// ignored;</item>
    /// <item>a regular punch closes the open window (the employee is back and pressed another key, or a corrected return time)
    /// and is a regular punch as well;</item>
    /// <item>a window still open after the last punch is unclosed.</item>
    /// </list>
    /// Presses run together the way <see cref="AttendanceNow"/> counts them: each within <see cref="ShiftDetector.RepeatedPunch"/>
    /// of the one before is the same press. Punches at the same moment are read OT-Out first, then regular, then OT-In, so a
    /// window is closed before the next one opens, and the result does not depend on the order the punches came in.
    /// </summary>
    public static (IReadOnlyList<DateTime> Regular, IReadOnlyList<OvertimeWindow> Windows) Pair(IReadOnlyList<DayPunch> punches)
    {
        var regular = new List<DateTime>();
        var windows = new List<OvertimeWindow>();
        DateTime? open = null;

        // The punch before this one, ignored or not (presses run together), and the last one that was not ignored.
        DayPunch? previous = null;
        DateTime? kept = null;
        foreach (var punch in InOrder(punches))
        {
            var pressedAgain = previous is { } before && punch.Kind != PunchKind.Regular && punch.Kind == before.Kind
                               && punch.At - before.At <= ShiftDetector.RepeatedPunch;
            previous = punch;
            if (pressedAgain)
            {
                continue;
            }

            switch (punch.Kind)
            {
                case PunchKind.OvertimeStart:
                    if (open is { } replaced)
                    {
                        windows.Add(new OvertimeWindow(replaced, punch.At));
                    }

                    open = punch.At;
                    break;
                case PunchKind.OvertimeEnd when open is { } running:
                    windows.Add(new OvertimeWindow(running, punch.At));
                    open = null;
                    break;
                case PunchKind.OvertimeEnd when kept is { } last:
                    windows.Add(new OvertimeWindow(last, punch.At, StartInferred: true));
                    break;
                case PunchKind.OvertimeEnd:
                    regular.Add(punch.At);
                    break;
                default:
                    if (open is { } closing)
                    {
                        windows.Add(new OvertimeWindow(closing, punch.At));
                        open = null;
                    }

                    regular.Add(punch.At);
                    break;
            }

            kept = punch.At;
        }

        if (open is { } unclosed)
        {
            windows.Add(new OvertimeWindow(unclosed, null));
        }

        return (regular, windows);
    }

    /// <summary>
    /// The punches of each day once every overtime begun on a day has the punch that ends it. The punch windows
    /// (<see cref="PunchAllocator"/>: from 4 hours before a shift's start to 6 hours after its end, or the calendar day without a
    /// shift) are drawn around regular duty, so an overtime job can fall outside them: an OT-Out at 01:30 after an evening's
    /// call-in may be on no day, or on the next day, where it would be read as that day's first punch and leave the overtime
    /// unclosed. So, in time order:
    /// <list type="bullet">
    /// <item>an OT-In no day's window holds is given to the day of its date (a call-in at 21:00 after a morning shift whose
    /// window ended at 20:00): an overtime belongs to the day it began on;</item>
    /// <item>an OT-In whose next punch in time is not its own day's (the last punch of its day) takes that punch when it comes
    /// within <see cref="MaxWindow"/> and is an OT-Out or a punch no day was given (a corrected return time, say).</item>
    /// </list>
    /// Another day's regular punch is never taken: the next morning's in-punch is that day's arrival, and an overtime followed by
    /// it stays unclosed until its end is corrected (<see cref="AttendanceFlags.OvertimeUnclosed"/>). Nor is another day's OT-In:
    /// it begins that day's own overtime.
    /// </summary>
    /// <param name="allocation">The punches as the punch windows give them, with those no window holds.</param>
    public static IReadOnlyDictionary<DateOnly, IReadOnlyList<DayPunch>> AttachOpenEnds(PunchAllocation<DayPunch> allocation)
    {
        // Every punch in time order with the day it is given to (none for a punch outside every window).
        var timeline = allocation.Days
            .SelectMany(day => day.Value.Select(punch => new Placed(punch, day.Key)))
            .Concat(allocation.Unallocated.Select(punch => new Placed(punch, null)))
            .OrderBy(placed => placed.Punch.At)
            .ThenBy(placed => TieOrder(placed.Punch.Kind))
            .ToList();

        foreach (var placed in timeline.Where(p => p.Day is null && p.Punch.Kind == PunchKind.OvertimeStart))
        {
            var date = DateOnly.FromDateTime(placed.Punch.At);
            if (allocation.Days.ContainsKey(date))
            {
                placed.Day = date;
            }
        }

        // When the overtime began: the first press of an OT-In pressed again.
        var began = DateTime.MinValue;
        for (var i = 0; i + 1 < timeline.Count; i++)
        {
            var (start, next) = (timeline[i], timeline[i + 1]);
            if (start.Punch.Kind != PunchKind.OvertimeStart || start.Day is not { } day)
            {
                continue;
            }

            var pressedAgain = i > 0 && timeline[i - 1] is { Punch.Kind: PunchKind.OvertimeStart } before && before.Day == day
                               && start.Punch.At - before.Punch.At <= ShiftDetector.RepeatedPunch;
            if (!pressedAgain)
            {
                began = start.Punch.At;
            }

            if (next.Day != day && next.Punch.At - began <= MaxWindow && (next.Punch.Kind == PunchKind.OvertimeEnd || next.Day is null))
            {
                next.Day = day;
            }
        }

        return allocation.Days.Keys.ToDictionary(
            date => date,
            date => (IReadOnlyList<DayPunch>)[.. timeline.Where(p => p.Day == date).Select(p => p.Punch)]);
    }

    /// <summary>Punches in time order; at the same moment an OT-Out first, then a regular punch, then an OT-In.</summary>
    private static IOrderedEnumerable<DayPunch> InOrder(IEnumerable<DayPunch> punches) =>
        punches.OrderBy(p => p.At).ThenBy(p => TieOrder(p.Kind));

    private static int TieOrder(PunchKind kind) => kind switch
    {
        PunchKind.OvertimeEnd => 0,
        PunchKind.Regular => 1,
        _ => 2,
    };

    /// <summary>A punch on the timeline, and the day it is given to (null: none).</summary>
    private sealed class Placed(DayPunch punch, DateOnly? day)
    {
        public DayPunch Punch { get; } = punch;

        public DateOnly? Day { get; set; } = day;
    }
}
