using HyFib.HealthCare360.Platform.Persistence;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// Without data checksums PostgreSQL reads a page the disk damaged as good, and the damage goes into every backup and to
/// the standby. System health says so, as PostgreSQL reports the setting.
/// </summary>
public sealed class DatabaseChecksumWarningTests
{
    [Fact]
    public void Checksums_off_warn_with_what_to_do()
    {
        var warning = DatabaseChecksumWarnings.Warning("off").ShouldNotBeNull();

        warning.Code.ShouldBe(DatabaseChecksumWarnings.Code);
        warning.Severity.ShouldBe("warning");
        warning.Message.ShouldContain("goes into every backup and to the standby");
        warning.Message.ShouldContain("pg_checksums --enable");
        warning.Server.ShouldBeNull("it is the database's, not one machine's");
    }

    [Theory]
    [InlineData("on")]
    [InlineData("ON")]
    [InlineData(null)]
    [InlineData("")]
    public void Checksums_on_or_not_known_say_nothing(string? setting) =>
        DatabaseChecksumWarnings.Warning(setting).ShouldBeNull();
}
