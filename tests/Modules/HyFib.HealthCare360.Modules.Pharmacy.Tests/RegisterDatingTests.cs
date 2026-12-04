using HyFib.HealthCare360.Modules.Patients;
using HyFib.HealthCare360.Modules.Pharmacy.Services;
using HyFib.HealthCare360.Modules.SupplyChain;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Services;
using HyFib.HealthCare360.Platform.Modules;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace HyFib.HealthCare360.Modules.Pharmacy.Tests;

/// <summary>
/// The controlled-drug register runs in the order its balances were taken (review finding PH-2). A pharmacy document's line
/// is dated at its stock-ledger row's time, which the stock service stamps under the item's lock, not at a time the
/// document took before it waited for the lock: two sales of one narcotic made at the same moment are written in the order
/// their stock moved, so the register's last balance is the stock on the shelf and a correct count shows no difference.
/// </summary>
public sealed class RegisterDatingTests : IDisposable
{
    private static readonly DateTimeOffset BeforeTheLock = new(2026, 12, 2, 9, 0, 0, 100, TimeSpan.Zero);
    private static readonly Guid Facility = Guid.CreateVersion7();
    private static readonly Guid Store = Guid.CreateVersion7();
    private static readonly Guid Morphine = Guid.CreateVersion7();

    private readonly HospitalDbContext _db = new(
        new DbContextOptionsBuilder<HospitalDbContext>().UseNpgsql("Host=localhost;Database=model_only").UseSnakeCaseNamingConvention().Options,
        new ModuleCatalog([new PatientsModule(), new SupplyChainModule(), new PharmacyModule()]));

    public void Dispose() => _db.Dispose();

    [Fact]
    public void A_line_is_dated_when_its_stock_moved_under_the_lock_not_when_the_sale_began()
    {
        // The sale began before it waited for the morphine's lock; its stock moved (and the ledger row was stamped) after.
        var movedAt = BeforeTheLock.AddMilliseconds(250);
        var moved = Move(movedAt, balanceAfter: 8m);

        Register().Record(Facility, [moved], StockMovementType.Dispense, inward: false, Reference(), Party(), new Dictionary<Guid, ItemSummary>(), BeforeTheLock);

        var line = _db.Set<ControlledDrugRegisterEntry>().Local.ShouldHaveSingleItem();
        (line.OccurredAt, line.BalanceAfter, line.LedgerEntryId).ShouldBe((movedAt, 8m, moved.LedgerEntryId));
    }

    [Fact]
    public void Two_sales_at_the_same_moment_are_written_in_the_order_their_stock_moved()
    {
        // Sale B began after sale A but took the lock first: B's stock moved first (balance 9), A's after it (balance 8).
        var aBegan = BeforeTheLock;
        var bBegan = BeforeTheLock.AddMilliseconds(5);
        var bMoved = Move(BeforeTheLock.AddMilliseconds(40), balanceAfter: 9m);
        var aMoved = Move(BeforeTheLock.AddMilliseconds(90), balanceAfter: 8m);

        Register().Record(Facility, [bMoved], StockMovementType.Dispense, inward: false, Reference(), Party(), new Dictionary<Guid, ItemSummary>(), bBegan);
        Register().Record(Facility, [aMoved], StockMovementType.Dispense, inward: false, Reference(), Party(), new Dictionary<Guid, ItemSummary>(), aBegan);

        // The register's latest line is A's, whose balance is the stock left: what the narcotic count compares against.
        _db.Set<ControlledDrugRegisterEntry>().Local.OrderBy(r => r.OccurredAt).Select(r => r.BalanceAfter).ShouldBe([9m, 8m]);
    }

    [Fact]
    public void A_movement_whose_ledger_row_is_not_in_the_unit_of_work_is_dated_as_the_caller_says()
    {
        var notTracked = new StockMovement(
            null, Morphine, "Morphine 10 mg/ml Injection", Store, Guid.CreateVersion7(), "MOR1", null, null, 1m, 30m, 15m, 12m, 7m, Guid.CreateVersion7(), true);

        Register().Record(Facility, [notTracked], StockMovementType.Dispense, inward: false, Reference(), Party(), new Dictionary<Guid, ItemSummary>(), BeforeTheLock);

        _db.Set<ControlledDrugRegisterEntry>().Local.ShouldHaveSingleItem().OccurredAt.ShouldBe(BeforeTheLock);
    }

    private ControlledDrugRegisterService Register() => new(_db, Substitute.For<ICurrentUser>());

    /// <summary>A movement of the morphine as the stock service posts it: its ledger row in the unit of work, stamped at <paramref name="at"/>.</summary>
    private StockMovement Move(DateTimeOffset at, decimal balanceAfter)
    {
        var entry = new StockLedgerEntry
        {
            FacilityId = Facility,
            OccurredAt = at,
            StoreId = Store,
            ItemId = Morphine,
            BatchId = Guid.CreateVersion7(),
            BatchNumber = "MOR1",
            MovementType = StockMovementType.Dispense,
            Quantity = -1m,
            BalanceAfter = balanceAfter,
            ReferenceModule = PharmacyStockReferences.Dispense,
        };
        _db.Add(entry);
        return new StockMovement(
            null, Morphine, "Morphine 10 mg/ml Injection", Store, entry.BatchId, entry.BatchNumber, null, null, 1m, 30m, 15m, 12m, balanceAfter, entry.Id, true);
    }

    private static StockReference Reference() => new(PharmacyStockReferences.Dispense, Guid.CreateVersion7(), "NHPH260000901");

    private static RegisterParty Party() => new(Guid.CreateVersion7(), "Asha Devi", "NH26000123", null, "Dr. Rao", "KMC 12345", "RX26000456");
}
