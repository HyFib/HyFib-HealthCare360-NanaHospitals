using HyFib.HealthCare360.Platform.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// A practitioner's council registration, as Clinical and Inpatient ask HR for it (<see cref="IRegistrationStanding"/>). A
/// lapsed one says which registration expired and when; without HR, Platform's stand-in knows of none, so none has lapsed.
/// </summary>
public sealed class RegistrationStandingContractTests
{
    [Theory]
    [InlineData("Tamil Nadu Medical Council", "54321", "Tamil Nadu Medical Council registration no. 54321 expired on 15 Oct 2026")]
    [InlineData(" TNMC registration ", " 54321 ", "TNMC registration no. 54321 expired on 15 Oct 2026")]
    public void A_lapsed_registration_says_which_and_when(string name, string number, string expected) =>
        new LapsedRegistration(name, number, new DateOnly(2026, 10, 15)).Describe().ShouldBe(expected);

    [Fact]
    public async Task Without_hr_no_registration_is_known_so_none_has_lapsed()
    {
        var standing = new NullRegistrationStanding();

        (await standing.LapsedOnAsync(Guid.CreateVersion7(), ProfessionalCouncil.Medical, new DateOnly(2026, 11, 21), TestContext.Current.CancellationToken))
            .ShouldBeNull();
    }

    [Fact]
    public void Platform_stands_in_for_hr_until_the_module_registers_its_own()
    {
        var data = Directory.CreateTempSubdirectory("hc360-registration-");
        try
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["HealthCare360:DataDirectory"] = data.FullName,
                ["ConnectionStrings:Hospital"] = "Host=localhost;Database=hc360;Username=hc360", // registered, never opened
            }).Build();
            var services = new ServiceCollection();

            services.AddHospitalPlatform(configuration, new DevelopmentHost(), [], "migrations");

            services.Where(d => d.ServiceType == typeof(IRegistrationStanding)).ShouldHaveSingleItem()
                .ImplementationType.ShouldBe(typeof(NullRegistrationStanding));
        }
        finally
        {
            data.Delete(recursive: true);
        }
    }

    private sealed class DevelopmentHost : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;

        public string ApplicationName { get; set; } = "HC360";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
