using HyFib.HealthCare360.Modules.VirtualCare.Domain;

namespace HyFib.HealthCare360.Modules.VirtualCare.Tests;

/// <summary>
/// A guest joining a video consultation with the SMS link says who they are (TEL-03): the link works for whoever it
/// reaches, so the doctor sees each waiting person by the name they gave, to tell the patient from the neighbour her son
/// forwarded the link to.
/// </summary>
public sealed class TelehealthGuestNameTests
{
    [Theory]
    [InlineData("Lakshmi", "Lakshmi")]
    [InlineData("  Ravi   Kumar  ", "Ravi Kumar")]
    [InlineData("Ravi (her son)", "Ravi (her son)")]
    [InlineData("லட்சுமி", "லட்சுமி")]
    [InlineData("सुनीता", "सुनीता")]
    [InlineData("Jo", "Jo")]
    public void A_name_of_two_to_sixty_characters_is_kept_as_typed_without_extra_spaces(string typed, string kept)
    {
        TelehealthGuestName.Clean(typed).Value.ShouldBe(kept);
    }

    [Fact]
    public void Sixty_characters_is_the_most()
    {
        TelehealthGuestName.Clean(new string('a', TelehealthGuestName.MaxLength)).IsSuccess.ShouldBeTrue();
        TelehealthGuestName.Clean(new string('a', TelehealthGuestName.MaxLength + 1)).IsFailure.ShouldBeTrue();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("A")]
    [InlineData(" A ")]
    public void A_missing_or_one_letter_name_is_refused(string? typed)
    {
        var result = TelehealthGuestName.Clean(typed);

        result.IsFailure.ShouldBeTrue();
        result.Error!.Message.ShouldBe(TelehealthGuestName.Required);
        result.Error.Fields!.Keys.ShouldBe(["name"]);
    }

    [Theory]
    [InlineData("Asha\u0000")]
    [InlineData("As\u0007ha")]
    [InlineData("‮ahsa")]
    [InlineData("As​ha")]
    [InlineData("Asha⁦")]
    public void Control_and_invisible_formatting_characters_are_refused(string typed)
    {
        // A right-to-left override or a zero-width space can make one name look like another on the doctor's screen.
        TelehealthGuestName.Clean(typed).IsFailure.ShouldBeTrue();
    }

    [Theory]
    [InlineData("Asha\U000E0041\U000E0042")]
    [InlineData("\U000E0001Asha")]
    [InlineData("As\U000E007Fha")]
    [InlineData("As\U0001D173ha")]
    public void Invisible_formatting_characters_beyond_the_first_65536_are_refused_too(string typed)
    {
        // Tag characters and the musical formatting ones are each written as two UTF-16 halves, neither of which is a
        // formatting character by itself: the name is judged character by character, as the guest page judges it.
        TelehealthGuestName.Clean(typed).IsFailure.ShouldBeTrue();
    }

    [Fact]
    public void Letters_beyond_the_first_65536_are_kept()
    {
        TelehealthGuestName.Clean("𝐀𝐬𝐡𝐚 R").Value.ShouldBe("𝐀𝐬𝐡𝐚 R");
        TelehealthGuestName.Clean("𠮷田").Value.ShouldBe("𠮷田");
    }

    [Fact]
    public void Line_breaks_and_tabs_are_spaces()
    {
        TelehealthGuestName.Clean("Ravi\n\tKumar").Value.ShouldBe("Ravi Kumar");
    }

    [Fact]
    public void The_joiners_indian_scripts_use_are_kept()
    {
        // Malayalam chillu and Devanagari half forms are written with the zero-width joiner and non-joiner.
        TelehealthGuestName.Clean("ക്‍ഷമ").IsSuccess.ShouldBeTrue();
        TelehealthGuestName.Clean("क्‌ष").IsSuccess.ShouldBeTrue();
    }
}
