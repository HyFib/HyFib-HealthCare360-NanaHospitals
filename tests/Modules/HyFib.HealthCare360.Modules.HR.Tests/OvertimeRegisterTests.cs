using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using HyFib.HealthCare360.Modules.HR.Domain;

namespace HyFib.HealthCare360.Modules.HR.Tests;

/// <summary>
/// A hospital's own attendance register for November 2026, paid through the production code (Fixtures/attendance-register-2026-11.json:
/// the 14 staff with overtime, pseudonymised E01 to E14, their daily marks and overtime entries to the 25th). Every entry is worked
/// on the reader as the attendance calculator reads it, applied for by the employee, approved by Operations and then by HR, and paid
/// at ₹100 an hour (₹20,800 of wages over 208 hours) twice over. The totals the hospital kept by hand on two sheets come out: 184.5
/// hours in 73 entries for 14 staff, 13 of them away from the hospital, ₹36,900; and the hour of an X-ray call-in on a week off,
/// which earned nothing before the reader's overtime keys were read, is paid.
/// </summary>
public sealed class OvertimeRegisterTests
{
    private static readonly Guid Facility = Guid.CreateVersion7();
    private static readonly Guid Operations = Guid.CreateVersion7();
    private static readonly Guid Hr = Guid.CreateVersion7();

