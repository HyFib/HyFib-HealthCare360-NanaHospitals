using HyFib.HealthCare360.Modules.AI.Services;
using HyFib.HealthCare360.Modules.Patients;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Platform.Modules;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HyFib.HealthCare360.Modules.AI.Tests;

/// <summary>
/// What the AI module reads of the real <see cref="Patient"/> entity: every name and identifier to remove, and whether the
/// record is kept from every cloud model. The router's tests substitute the directory, so the mapping from the patient's
/// own flags is tested here, against the entity, and its query against the PostgreSQL provider (without a connection).
/// </summary>
public sealed class PatientDirectoryTests : IDisposable
{
    private static readonly Func<Patient, PatientDirectory.PatientFacts> Read = PatientDirectory.Facts.Compile();

    private readonly HospitalDbContext _db;

    public PatientDirectoryTests()
    {
        var options = new DbContextOptionsBuilder<HospitalDbContext>()
            .UseNpgsql("Host=localhost;Database=hc360_model_check")
            .UseSnakeCaseNamingConvention()
            .Options;
        _db = new HospitalDbContext(options, new ModuleCatalog([new PatientsModule()]));
    }

    public void Dispose() => _db.Dispose();

    private static Patient Registered(string first, string last, bool vip = false, SensitiveCategory categories = SensitiveCategory.None) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            Uhid = "NH26000" + Random.Shared.Next(100, 999),
            FirstName = first,
            LastName = last,
            FullName = $"{first} {last}",
            Phone = "+919876543210",
            GuardianName = "Raghavan Pillai",
            IsVip = vip,
            SensitiveCategories = categories,
        };

    private static AiPatient Described(params Patient[] chain) => PatientDirectory.Describe([.. chain.Select(Read)]).ShouldNotBeNull();

    [Fact]
    public void An_ordinary_patient_goes_to_the_cloud_with_every_name_and_number_on_file_to_remove()
    {
        var patient = Described(Registered("Meena", "Raghavan"));

        patient.Confidential.ShouldBeFalse();
        patient.Redaction.Names.ShouldBe(["Meena Raghavan", "Meena", "Raghavan", "Raghavan Pillai"], ignoreOrder: true);
        patient.Redaction.Identifiers.ShouldContain("+919876543210");
        patient.Redaction.Identifiers.ShouldContain("9876543210", "the number as it is spoken");
    }

    [Fact]
    public void A_vip_record_is_confidential()
    {
        Described(Registered("Meena", "Raghavan", vip: true)).Confidential.ShouldBeTrue();
    }

    [Theory]
    [InlineData(SensitiveCategory.Hiv)]
    [InlineData(SensitiveCategory.MentalHealth)]
    [InlineData(SensitiveCategory.Mtp)]
    [InlineData(SensitiveCategory.SexualViolence)]
    [InlineData(SensitiveCategory.Hiv | SensitiveCategory.Mtp)]
    public void A_record_in_any_sensitive_category_is_confidential(SensitiveCategory category)
    {
        Described(Registered("Meena", "Raghavan", categories: category)).Confidential.ShouldBeTrue();
    }

    [Fact]
    public void A_duplicate_merged_into_a_confidential_record_is_confidential_and_both_records_names_are_removed()
    {
        var kept = Registered("Meenakshi", "Raghavan", categories: SensitiveCategory.Hiv);
        var duplicate = Registered("Meena", "Raghavan");
        duplicate.MarkMergedInto(kept.Id);

        var patient = Described(duplicate, kept);

        patient.Confidential.ShouldBeTrue("an old link to the duplicate gets the protection of the record kept");
        patient.Redaction.Names.ShouldContain("Meenakshi Raghavan");
        patient.Redaction.Names.ShouldContain("Meena Raghavan");
        duplicate.IsActive.ShouldBeFalse();
    }

    [Fact]
    public void A_confidential_duplicate_keeps_its_own_protection_after_the_merge()
    {
        var kept = Registered("Meenakshi", "Raghavan");
        var duplicate = Registered("Meena", "Raghavan", vip: true);
        duplicate.MarkMergedInto(kept.Id);

        Described(duplicate, kept).Confidential.ShouldBeTrue();
    }

    [Fact]
    public void No_record_found_is_no_patient()
    {
        PatientDirectory.Describe([]).ShouldBeNull();
    }

    [Fact]
    public void The_lookup_reads_only_the_columns_it_needs_and_translates_to_postgresql()
    {
        var sql = _db.Set<Patient>().AsNoTracking().Where(p => p.Id == Guid.CreateVersion7()).Select(PatientDirectory.Facts).ToQueryString();

        sql.ShouldContain("merged_into_patient_id");
        sql.ShouldContain("is_vip");
        sql.ShouldContain("sensitive_categories");
        sql.ShouldNotContain("aadhaar", Case.Insensitive, "the lookup does not read the identity numbers it never sends");
    }
}
