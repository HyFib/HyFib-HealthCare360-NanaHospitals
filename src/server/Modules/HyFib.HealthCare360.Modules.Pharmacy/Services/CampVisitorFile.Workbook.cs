using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;

namespace HyFib.HealthCare360.Modules.Pharmacy.Services;

/// <summary>
/// The parts of the empty workbook. Written out here: it is two small sheets, and the library the reports use brings a
/// namespace that hides the Platform's DocumentFormat from the whole module.
/// </summary>
internal static partial class CampVisitorFile
{
    // The cell formats of Styles, by their place in it.
    private const int NeededHeading = 1;
    private const int OtherHeading = 2;
    private const int AsTyped = 3;
    private const int Bold = 4;
    private const int Large = 5;
    private const int Wrapped = 6;

    private const string ContentTypes = """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/><Override PartName="/xl/worksheets/sheet2.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/></Types>
        """;

    private const string Relationships = """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>
        """;

    private const string Workbook = $"""
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="{PeopleSheet}" sheetId="1" r:id="rId1"/><sheet name="{HelpSheet}" sheetId="2" r:id="rId2"/></sheets><definedNames><definedName name="_xlnm.Print_Titles" localSheetId="0">'{PeopleSheet}'!$1:$1</definedName></definedNames></workbook>
        """;

    private const string WorkbookRelationships = """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/><Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet2.xml"/><Relationship Id="rId3" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/></Relationships>
        """;

    private const string Styles = """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><fonts count="3"><font><sz val="11"/><name val="Calibri"/></font><font><b/><sz val="11"/><name val="Calibri"/></font><font><b/><sz val="14"/><name val="Calibri"/></font></fonts><fills count="4"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill><fill><patternFill patternType="solid"><fgColor rgb="FFD6E4F5"/></patternFill></fill><fill><patternFill patternType="solid"><fgColor rgb="FFEEF2F7"/></patternFill></fill></fills><borders count="2"><border/><border><left/><right/><top/><bottom style="thin"/><diagonal/></border></borders><cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs><cellXfs count="7"><xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/><xf numFmtId="49" fontId="1" fillId="2" borderId="1" xfId="0" applyNumberFormat="1" applyFont="1" applyFill="1" applyBorder="1" applyAlignment="1"><alignment vertical="center" wrapText="1"/></xf><xf numFmtId="49" fontId="1" fillId="3" borderId="1" xfId="0" applyNumberFormat="1" applyFont="1" applyFill="1" applyBorder="1" applyAlignment="1"><alignment vertical="center" wrapText="1"/></xf><xf numFmtId="49" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1"/><xf numFmtId="0" fontId="1" fillId="0" borderId="0" xfId="0" applyFont="1"/><xf numFmtId="0" fontId="2" fillId="0" borderId="0" xfId="0" applyFont="1"/><xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0" applyAlignment="1"><alignment vertical="top" wrapText="1"/></xf></cellXfs><cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles></styleSheet>
        """;

    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    /// <summary>The headings, kept in view and on every printed page, over columns that keep a number as it is typed.</summary>
    private static string PeopleXml() => Xml(new XElement(Main + "worksheet",
        new XElement(Main + "sheetPr", new XElement(Main + "pageSetUpPr", new XAttribute("fitToPage", 1))),
        new XElement(Main + "sheetViews", new XElement(Main + "sheetView", new XAttribute("tabSelected", 1), new XAttribute("workbookViewId", 0),
            new XElement(Main + "pane", new XAttribute("ySplit", 1), new XAttribute("topLeftCell", "A2"), new XAttribute("activePane", "bottomLeft"),
                new XAttribute("state", "frozen")),
            new XElement(Main + "selection", new XAttribute("pane", "bottomLeft"), new XAttribute("activeCell", "A2"), new XAttribute("sqref", "A2")))),

        // Text where Excel would drop a leading 0, shorten 12 digits, or read 12/80 as a date.
        new XElement(Main + "cols", Columns.Select((c, i) => Width(i + 1, c.Width, c.Text ? AsTyped : 0))),
        new XElement(Main + "sheetData", Row(1, 46, [.. Columns.Select(c => (Title(c), c.Required ? NeededHeading : OtherHeading))])),
        new XElement(Main + "dataValidations", new XAttribute("count", 3), Choice(AgreedColumn, "Yes,No"), Choice(ContactColumn, "Yes,No"),
            Choice(TimingColumn, "Random,Fasting,After food")),
        new XElement(Main + "pageSetup", new XAttribute("orientation", "landscape"), new XAttribute("fitToHeight", 0))));

