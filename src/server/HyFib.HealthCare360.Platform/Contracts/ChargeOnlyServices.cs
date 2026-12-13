namespace HyFib.HealthCare360.Platform.Contracts;

/// <summary>
/// Services a department charges by itself as it gives them, which a clinician does not order: the dialysis unit charges a
/// new dialyzer at its first use, for example. An EMR order for one would reach no department and never be closed, so the
/// EMR refuses it and leaves it out of its service search. Each module that charges such services registers one.
/// </summary>
public interface IChargeOnlyServices
{
    /// <summary>The codes of the services this module charges by itself, each with why it is not ordered, in words for the clinician.</summary>
    IReadOnlyDictionary<string, string> Codes { get; }
}

/// <summary>Every module's <see cref="IChargeOnlyServices"/>, asked together by the EMR's orders and its service search.</summary>
public sealed class ChargeOnlyServices(IEnumerable<IChargeOnlyServices> sources)
{
    private readonly Dictionary<string, string> codes = sources
        .SelectMany(s => s.Codes)
        .GroupBy(c => c.Key, StringComparer.Ordinal)
        .ToDictionary(g => g.Key, g => g.First().Value, StringComparer.Ordinal);

    /// <summary>The codes no clinician orders, as the service catalogue holds them.</summary>
    public IReadOnlyCollection<string> Codes => codes.Keys;

    /// <summary>Why the service is not ordered (it is charged by the department that gives it), or null when it may be ordered.</summary>
    public string? WhyNotOrdered(string serviceCode) => codes.GetValueOrDefault(serviceCode);
}
