using HyFib.HealthCare360.Modules.HR;
using HyFib.HealthCare360.Modules.Inpatient;
using HyFib.HealthCare360.Modules.Patients;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Canteen;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Cssd;
using HyFib.HealthCare360.Platform.Modules;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace HyFib.HealthCare360.Modules.SupportServices.Tests;

/// <summary>Builds the EF Core model with the modules SupportServices depends on, so mapping errors surface before migrations.</summary>
public sealed class SupportServicesModelTests
{
    private static readonly Lazy<IModel> Model = new(() =>
    {
        var options = new DbContextOptionsBuilder<HospitalDbContext>()
            .UseNpgsql("Host=localhost;Database=model_only")
            .UseSnakeCaseNamingConvention()
            .Options;
        using var db = new HospitalDbContext(options, new ModuleCatalog([new PatientsModule(), new InpatientModule(), new HRModule(), new SupportServicesModule()]));
        return db.GetService<IDesignTimeModel>().Model;
    });

    [Theory]
    [InlineData(typeof(MenuItem), "menu_items")]
    [InlineData(typeof(CanteenSaleLine), "canteen_sale_lines")]
    public void Hsn_sac_codes_are_optional_columns_of_up_to_8_digits(Type entity, string table)
    {
        var entityType = Model.Value.FindEntityType(entity)!;
        var hsnSac = entityType.FindProperty(nameof(MenuItem.HsnSac))!;

        entityType.GetSchema().ShouldBe("supportservices");
        entityType.GetTableName().ShouldBe(table);
        hsnSac.GetColumnName().ShouldBe("hsn_sac");
        hsnSac.GetMaxLength().ShouldBe(8);
        hsnSac.IsNullable.ShouldBeTrue();
    }

    /// <summary>
    /// The database computes each load's sterilizer key from its typed name, for the loads saved before the key came in too,
    /// and indexes it with the start time for the look-back and the out-of-use check; what the biological monitoring adds to
    /// a load, a pack and a set takes nothing away from a row the previous release writes (a load made before it carries no
    /// answer to whether it had a BI: null); and the BIs still to be read are indexed for the overdue-BI job.
    /// </summary>
    [Fact]
    public void A_loads_sterilizer_key_is_computed_by_the_database_and_indexed_for_the_look_back()
    {
        var load = Model.Value.FindEntityType(typeof(SterilizationLoad))!;
        var key = load.FindProperty(nameof(SterilizationLoad.SterilizerKey))!;

        key.GetColumnName().ShouldBe("sterilizer_key");
        key.GetComputedColumnSql().ShouldBe(SterilizerKeys.Sql);
        key.GetIsStored().ShouldBe(true);
        load.GetIndexes().ShouldContain(i => i.Properties.Select(p => p.Name).SequenceEqual(new[] { "FacilityId", "SterilizerKey", "StartedAt" }));
        load.GetIndexes().ShouldContain(i => i.Properties.Single().Name == nameof(SterilizationLoad.RecalledByLoadId));

        string[] optional =
        [
            nameof(SterilizationLoad.Class5Integrator), nameof(SterilizationLoad.EarlyRelease), nameof(SterilizationLoad.EarlyReleaseReason),
            nameof(SterilizationLoad.RecalledByLoadId), nameof(SterilizationLoad.RequalificationPasses), nameof(SterilizationLoad.RequalifiedAt),
            nameof(SterilizationLoad.BiOverdueAlertedAt), nameof(SterilizationLoad.CarriesBiologicalIndicator),
        ];
        optional.ShouldAllBe(name => load.FindProperty(name)!.IsNullable);
        load.FindProperty(nameof(SterilizationLoad.EarlyReleaseReason))!.GetMaxLength().ShouldBe(1000);
        load.FindProperty(nameof(SterilizationLoad.CarriesBiologicalIndicator))!.GetColumnName().ShouldBe("carries_biological_indicator");
        load.FindProperty(nameof(SterilizationLoad.RequalificationPasses))!.GetColumnName().ShouldBe("requalification_passes");
        load.FindProperty(nameof(SterilizationLoad.RequalifiedAt))!.GetColumnName().ShouldBe("requalified_at");
        load.FindProperty(nameof(SterilizationLoad.BiOverdueAlertedAt))!.GetColumnName().ShouldBe("bi_overdue_alerted_at");
        load.GetIndexes().Single(i => i.Properties is [{ Name: nameof(SterilizationLoad.CompletedAt) }]).GetFilter()
            .ShouldBe("carries_biological_indicator AND biological_indicator = 'Pending' AND bi_overdue_alerted_at IS NULL");
        Model.Value.FindEntityType(typeof(SterilePack))!.FindProperty(nameof(SterilePack.ReleasedEarly))!.GetColumnName().ShouldBe("released_early");
        Model.Value.FindEntityType(typeof(InstrumentSet))!.FindProperty(nameof(InstrumentSet.IsImplantSet))!.GetColumnName().ShouldBe("is_implant_set");
    }
}
