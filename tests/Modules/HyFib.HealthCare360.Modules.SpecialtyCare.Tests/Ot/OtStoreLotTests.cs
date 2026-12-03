using HyFib.HealthCare360.Modules.SpecialtyCare.Services;
using HyFib.HealthCare360.Modules.SpecialtyCare.Tests.Support;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;

namespace HyFib.HealthCare360.Modules.SpecialtyCare.Tests.Ot;

/// <summary>
/// One physical lot may be held in several stock rows of the OT store, one for each supplier it came from. The implants and
/// consumables dialog lists the lot once (batch number and expiry, as the store issues it, whatever the MRP), with what all
/// its rows hold and the lowest MRP among them; a row with another expiry is another lot.
/// </summary>
public sealed class OtStoreLotTests
{
    private static readonly DateOnly Today = TestData.Today;

    [Fact]
    public void Rows_of_one_lot_from_several_suppliers_are_listed_once_with_what_they_hold_together()
    {
        var item = new OtStoreCandidate(Guid.CreateVersion7(), "IMP-0042", "Titanium locking plate 6-hole", null, "Sharma Ortho", ItemType.Implant, "NOS");
        var expiry = Today.AddDays(90);
        OtStoreBatchRow[] rows =
        [
            Row(item.Id, "LOT-A", expiry, 2, 1200m, receivedDaysAgo: 40),
            Row(item.Id, "lot-a ", expiry, 3, 1200m, receivedDaysAgo: 20),
            Row(item.Id, "LOT-A", expiry, 1, 1150m, receivedDaysAgo: 10),
            Row(item.Id, "LOT-A", expiry.AddDays(10), 1, 1200m, receivedDaysAgo: 10),
            Row(item.Id, "LOT-B", Today.AddDays(120), 4, 1200m, receivedDaysAgo: 30),
            Row(item.Id, "LOT-C", Today.AddDays(150), 4, 1200m, receivedDaysAgo: 30),
        ];

        var listed = OtStoreLookup.ToItem(item, rows, Today);

        listed.Batches.Select(b => (b.BatchNumber, b.ExpiryDate, b.Available, b.Mrp))
            .ShouldBe([("LOT-A", (DateOnly?)expiry, 6m, 1150m), ("LOT-A", expiry.AddDays(10), 1m, 1200m), ("LOT-B", Today.AddDays(120), 4m, 1200m)]);
        listed.Batches[0].BatchId.ShouldBe(rows[0].BatchId);
        listed.Available.ShouldBe(15m);
    }

    private static OtStoreBatchRow Row(Guid itemId, string number, DateOnly expiry, decimal onHand, decimal mrp, int receivedDaysAgo) =>
        new(Guid.CreateVersion7(), itemId, number, expiry, onHand, 0, false, mrp, Today.AddDays(-receivedDaysAgo));
}
