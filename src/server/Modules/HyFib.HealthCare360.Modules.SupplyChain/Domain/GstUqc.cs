namespace HyFib.HealthCare360.Modules.SupplyChain.Domain;

/// <summary>
/// The GST Unit Quantity Codes (the list the GST portal and the e-invoice schema accept for a quantity). A return, an
/// HSN summary and an e-invoice name the unit of each line by one of them; an item may carry its own
/// (<see cref="Item.Uqc"/>), otherwise the code its base unit stands for (<see cref="ForUnit"/>) is used.
/// </summary>
public static class GstUqc
{
    /// <summary>The code used when nothing says better: numbers.</summary>
    public const string Default = "NOS";

    /// <summary>Every code with its meaning, as notified for GSTR-1 table 12 and the e-invoice.</summary>
    public static IReadOnlyList<(string Code, string Name)> All { get; } =
    [
        ("BAG", "Bags"), ("BAL", "Bale"), ("BDL", "Bundles"), ("BKL", "Buckles"), ("BOU", "Billions of units"), ("BOX", "Box"),
        ("BTL", "Bottles"), ("BUN", "Bunches"), ("CAN", "Cans"), ("CBM", "Cubic meters"), ("CCM", "Cubic centimeters"),
        ("CMS", "Centimeters"), ("CTN", "Cartons"), ("DOZ", "Dozens"), ("DRM", "Drums"), ("GGK", "Great gross"),
        ("GMS", "Grammes"), ("GRS", "Gross"), ("GYD", "Gross yards"), ("KGS", "Kilograms"), ("KLR", "Kilolitre"),
        ("KME", "Kilometre"), ("LTR", "Litres"), ("MLT", "Millilitre"), ("MTR", "Meters"), ("MTS", "Metric tons"),
        ("NOS", "Numbers"), ("OTH", "Others"), ("PAC", "Packs"), ("PCS", "Pieces"), ("PRS", "Pairs"), ("QTL", "Quintal"),
        ("ROL", "Rolls"), ("SET", "Sets"), ("SQF", "Square feet"), ("SQM", "Square meters"), ("SQY", "Square yards"),
        ("TBS", "Tablets"), ("TGM", "Ten gross"), ("THD", "Thousands"), ("TON", "Tonnes"), ("TUB", "Tubes"),
        ("UGS", "US gallons"), ("UNT", "Units"), ("YDS", "Yards"),
    ];

    private static readonly HashSet<string> Codes = new(All.Select(c => c.Code), StringComparer.Ordinal);

    /// <summary>What an item's base unit, as the item master spells it, stands for: a unit already a code stands for itself.</summary>
    private static readonly Dictionary<string, string> UnitMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["TAB"] = "TBS",
        ["TABLET"] = "TBS",
        ["TABLETS"] = "TBS",
        ["TBS"] = "TBS",
        ["ML"] = "MLT",
        ["MLT"] = "MLT",
        ["MILLILITRE"] = "MLT",
        ["MILLILITER"] = "MLT",
        ["L"] = "LTR",
        ["LTR"] = "LTR",
        ["LITRE"] = "LTR",
        ["LITER"] = "LTR",
        ["GM"] = "GMS",
        ["G"] = "GMS",
        ["GMS"] = "GMS",
        ["GRAM"] = "GMS",
        ["GRAMME"] = "GMS",
        ["KG"] = "KGS",
        ["KGS"] = "KGS",
        ["KILOGRAM"] = "KGS",
        ["BTL"] = "BTL",
        ["BOTTLE"] = "BTL",
        ["BOX"] = "BOX",
        ["CTN"] = "CTN",
        ["CARTON"] = "CTN",
        ["PKT"] = "PAC",
        ["PACK"] = "PAC",
        ["PAC"] = "PAC",
        ["PACKET"] = "PAC",
        ["TUBE"] = "TUB",
        ["TUB"] = "TUB",
        ["CAN"] = "CAN",
        ["ROLL"] = "ROL",
        ["ROL"] = "ROL",
        ["SET"] = "SET",
        ["PAIR"] = "PRS",
        ["PRS"] = "PRS",
        ["MTR"] = "MTR",
        ["M"] = "MTR",
        ["METER"] = "MTR",
        ["METRE"] = "MTR",
        ["PCS"] = "PCS",
        ["PC"] = "PCS",
        ["PIECE"] = "PCS",
        ["PIECES"] = "PCS",
        ["UNT"] = "UNT",
        ["UNIT"] = "UNT",
        ["UNITS"] = "UNT",
        ["IU"] = "UNT",
        ["BAG"] = "BAG",
        ["DOZ"] = "DOZ",
        ["DRUM"] = "DRM",
    };

    public static bool IsValid(string? code) => code is not null && Codes.Contains(code);

    /// <summary>The code a base unit stands for; numbers (NOS) for a unit with no code of its own (vial, ampoule, strip, capsule, inhaler).</summary>
    public static string ForUnit(string? baseUnit) =>
        baseUnit is { Length: > 0 } && UnitMap.TryGetValue(baseUnit.Trim(), out var code) ? code : Default;

    /// <summary>The item's own code when it has one, else the one its base unit stands for.</summary>
    public static string Resolve(string? itemUqc, string? baseUnit) => IsValid(itemUqc) ? itemUqc! : ForUnit(baseUnit);
}
