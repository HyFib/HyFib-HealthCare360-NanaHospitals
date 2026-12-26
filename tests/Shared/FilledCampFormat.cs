using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;

namespace HyFib.HealthCare360.Tests.Shared;

/// <summary>Fills the Excel format of a camp's visitors as Excel would save it, for the tests that read or upload one.</summary>
internal static class FilledCampFormat
{
    private const string People = "xl/worksheets/sheet1.xml";
    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    /// <summary>A row in the order of the format's columns; what is left out stays empty.</summary>
    public static object?[] Row(string? name, object? age, object? phone, string? call = "Yes", object? months = null, object? alternate = null, object? aadhaar = null,
        string? agreed = null, object? temperature = null, object? pulse = null, object? breathing = null, string? pressure = null, object? spO2 = null, object? height = null,
        object? weight = null, object? glucose = null, string? timing = null) =>
        [name, age, months, phone, alternate, aadhaar, agreed, call, temperature, pulse, breathing, pressure, spO2, height, weight, glucose, timing];

    /// <summary>The format with these rows under its headings: words as text cells, numbers as number cells.</summary>
    public static byte[] Fill(byte[] format, params object?[][] rows) => Change(format, sheet =>
    {
        var data = sheet.Root!.Element(Main + "sheetData")!;
        foreach (var (row, i) in rows.Select((r, i) => (r, i + 2)))
        {
            data.Add(new XElement(Main + "row", new XAttribute("r", i), row.Select((value, column) => Cell(value, column, i))));
        }
    });

    /// <summary>The format with a heading written differently, as someone tidying the file would leave it.</summary>
    public static byte[] Rename(byte[] format, string heading, string to) => Change(format, sheet =>
    {
        var text = sheet.Descendants(Main + "t").Single(t => t.Value == heading);
        text.Value = to;
    });

    private static byte[] Change(byte[] format, Action<XDocument> change)
    {
        using var stream = new MemoryStream();
        stream.Write(format);
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            XDocument sheet;
            using (var read = zip.GetEntry(People)!.Open())
            {
                sheet = XDocument.Load(read);
            }

            change(sheet);
            zip.GetEntry(People)!.Delete();
            using var write = zip.CreateEntry(People).Open();
            sheet.Save(write);
        }

        return stream.ToArray();
    }

    private static XElement? Cell(object? value, int column, int row)
    {
        var place = new XAttribute("r", string.Create(CultureInfo.InvariantCulture, $"{(char)('A' + column)}{row}"));
        return value switch
        {
            null => null,
            string text => new XElement(Main + "c", place, new XAttribute("t", "inlineStr"), new XElement(Main + "is", new XElement(Main + "t", text))),
            _ => new XElement(Main + "c", place, new XElement(Main + "v", Convert.ToString(value, CultureInfo.InvariantCulture))),
        };
    }
}
