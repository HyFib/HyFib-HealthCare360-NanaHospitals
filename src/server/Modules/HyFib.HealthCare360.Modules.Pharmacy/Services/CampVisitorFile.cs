using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Camps;
using HyFib.HealthCare360.Platform.Files;

namespace HyFib.HealthCare360.Modules.Pharmacy.Services;

/// <summary>A filled row: the person as the entry screen would send them, and the cells that could not be read.</summary>
/// <param name="Number">The row as Excel numbers it.</param>
internal sealed record CampFileRow(int Number, SaveCampVisitorRequest Person, IReadOnlyList<CampFileProblem> Problems);

/// <summary>
/// The Excel format that a camp's people are entered in away from HC360, and uploaded from: <see cref="Format"/> makes the empty
/// file for one camp, <see cref="Read"/> reads the filled one. Columns are found by their headings, in any order. The file names
/// its camp, so one filled for another camp is refused.
/// </summary>
internal static partial class CampVisitorFile
{
    public const string ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    public const long MaxBytes = 5 * 1024 * 1024;

    /// <summary>The most people in one file: more than any camp has seen, and few enough to save in one go.</summary>
    public const int MaxPeople = 2_000;

    internal const string NameColumn = "Name";
    internal const string AgeColumn = "Age (years)";
    internal const string MonthsColumn = "Months (for a small child)";
    internal const string PhoneColumn = "Phone number (or None)";
    internal const string AlternateColumn = "Alternate number";
    internal const string AadhaarColumn = "Aadhaar number (optional)";
    internal const string AgreedColumn = "Agreed to give Aadhaar (Yes or No)";
    internal const string ContactColumn = "May we call later (Yes or No)";
    internal const string TemperatureColumn = "Temperature (°F)";
    internal const string PulseColumn = "Pulse (a minute)";
    internal const string BreathingColumn = "Breathing rate (a minute)";
    internal const string PressureColumn = "Blood pressure (like 120/80)";
    internal const string SpO2Column = "SpO2 (%)";
    internal const string HeightColumn = "Height (cm)";
    internal const string WeightColumn = "Weight (kg)";
    internal const string GlucoseColumn = "Blood glucose (mg/dL)";
    internal const string TimingColumn = "Glucose taken (Random, Fasting or After food)";

    private const string PeopleSheet = "Camp visitors";
    private const string HelpSheet = "How to fill";
    private const string CampNumberLabel = "Camp number";
    private const long MaxUnzippedBytes = 60 * 1024 * 1024;

    private static readonly Column[] Columns =
    [
        new(NameColumn, 28, Text: true, Required: true, "The person's full name.", "Selvi M."),
        new(AgeColumn, 9, Text: false, Required: true, "Completed years. 0 for a baby.", "38"),
        new(MonthsColumn, 13, Text: false, Required: false, "Months beyond the years, 0 to 11. Leave it empty for others.", ""),
        new(PhoneColumn, 18, Text: true, Required: true, "Ten digits. Write None for a person who has no phone.", "98000 02290"),
        new(AlternateColumn, 18, Text: true, Required: false, "Another number to reach the person, such as a relative's.", "98000 06620"),
        new(AadhaarColumn, 20, Text: true, Required: false, "All 12 digits, only when the person chooses to give it.", ""),
        new(AgreedColumn, 18, Text: true, Required: false, "Yes when the person agreed to give the Aadhaar number. A number without a Yes is not saved.", ""),
        new(ContactColumn, 16, Text: true, Required: true, "Yes only when the person agreed that the hospital may call them. The CRM gets nobody else.", "Yes"),
        new(TemperatureColumn, 14, Text: false, Required: false, "In Fahrenheit, like 98.6.", "98.6"),
        new(PulseColumn, 10, Text: false, Required: false, "Beats a minute.", "76"),
        new(BreathingColumn, 14, Text: false, Required: false, "Breaths a minute.", "16"),
        new(PressureColumn, 16, Text: true, Required: false, "Both numbers with a stroke between them.", "118/76"),
        new(SpO2Column, 9, Text: false, Required: false, "Oxygen saturation, 30 to 100.", "98"),
        new(HeightColumn, 10, Text: false, Required: false, "In centimetres.", "158"),
        new(WeightColumn, 10, Text: false, Required: false, "In kilograms.", "61.5"),
        new(GlucoseColumn, 14, Text: false, Required: false, "In mg/dL.", "104"),
        new(TimingColumn, 20, Text: true, Required: false, "When the blood glucose was taken. Empty means Random.", "Random"),
    ];

    private static readonly XlsxRefusals Refusals = new(
        "The file is too large to read. Use the format downloaded here, without pictures or other sheets.",
        "The file has more than 2,000 rows. Split it into two files.",
        "The file could not be read. Open it in Excel, take off any password, save it as an Excel workbook (.xlsx) and choose it again.");