    private static string HelpXml(MedicalCamp camp)
    {
        var rows = new List<XElement> { Row(1, null, ("How to fill this file", Large)) };
        void Add(params (string Text, int Style)[] cells) => rows.Add(Row(rows.Count + 1, null, cells));

        Add((CampNumberLabel, Bold), (camp.Number, AsTyped));
        Add(("Camp", Bold), (camp.Name, AsTyped));
        Add(("Camp day", Bold), (camp.CampDate.ToString("d MMM yyyy", CultureInfo.InvariantCulture), AsTyped));
        Add(("Place", Bold), (camp.Place, AsTyped));
        Add();
        Add(($"1. Write one person in each row of the sheet {PeopleSheet}. Keep the headings as they are.", 0));
        Add(("2. Columns with a * are needed for everyone. Leave the others empty when there is nothing to write.", 0));
        Add(("3. This file is for this camp only. Download a new one for another camp.", 0));
        Add(("4. In HC360, open Record camp visitors, choose the camp, then choose this file. People the camp has already are not saved twice.", 0));
        Add(("5. The file holds people's health details. Keep it on a hospital computer and delete it once it is uploaded.", 0));
        Add();
        Add(("Column", OtherHeading), ("What to write", OtherHeading), ("Example", OtherHeading));
        foreach (var column in Columns)
        {
            Add((Title(column), Wrapped), (column.Help, Wrapped), (column.Example, AsTyped));
        }

        return Xml(new XElement(Main + "worksheet", new XElement(Main + "cols", Width(1, 46, 0), Width(2, 82, 0), Width(3, 18, 0)), new XElement(Main + "sheetData", rows)));
    }

    private static XElement Width(int column, double width, int style) => new(Main + "col",
        new XAttribute("min", column), new XAttribute("max", column), new XAttribute("width", width), new XAttribute("style", style), new XAttribute("customWidth", 1));

    private static XElement Row(int number, int? height, params (string Text, int Style)[] cells) => new(Main + "row",
        new XAttribute("r", number),
        height is null ? null : new[] { new XAttribute("ht", height), new XAttribute("customHeight", 1) },
        cells.Select((c, i) => new XElement(Main + "c", new XAttribute("r", $"{Letter(i)}{number}"), new XAttribute("s", c.Style), new XAttribute("t", "inlineStr"),
            new XElement(Main + "is", new XElement(Main + "t", c.Text)))));

    /// <summary>A list to pick from in every row that can be filled.</summary>
    private static XElement Choice(string heading, string choices)
    {
        var letter = Letter(Array.FindIndex(Columns, c => c.Heading == heading));
        return new XElement(Main + "dataValidation",
            new XAttribute("type", "list"), new XAttribute("allowBlank", 1), new XAttribute("showErrorMessage", 1),
            new XAttribute("errorTitle", "Choose from the list"), new XAttribute("error", $"Choose one of: {choices.Replace(",", ", ", StringComparison.Ordinal)}."),
            new XAttribute("sqref", $"{letter}2:{letter}{MaxPeople + 1}"),
            new XElement(Main + "formula1", $"\"{choices}\""));
    }

    /// <summary>The column's letter; the format has fewer than 26.</summary>
    private static char Letter(int column) => (char)('A' + column);

    private static string Xml(XElement root) => """<?xml version="1.0" encoding="UTF-8" standalone="yes"?>""" + "\n" + root.ToString(SaveOptions.DisableFormatting);

    private static void Part(ZipArchive zip, string path, string content)
    {
        using var writer = new StreamWriter(zip.CreateEntry(path).Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(content);
    }
}
