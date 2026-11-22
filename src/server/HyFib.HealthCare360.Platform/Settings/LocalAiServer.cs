using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HyFib.HealthCare360.Platform.Settings;

/// <summary>
/// What may be called a model inside the hospital (<c>ai.openai</c> <c>local: true</c>): the one flag that lifts every
/// protection on text sent to an AI service (the processing agreement, the open patient, the restricted and
/// confidential patients). It is a declaration, so the server checks it against the address: a server counts as local
/// only when the host of its base URL is
/// <list type="bullet">
/// <item>an IP address on this computer or a private network: <c>127.0.0.0/8</c>, <c>::1</c>, <c>10.0.0.0/8</c>,
/// <c>172.16.0.0/12</c>, <c>192.168.0.0/16</c> or <c>fc00::/7</c>, or</item>
/// <item>a name with no dot (<c>localhost</c>, <c>llm</c>) or ending in <c>.local</c>, <c>.lan</c> or <c>.internal</c>.</item>
/// </list>
/// Any other host (Azure OpenAI, api.openai.com, a public name) is a cloud service, however it is declared. The settings
/// screen refuses <c>local: true</c> for one (<see cref="Problem"/>), and the AI module treats one saved before as cloud.
/// </summary>
public static partial class LocalAiServer
{
    public const string SettingKey = "ai.openai";

    /// <summary>Whether <paramref name="baseUrl"/> is the address of a server on this computer or the hospital's own network.</summary>
    public static bool IsLocalAddress(string? baseUrl)
    {
        if (string.IsNullOrWhiteSpace(baseUrl) || !Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out var uri) || uri.Host.Length == 0)
        {
            return false;
        }

        if (uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6)
        {
            return IPAddress.TryParse(uri.DnsSafeHost, out var address) && IsPrivate(address);
        }

        var host = uri.DnsSafeHost.TrimEnd('.');
        return host.Length > 0
            && (!host.Contains('.', StringComparison.Ordinal)
                || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
                || host.EndsWith(".lan", StringComparison.OrdinalIgnoreCase)
                || host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Why <paramref name="value"/> cannot be saved as <paramref name="key"/>, or null (and for any other key): the server
    /// is declared local (<c>local: true</c>) but its address is not one inside the hospital, or it names no model.
    /// </summary>
    public static string? Problem(string key, JsonNode? value)
    {
        if (key != SettingKey || value is not JsonObject server || !DeclaredLocal(Property(server, "local")))
        {
            return null;
        }

        var address = Property(server, "baseUrl") is JsonValue v && v.TryGetValue<string>(out var text) ? text : null;
        if (!IsLocalAddress(address))
        {
            return "A server is local only on the hospital's own network: its address must be an IP address on this computer or a private network (127.x.x.x, 10.x.x.x, 172.16-31.x.x, 192.168.x.x, ::1 or fc00::/7), or a name with no dot or ending in .local, .lan or .internal. Turn local off for a cloud service such as Azure OpenAI.";
        }

        // Declared local, the server takes what a cloud service may not have; without a model name the AI module can use
        // (IsModelName, the rule it reads the setting by) it could take nothing, and the requests it should take would be
        // refused instead.
        return Property(server, "model") is JsonValue m && m.TryGetValue<string>(out var model) && IsModelName(model)
            ? null
            : "A local model needs its model name, as the server lists it (its /v1/models list): letters, digits and . _ : / -, up to 128. Without one it cannot take the text a cloud service may not have.";
    }

    /// <summary>
    /// Whether <paramref name="model"/> is a model name as an OpenAI-compatible server lists it: letters (capitals too),
    /// digits and <c>.</c> <c>_</c> <c>:</c> (a tag) <c>/</c> (an organisation) <c>-</c>, up to 128, starting with a letter or
    /// digit. The AI module reads <c>ai.openai.model</c> by the same rule.
    /// </summary>
    public static bool IsModelName(string? model) => model is not null && ModelPattern().IsMatch(model.Trim());

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._:/-]{0,127}$")]
    private static partial Regex ModelPattern();

    /// <summary>The setting is read without regard to the case of a property's name, so it is judged the same way.</summary>
    private static JsonNode? Property(JsonObject server, string name) =>
        server.FirstOrDefault(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase)).Value;

    private static bool DeclaredLocal(JsonNode? local) => local is JsonValue v
        && (v.TryGetValue<bool>(out var on) ? on : v.TryGetValue<string>(out var text) && bool.TryParse(text, out var parsed) && parsed);

    private static bool IsPrivate(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        var bytes = address.GetAddressBytes();
        return address.AddressFamily switch
        {
            AddressFamily.InterNetwork => bytes[0] is 127 or 10 || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31) || (bytes[0] == 192 && bytes[1] == 168),
            AddressFamily.InterNetworkV6 => IPAddress.IsLoopback(address) || (bytes[0] & 0xFE) == 0xFC,
            _ => false,
        };
    }
}
