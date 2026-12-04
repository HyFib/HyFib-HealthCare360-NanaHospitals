using System.Text.Json;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Adr;
using HyFib.HealthCare360.Modules.Pharmacy.Services;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Numbering;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// An adverse drug reaction report's number is taken in the transaction the report is saved in (review theme T4): a report
/// refused after its number was taken (its details do not hold together) takes the number back with it, and the ADR
/// register keeps no gap. The number series commits on its own when no transaction is open, so taken outside one, the
/// number of a refused report was gone for good.
/// </summary>
public sealed class AdrReportNumberTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_refused_report_gives_its_number_back_with_the_transaction_it_was_taken_in()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var patient = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Asha", "Reaction" + Letters(8), isVip: false);
        var me = await nurse.GetAsync<JsonElement>("/api/v1/auth/me");
        var user = Substitute.For<ICurrentUser>();
        user.FacilityId.Returns(me.GetProperty("facilityId").GetGuid());
        user.UserId.Returns(me.GetProperty("id").GetGuid());
        user.DisplayName.Returns("Staff nurse");

        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var numbers = new TransactionWatch(scope.ServiceProvider.GetRequiredService<INumberSeries>(), db);
        var adr = new AdrService(db, numbers, user, scope.ServiceProvider.GetRequiredService<TimeProvider>(), scope.ServiceProvider.GetRequiredService<IIncidentRegister>());

        // No drug is suspected: the report is refused once its details are checked, after its number was taken.
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(5.5));
        var concomitant = new AdrDrug(
            "Paracetamol 500 mg Tablet", null, null, null, "500 mg", "Oral", "Thrice a day", today.AddDays(-2), null, "Fever", Suspected: false,
            AdrActionTaken.NotChanged, ChallengeResult.NotApplicable, ChallengeResult.NotApplicable);
        var refused = await adr.SaveAsync(null, new SaveAdrReportRequest(
            patient.Id, null, today, "Itching and a rash on both arms", today, null, AdrSeriousness.None, AdrOutcome.Recovering, null, null, null,
            [concomitant], "Staff nurse, ward 3"), Ct);

        refused.Error.ShouldNotBeNull().Code.ShouldBe("adr.invalid");
        numbers.InTransaction.ShouldBe([true], "the number is taken in the transaction the report is saved in");
        db.Database.CurrentTransaction.ShouldBeNull("the transaction, and the number taken in it, went back with the refused report");
    }

    /// <summary>The hospital's number series, noting for each number taken whether a transaction was open on the context.</summary>
    private sealed class TransactionWatch(INumberSeries inner, HospitalDbContext db) : INumberSeries
    {
        public List<bool> InTransaction { get; } = [];

        public Task<string> NextAsync(NumberSeriesDefinition series, Guid? facilityId, CancellationToken cancellationToken)
        {
            InTransaction.Add(db.Database.CurrentTransaction is not null);
            return inner.NextAsync(series, facilityId, cancellationToken);
        }

        public Task<IReadOnlyList<string>> ReserveAsync(NumberSeriesDefinition series, Guid? facilityId, int count, CancellationToken cancellationToken)
        {
            InTransaction.Add(db.Database.CurrentTransaction is not null);
            return inner.ReserveAsync(series, facilityId, count, cancellationToken);
        }
    }

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));
}
