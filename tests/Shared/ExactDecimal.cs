using System.Globalization;

namespace HyFib.HealthCare360.Tests;

/// <summary>
/// The decimal a test means when it writes a number as a double literal (an attribute argument cannot be a decimal).
/// A cast is not it: from .NET 11 a double turns into the decimal of its exact binary value (101.3 is
/// 101.29999999999999715782905696), where .NET 10 rounded to 15 significant digits. The double's shortest round-trip
/// text is the literal as written, and that, parsed, is the same decimal on every runtime.
/// </summary>
internal static class ExactDecimal
{
    public static decimal From(double literal) =>
        decimal.Parse(literal.ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture);

    public static decimal? From(double? literal) => literal is { } value ? From(value) : null;
}
