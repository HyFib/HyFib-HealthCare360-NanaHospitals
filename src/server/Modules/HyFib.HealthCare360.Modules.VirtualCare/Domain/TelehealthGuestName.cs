using System.Globalization;
using System.Text;

namespace HyFib.HealthCare360.Modules.VirtualCare.Domain;

/// <summary>
/// The name a guest gives when joining a video consultation with the SMS/WhatsApp link (TEL-03). The link works for
/// whoever it reaches, so the hospital cannot tell who opened it: the guest page asks the person joining for their own
/// name (never filled in with the patient's), and the doctor sees each waiting person by it, with the time they joined,
/// to admit or decline. It is what the person typed, not a check of who they are.
/// <para>
/// Spaces at either end go and runs of spaces become one; 2 to 60 characters remain. Control characters, and the
/// invisible formatting characters that can make a name look like another one on the doctor's screen (right-to-left
/// overrides, zero-width spaces), are refused; the zero-width joiner and non-joiner that Indian scripts use are kept.
/// Each character is judged whole (as a Unicode scalar, <see cref="Rune"/>), as the guest page's rule judges code
/// points, so a formatting character beyond the first 65 536 (the tag characters, the musical formatting ones), written
/// as two UTF-16 halves neither of which is a formatting character itself, is refused too.
/// </para>
/// </summary>
public static class TelehealthGuestName
{
    public const int MinLength = 2;
    public const int MaxLength = 60;

    /// <summary>The refusal of a missing or unusable name; the portal recognises "your name".</summary>
    public const string Required = "Please enter your name (2 to 60 characters), so the doctor knows who is joining.";

    public static Result<string> Clean(string? name)
    {
        var clean = string.Join(' ', (name ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return clean.Length is < MinLength or > MaxLength || !clean.EnumerateRunes().All(IsAllowed)
            ? Error.Field("name", Required)
            : clean;
    }

    private static bool IsAllowed(Rune r) =>
        !Rune.IsControl(r) && (Rune.GetUnicodeCategory(r) != UnicodeCategory.Format || r.Value is 0x200C or 0x200D);
}
