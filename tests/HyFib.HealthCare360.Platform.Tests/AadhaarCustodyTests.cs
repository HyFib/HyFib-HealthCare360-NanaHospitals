using HyFib.HealthCare360.Platform.Security;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// How an Aadhaar number is kept, looked for and shown, wherever one is given. Every number here is made up: the check digit
/// fits, and none belongs to anybody the hospital knows.
/// </summary>
public sealed class AadhaarCustodyTests
{
    [Theory]
    [InlineData("2345 6789 0124", "234567890124")]
    [InlineData("2345-6789-0124", "234567890124")]
    [InlineData("999941057058", "999941057058")]
    [InlineData("2345 6789 0123", null)] // Wrong check digit.
    [InlineData("0124", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Only_a_whole_valid_number_is_taken(string? typed, string? digits) => AadhaarCustody.Digits(typed).ShouldBe(digits);

    [Theory]
    [InlineData("2345 6789 0124", "XXXX XXXX 0124")]
    [InlineData("234567890124", "XXXX XXXX 0124")]
    [InlineData("234567890123", "XXXX XXXX 0123")] // Mistyped by a digit: still somebody's number, nearly whole.
    [InlineData("919876543210", "919876543210")] // A mobile number with its country code.
    [InlineData("9876543210", "9876543210")]
    [InlineData("NH26000101", "NH26000101")]
    [InlineData("0124", "0124")]
    [InlineData("Ravi Kumar", "Ravi Kumar")]
    [InlineData(null, null)]
    public void A_number_typed_in_a_search_box_is_recorded_masked_and_any_other_search_as_typed(string? term, string? recorded) =>
        AadhaarCustody.AuditedTerm(term).ShouldBe(recorded);

    [Fact]
    public void A_number_is_kept_encrypted_with_its_last_four_digits_and_found_however_it_is_typed()
    {
        var protector = new FakeProtector();

        var kept = protector.KeepAadhaar("234567890124");

        (kept.Cipher, kept.Last4, kept.Index).ShouldBe(("protected:234567890124", "0124", "fixed:234567890124"));
        protector.AadhaarIndexOf("2345 6789 0124").ShouldBe(kept.Index);
        protector.AadhaarIndexOf("0124").ShouldBeNull("the last four digits find nobody");
        Should.Throw<ArgumentException>(() => protector.KeepAadhaar("234567890123"));
    }

    [Theory]
    [InlineData("Tracing the patient for a legal notice", true)]
    [InlineData("Legal", false)]
    [InlineData("", false)]
    public void Opening_a_number_takes_a_reason(string reason, bool valid) =>
        new OpenAadhaarRequestValidator().Validate(new OpenAadhaarRequest(reason)).IsValid.ShouldBe(valid);

    /// <summary>Shows what is encrypted and what is indexed; the encryption itself is <see cref="KeyRotationTests"/>'s.</summary>
    private sealed class FakeProtector : IFieldProtector
    {
        public string Protect(string plaintext) => "protected:" + plaintext;

        public string? Unprotect(string? protectedValue) => protectedValue?["protected:".Length..];

        public string FixedBlindIndex(string normalizedValue) => "fixed:" + normalizedValue;

        public string BlindIndex(string normalizedValue) => throw new NotSupportedException("An Aadhaar index stays on the original key.");

        public IReadOnlyList<string> BlindIndexes(string normalizedValue) => throw new NotSupportedException();

        public byte[] ProtectBytes(ReadOnlySpan<byte> plaintext, string purpose) => throw new NotSupportedException();

        public byte[] UnprotectBytes(ReadOnlySpan<byte> protectedData, string purpose) => throw new NotSupportedException();

        public byte[] DeriveKey(string purpose) => throw new NotSupportedException();
    }
}