    /// <summary>09:00–17:30 with a 30-minute break: 480 net minutes, 10 minutes grace, overtime from 30 minutes.</summary>
    private static readonly ShiftTimes General = new(new TimeOnly(9, 0), new TimeOnly(17, 30), 30, 10, 240, 420, 30);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private static readonly Lazy<string> Text = new(() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "attendance-register-2026-11.json")));

    private static readonly Lazy<Register> Book = new(() => JsonSerializer.Deserialize<Register>(Text.Value, Json)!);

    private static readonly Lazy<Paid> Payroll = new(PayTheRegister);

    private sealed record Register(string Source, IReadOnlyList<DateOnly> Period, DateOnly FestivalHoliday, RegisterTotals Totals, IReadOnlyList<RegisterStaff> Overtime);

    private sealed record RegisterTotals(decimal OvertimeHours, int OvertimeEntries, int OvertimeEmployees, decimal OffPremisesHours);

    private sealed record RegisterStaff(string Code, decimal RegisterTotalHours, IReadOnlyDictionary<string, string?>? Marks, IReadOnlyList<RegisterEntry> Entries);

    private sealed record RegisterEntry(DateOnly Date, decimal Hours, OvertimeCategory Category, OvertimeLocation Location);

    /// <summary>An entry of the register as it was worked, applied for and approved, and paid.</summary>
    private sealed record Line(RegisterStaff Staff, RegisterEntry Entry, AttendanceOutcome Reader, OvertimeRequest Request, OvertimePayItem Item);

    private sealed record Paid(IReadOnlyList<Line> Lines, IReadOnlyList<string> Warnings);

    /// <summary>
    /// The day as the reader saw it. On a day marked present, the shift's punches and, after it, an OT-In and an OT-Out around the
    /// entry's hours: the festival holiday among them, as the staff the register marks present on it were rostered on duty, and a
    /// rostered shift decides the day before the holiday does (AttendanceService.CalendarFor). On a day marked off, only the OT-In
    /// and OT-Out of a call-in, on a week off.
    /// </summary>
    private static (AttendanceOutcome Reader, TimeOnly Start) Worked(RegisterStaff staff, RegisterEntry entry)
    {
        var minutes = (int)(entry.Hours * 60);
        var offDay = staff.Marks?.GetValueOrDefault(entry.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) == "OFF";
        var start = offDay ? new TimeOnly(10, 40) : new TimeOnly(18, 0);
        var otIn = entry.Date.ToDateTime(start);
        List<DayPunch> punches = offDay
            ? []
            : [new(entry.Date.ToDateTime(General.Start), PunchKind.Regular), new(entry.Date.ToDateTime(General.End), PunchKind.Regular)];
        punches.AddRange([new DayPunch(otIn, PunchKind.OvertimeStart), new DayPunch(otIn.AddMinutes(minutes), PunchKind.OvertimeEnd)]);

        var (regular, windows) = OvertimeWindows.Pair(punches);
        var day = offDay
            ? new AttendanceDayInput(entry.Date, DayKind.WeekOff, null, regular, OvertimeWindows: windows)
            : new AttendanceDayInput(entry.Date, DayKind.Working, General, regular, OvertimeWindows: windows);
        return (AttendanceCalculator.Calculate(day), start);
    }

    /// <summary>The entry applied for by the employee the day after, and approved by Operations and then by HR, three people.</summary>
    private static OvertimeRequest Approved(Guid employeeId, Guid employeeUser, RegisterStaff staff, RegisterEntry entry, TimeOnly start)
    {
        var today = entry.Date.AddDays(1);
        var now = new DateTimeOffset(today.ToDateTime(new TimeOnly(6, 0)), TimeSpan.Zero);
        var place = entry.Location == OvertimeLocation.OffPremises ? "Away from the hospital" : null;
        var raised = OvertimeRequest.Raise(Facility, employeeId, entry.Date, start, start.AddMinutes((int)(entry.Hours * 60)), entry.Category, entry.Location, place,
            $"{entry.Category} overtime, as in the register", employeeUser, staff.Code, onBehalf: false, OvertimeTerms.Default, today, now);
        raised.IsSuccess.ShouldBeTrue(raised.Error?.Message);
        var request = raised.Value;
        request.ApproveByOperations(Operations, "Operations", null, employeeUser, now).IsSuccess.ShouldBeTrue();
        request.ApproveByHr(Hr, "HR", null, employeeUser, now).IsSuccess.ShouldBeTrue();
        return request;
    }

    private static Paid PayTheRegister()
    {
        var wage = OvertimePay.HourlyWage([new("BASIC", "Basic Salary", SalaryComponentKind.Earning, SalaryCalculationType.Fixed, 20_800, 10)], 208m);
        var lines = new List<Line>();
        var warnings = new List<string>();
        foreach (var staff in Book.Value.Overtime)
        {
            var (employeeId, employeeUser) = (Guid.CreateVersion7(), Guid.CreateVersion7());
            var worked = staff.Entries.Select(entry =>
            {
                var (reader, start) = Worked(staff, entry);
                return (Entry: entry, Reader: reader, Request: Approved(employeeId, employeeUser, staff, entry, start));
            }).ToList();

            // The employee's payslip for November: each request on the day it was worked, with what the reader proves for that day.
            var proved = worked.ToDictionary(w => w.Entry.Date, w => w.Reader);
            var slip = OvertimePay.ForPayslip(
                worked.Select(w => new ApprovedOvertime(w.Request.Id, w.Request.WorkDate, w.Request.StartTime, w.Request.Minutes)), 2026,
                date => new OvertimeDayFacts(true, proved[date].OvertimeMinutes, proved[date].Flags, false, 0, wage, OvertimeTerms.Default));

            warnings.AddRange(slip.Warnings);
            lines.AddRange(worked.Select(w => new Line(staff, w.Entry, w.Reader, w.Request, slip.Items.Single(i => i.RequestId == w.Request.Id))));
        }

        return new Paid(lines, warnings);
    }

    [Fact]
    public void The_register_is_pseudonymised_and_holds_only_what_it_documents()
    {
        using var document = JsonDocument.Parse(Text.Value);
        var root = document.RootElement;

        Names(root).ShouldBe(["source", "period", "festivalHoliday", "totals", "overtime"], ignoreOrder: true);
        Names(root.GetProperty("totals")).ShouldBe(["overtimeHours", "overtimeEntries", "overtimeEmployees", "offPremisesHours"], ignoreOrder: true);
        foreach (var staff in root.GetProperty("overtime").EnumerateArray())
        {
            Names(staff).ShouldBe(["code", "registerTotalHours", "marks", "entries"], ignoreOrder: true);
            (staff.GetProperty("code").GetString() ?? string.Empty).ShouldMatch(@"^E\d\d$");
            if (staff.GetProperty("marks").ValueKind == JsonValueKind.Object)
            {
                foreach (var mark in staff.GetProperty("marks").EnumerateObject())
                {
                    DateOnly.ParseExact(mark.Name, "yyyy-MM-dd", CultureInfo.InvariantCulture).Month.ShouldBe(11);
                    (mark.Value.ValueKind == JsonValueKind.Null || mark.Value.GetString() is "P" or "OFF").ShouldBeTrue($"{mark.Name}: {mark.Value}");
                }
            }

            foreach (var entry in staff.GetProperty("entries").EnumerateArray())
            {
                Names(entry).ShouldBe(["date", "hours", "category", "location"], ignoreOrder: true);
            }
        }

        // Categories and places are the application's own words; codes are distinct; nothing else is free text but the source note.
        Book.Value.Overtime.Select(s => s.Code).ShouldBeUnique();
        Book.Value.Overtime.SelectMany(s => s.Entries).ShouldAllBe(e => Enum.IsDefined(e.Category) && Enum.IsDefined(e.Location));

        static IEnumerable<string> Names(JsonElement element) => element.EnumerateObject().Select(p => p.Name);
    }

    [Fact]
    public void The_registers_own_totals_are_as_the_hospital_kept_them()
    {
        var book = Book.Value;

        book.Totals.ShouldBe(new RegisterTotals(184.5m, 73, 14, 13m));
        book.Period.ShouldBe([new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 25)]);

        // The first sheet's totals per employee agree with the entries of the second.
        book.Overtime.ShouldAllBe(s => s.Entries.Sum(e => e.Hours) == s.RegisterTotalHours);
        book.Overtime.SelectMany(s => s.Entries).ShouldAllBe(e => e.Date >= book.Period[0] && e.Date <= book.Period[1] && e.Hours * 60 % 30 == 0);
    }

    [Fact]
    public void Every_entry_is_proved_by_the_reader_applied_for_and_approved_by_three_people()
    {
        var lines = Payroll.Value.Lines;

        lines.Count.ShouldBe(73);
        lines.ShouldAllBe(l => l.Reader.OvertimeMinutes == (int)(l.Entry.Hours * 60));
        lines.ShouldAllBe(l => l.Reader.ShortfallMinutes == 0 && (l.Reader.Flags & AttendanceFlags.OvertimeWindow) != 0);
        lines.ShouldAllBe(l => l.Request.Status == OvertimeStatus.Approved && l.Request.Minutes == (int)(l.Entry.Hours * 60));
        lines.ShouldAllBe(l => l.Request.RequestedByUserId != l.Request.OperationsApproverUserId
                               && l.Request.OperationsApproverUserId != l.Request.HrApproverUserId
                               && l.Request.HrApproverUserId != l.Request.RequestedByUserId);
    }

    [Fact]
    public void The_month_pays_the_registers_184_and_a_half_hours_of_73_entries_for_14_staff_at_twice_100_rupees_an_hour()
    {
        var (lines, warnings) = (Payroll.Value.Lines, Payroll.Value.Warnings);

        // Every entry pays exactly its hours, at ₹100 an hour twice over.
        lines.ShouldAllBe(l => l.Item.PaidMinutes == l.Item.ApprovedMinutes && l.Item.HourlyWage == 100m && l.Item.Multiplier == 2.0m);
        warnings.ShouldBeEmpty();

        (lines.Sum(l => l.Item.PaidMinutes) / 60m).ShouldBe(184.5m);
        lines.Count(l => l.Item.PaidMinutes > 0).ShouldBe(73);
        lines.Where(l => l.Item.PaidMinutes > 0).Select(l => l.Staff.Code).Distinct().Count().ShouldBe(14);
        lines.Sum(l => l.Item.Amount).ShouldBe(36_900m);

        // Each employee is paid the total the register's first sheet gives them.
        lines.GroupBy(l => l.Staff).ShouldAllBe(g => g.Sum(l => l.Item.PaidMinutes) / 60m == g.Key.RegisterTotalHours);
    }

    [Fact]
    public void Thirteen_hours_were_worked_away_from_the_hospital_at_camps_and_on_a_patient_transfer()
    {
        var away = Payroll.Value.Lines.Where(l => l.Request.Location == OvertimeLocation.OffPremises).ToList();

        (away.Sum(l => l.Item.PaidMinutes) / 60m).ShouldBe(13m);
        away.Select(l => l.Request.Category).Distinct().ShouldBe([OvertimeCategory.Camp, OvertimeCategory.PatientTransfer], ignoreOrder: true);
        away.ShouldAllBe(l => l.Request.Place != null);
    }

    [Fact]
    public void The_hour_of_a_call_in_on_a_week_off_is_paid()
    {
        // E07 was off on Sunday 22 November and came in for an hour, marked with OT-In and OT-Out.
        var callIn = Payroll.Value.Lines.Single(l => l.Staff.Code == "E07" && l.Entry.Date == new DateOnly(2026, 11, 22));

        callIn.Staff.Marks!["2026-11-22"].ShouldBe("OFF");
        (callIn.Reader.Status, callIn.Reader.OffDays, callIn.Reader.OvertimeMinutes).ShouldBe((AttendanceStatus.WeekOff, 1m, 60));
        (callIn.Item.PaidMinutes, callIn.Item.Amount).ShouldBe((60, 200m));
    }
}
