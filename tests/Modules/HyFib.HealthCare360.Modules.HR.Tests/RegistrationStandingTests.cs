using HyFib.HealthCare360.Modules.HR.Services;
using HyFib.HealthCare360.Platform.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.Modules.HR.Tests;

/// <summary>
/// HR answers the other modules' question about a practitioner's council registration (<see cref="IRegistrationStanding"/>),
/// in place of the stand-in Platform registers for when HR is not loaded.
/// </summary>
public sealed class RegistrationStandingTests
{
    private sealed class StandIn : IRegistrationStanding
    {
        public Task<LapsedRegistration?> LapsedOnAsync(Guid practitionerId, ProfessionalCouncil council, DateOnly day, CancellationToken cancellationToken) =>
            Task.FromResult<LapsedRegistration?>(null);
    }

    [Fact]
    public void The_module_replaces_the_stand_in_with_its_own_answer()
    {
        var services = new ServiceCollection();
        services.AddScoped<IRegistrationStanding, StandIn>();

        new HRModule().AddServices(services, new ConfigurationBuilder().Build());

        services.Where(s => s.ServiceType == typeof(IRegistrationStanding)).ShouldHaveSingleItem()
            .ShouldSatisfyAllConditions(
                s => s.ImplementationType.ShouldBe(typeof(RegistrationStanding)),
                s => s.Lifetime.ShouldBe(ServiceLifetime.Scoped));
    }
}