    /// <summary>The empty file for one camp: the sheet to fill, then one that says what goes in each column with a made-up example.</summary>
    public static byte[] Format(MedicalCamp camp)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Part(zip, "[Content_Types].xml", ContentTypes);
            Part(zip, "_rels/.rels", Relationships);
            Part(zip, "xl/workbook.xml", Workbook);
            Part(zip, "xl/_rels/workbook.xml.rels", WorkbookRelationships);
            Part(zip, "xl/styles.xml", Styles);
            Part(zip, "xl/worksheets/sheet1.xml", PeopleXml());
            Part(zip, "xl/worksheets/sheet2.xml", HelpXml(camp));
        }

        return stream.ToArray();
    }

    /// <summary>The filled rows, or why the file is not this camp's format. Empty rows are left out.</summary>
    public static Result<IReadOnlyList<CampFileRow>> Read(byte[] content, MedicalCamp camp)
    {
        if (content is not [(byte)'P', (byte)'K', 3, 4, ..])
        {
            return Refused(content is [0xD0, 0xCF, 0x11, 0xE0, ..]
                ? "This is an older Excel file (.xls) or has a password. Open it in Excel, take off any password, save it as an Excel workbook (.xlsx) and choose it again."
                : "This is not an Excel file. Download the format here, fill it in and choose that file.");
        }

        // Room for the headings.
        var sheets = XlsxSheets.Read(content, MaxUnzippedBytes, MaxPeople + 1, Refusals);
        if (sheets.IsFailure)
        {
            return sheets.Error!;
        }

        if (sheets.Value.Select(CampNumberOf).FirstOrDefault(n => n is not null) is { } number && !string.Equals(number, camp.Number, StringComparison.OrdinalIgnoreCase))
        {
            return Refused($"This file was made for camp {number}, not {camp.Number}. Choose that camp above, or download the format for this one.");
        }

        foreach (var sheet in sheets.Value)
        {
            if (FindHeadings(sheet) is not { } found)
            {
                continue;
            }

            var missing = Columns.Where(c => c.Required && !found.Places.ContainsKey(c.Heading)).Select(c => c.Heading).ToList();
            if (missing.Count > 0)
            {
                return Refused($"The file has no column {string.Join(", ", missing)}. Download the format again and copy the people into it.");
            }

            var rows = sheet.Rows.Select((cells, i) => (Cells: cells, Number: i + 1)).Skip(found.Row + 1)
                .Where(r => found.Places.Values.Any(p => Cell(r.Cells, p).Length > 0))
                .Select(r => ReadRow(r.Number, r.Cells, found.Places)).ToList();
            return rows.Count switch
            {
                0 => Refused($"The file has nobody in it. Write one person in each row of the sheet {PeopleSheet}, save the file and choose it again."),
                > MaxPeople => Refused(Refusals.TooManyRows),
                _ => Result<IReadOnlyList<CampFileRow>>.Ok(rows),
            };
        }

        return Refused("This is not the camp visitors format. Download it here, fill it in and choose that file.");
    }

    /// <summary>The heading a field of the entry screen is filled from, to say which cell to correct.</summary>
    public static string ColumnOf(string property) => property switch
    {
        nameof(SaveCampVisitorRequest.Name) => NameColumn,
        nameof(SaveCampVisitorRequest.AgeYears) => AgeColumn,
        nameof(SaveCampVisitorRequest.AgeMonths) => MonthsColumn,
        nameof(SaveCampVisitorRequest.Phone) => PhoneColumn,
        nameof(SaveCampVisitorRequest.AlternatePhone) => AlternateColumn,
        nameof(SaveCampVisitorRequest.AadhaarNumber) => AadhaarColumn,
        nameof(SaveCampVisitorRequest.AadhaarConsent) => AgreedColumn,
        nameof(SaveCampVisitorRequest.Pulse) => PulseColumn,
        nameof(SaveCampVisitorRequest.RespiratoryRate) => BreathingColumn,
        nameof(SaveCampVisitorRequest.SystolicBp) or nameof(SaveCampVisitorRequest.DiastolicBp) => PressureColumn,
        nameof(SaveCampVisitorRequest.SpO2) => SpO2Column,
        nameof(SaveCampVisitorRequest.HeightCm) => HeightColumn,
        nameof(SaveCampVisitorRequest.WeightKg) => WeightColumn,
        nameof(SaveCampVisitorRequest.BloodGlucose) => GlucoseColumn,
        nameof(SaveCampVisitorRequest.Temperature) => TemperatureColumn,
        _ => property,
    };

    private static CampFileRow ReadRow(int number, string[] cells, Dictionary<string, int> places)
    {
        var problems = new List<CampFileProblem>();
        var phone = Text(PhoneColumn);
        var noPhone = phone is not null && phone.ToUpperInvariant() is "NONE" or "NO" or "NIL" or "NO PHONE" or "NA" or "N/A" or "-";
        if (phone is null)
        {
            Problem(PhoneColumn, "Write the phone number, or None.");
        }

        var aadhaar = Text(AadhaarColumn);
        var agreed = YesNo(AgreedColumn, needed: false);
        if (aadhaar is not null && agreed != true)
        {
            Problem(AgreedColumn, "Write Yes when the person agreed to give the Aadhaar number, or take the number out.");
        }

        var (systolic, diastolic) = Pressure();
        var person = new SaveCampVisitorRequest(
            Text(NameColumn) ?? string.Empty,
            Whole(AgeColumn), Whole(MonthsColumn), noPhone ? null : phone, noPhone,
            Number(TemperatureColumn), TemperatureUnit.Fahrenheit,
            Whole(PulseColumn), Whole(BreathingColumn), systolic, diastolic, Whole(SpO2Column),
            Number(HeightColumn), Number(WeightColumn), Number(GlucoseColumn), Timing(),
            Text(AlternateColumn), aadhaar, MayContact: YesNo(ContactColumn, needed: true) == true, AadhaarConsent: agreed == true);
        return new CampFileRow(number, person, problems);

        void Problem(string column, string message) => problems.Add(new CampFileProblem(number, column, message));

        string? Text(string heading) => places.TryGetValue(heading, out var place) && Cell(cells, place) is { Length: > 0 } text ? text : null;

        decimal? Number(string heading)
        {
            if (Text(heading) is not { } text)
            {
                return null;
            }

            if (decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value))
            {
                return value;
            }

            Problem(heading, "Write a number only, without words or units.");
            return null;
        }

        int? Whole(string heading)
        {
            if (Text(heading) is not { } text)
            {
                return null;
            }

            if (decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) && value == Math.Truncate(value) && value <= 10_000)
            {
                return (int)value;
            }

            Problem(heading, "Write a whole number only, without words or units.");
            return null;
        }

        (int?, int?) Pressure()
        {
            if (Text(PressureColumn) is not { } text)
            {
                return (null, null);
            }

            if (PressurePattern().Match(text) is { Success: true } match)
            {
                return (int.Parse(match.Groups[1].ValueSpan, CultureInfo.InvariantCulture), int.Parse(match.Groups[2].ValueSpan, CultureInfo.InvariantCulture));
            }

            Problem(PressureColumn, "Write both numbers with a stroke between them, like 120/80.");
            return (null, null);
        }

        bool? YesNo(string heading, bool needed)
        {
            switch (Text(heading)?.ToUpperInvariant())
            {
                case "YES" or "Y":
                    return true;
                case "NO" or "N":
                    return false;
                case null when !needed:
                    return null;
                default:
                    // Beside an Aadhaar number, anything but a Yes is told what to do about the number.
                    if (needed || aadhaar is null)
                    {
                        Problem(heading, "Write Yes or No.");
                    }

                    return null;
            }
        }

        GlucoseTiming Timing()
        {
            switch (Text(TimingColumn)?.ToUpperInvariant())
            {
                case null or "RANDOM":
                    return GlucoseTiming.Random;
                case "FASTING":
                    return GlucoseTiming.Fasting;
                case "AFTER FOOD" or "POST PRANDIAL" or "POSTPRANDIAL":
                    return GlucoseTiming.PostPrandial;
                default:
                    Problem(TimingColumn, "Write Random, Fasting or After food.");
                    return GlucoseTiming.Random;
            }
        }
    }

    /// <summary>The row of headings and where each column stands: near the top, wherever someone moved the columns to.</summary>
    private static (int Row, Dictionary<string, int> Places)? FindHeadings(ReportSheet sheet)
    {
        for (var r = 0; r < Math.Min(sheet.Rows.Count, 10); r++)
        {
            var places = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var c = 0; c < sheet.Rows[r].Length; c++)
            {
                var key = Key(sheet.Rows[r][c]);
                if (key.Length > 0 && Columns.FirstOrDefault(x => Key(x.Heading) == key) is { } column)
                {
                    places.TryAdd(column.Heading, c);
                }
            }

            // The page of instructions names every column too, one below the other.
            if (places.ContainsKey(NameColumn) && places.Count >= 3)
            {
                return (r, places);
            }
        }

        return null;
    }

    private static string? CampNumberOf(ReportSheet sheet) => sheet.Rows.Take(10)
        .FirstOrDefault(r => string.Equals(Cell(r, 0), CampNumberLabel, StringComparison.OrdinalIgnoreCase)) is { } row && Cell(row, 1) is { Length: > 0 } number
        ? number
        : null;

    /// <summary>A heading's words before its bracket, so a changed hint or a missing * does not matter.</summary>
    private static string Key(string heading) => new([.. heading.Split('(')[0].Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant)]);

    private static string Cell(string[] cells, int place) => place < cells.Length ? cells[place].Trim() : string.Empty;

    private static string Title(Column column) => column.Required ? column.Heading + " *" : column.Heading;

    private static Error Refused(string message) => Error.Field("file", message);

    [GeneratedRegex(@"^(\d{1,3})\s*[/\\-]\s*(\d{1,3})$", RegexOptions.CultureInvariant)]
    private static partial Regex PressurePattern();

    /// <param name="Text">Kept as typed, not as a number.</param>
    private sealed record Column(string Heading, double Width, bool Text, bool Required, string Help, string Example);
}
