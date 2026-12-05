using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Queue;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Sales;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Adjustments;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Indents;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Receipts;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Reports;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Stores;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Transfers;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Vendors;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PaymentMode = HyFib.HealthCare360.Modules.Pharmacy.Domain.PaymentMode;
using SalePayment = HyFib.HealthCare360.Modules.Pharmacy.Domain.SalePayment;
using SaleStatus = HyFib.HealthCare360.Modules.Pharmacy.Domain.SaleStatus;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The pharmacy's MIS, indent and stock reports (RPT-30..60) agree with each other and with the stock and the documents they are
/// made of. Each test works in stores and items of its own (and a supplier of its own where it counts purchases), so what a report
/// adds up is only what the test entered: the closing stock is the batches on hand today and the stock ledger replayed for a day
/// gone by, the valuation is what the batches hold at their rate and MRP, a product's opening plus what came in less what went out
/// is its closing and the stock transactions say the same, what was sold agrees with the sales report and the shelf, the HSN
/// reports are the sales tax register, the supplier-wise purchases are the consolidated purchase list, and the levels set on the
/// items decide the surplus, deficit, low and excess lists. The pharmacist, the front office and the hospital administrator open
/// and download all of them, the MIS analyst opens the stock, indent and MIS ones, and a doctor, a nurse and a cashier none.
/// </summary>
public sealed class PharmacyStockReportsTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Period => $"period=custom&from={server.Today.AddDays(-5):yyyy-MM-dd}&to={server.Today:yyyy-MM-dd}";

    private static string Day(DateOnly day) => $"period=custom&from={day:yyyy-MM-dd}&to={day:yyyy-MM-dd}";

    [Fact]
    public async Task Closing_stock_valuation_and_product_analysis_agree_with_the_batches_the_ledger_and_the_sales()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var secondPharmacist = await server.SignInAsync(HospitalServer.Users.SecondPharmacist);
        var accountant = await server.SignInAsync(HospitalServer.Users.Accountant);
        var store = await SupplyStock.NewStoreAsync(admin, "Closing stock store");
        var rapidName = $"Rapidol {SupplyStock.Letters(6)}";
        var costlyName = $"Costlyn {SupplyStock.Letters(6)}";
        var rapid = await OwnMedicine.OnTheShelfAsync(server, pharmacist, tablets: 50m, mrp: 32m, name: rapidName, storeId: store);
        var costly = await OwnMedicine.OnTheShelfAsync(server, pharmacist, tablets: 10m, mrp: 200m, name: costlyName, storeId: store);

        // Sales over the counter: 3 + 4 of the cheap tablet and 2 of the dear one; one of the four comes back to the shelf.
        await SellAsync(pharmacist, rapid, null, 3m, [new SalePayment(PaymentMode.Cash, 96m, null)]);
        var fourSold = await SellAsync(pharmacist, rapid, null, 4m, [new SalePayment(PaymentMode.Cash, 128m, null)]);
        await SellAsync(pharmacist, costly, null, 2m, [new SalePayment(PaymentMode.Cash, 400m, null)]);
        var line = (await pharmacist.GetAsync<PharmacySaleDetail>($"/api/v1/pharmacy/sales/{fourSold.Id}")).Items.Single();
        await ReturnAsync(secondPharmacist, accountant, fourSold.Id, line.Id);

        // The receipts happened three days ago (the ledger is backdated), the sales and the return today.
        await BackdateReceiptsAsync(store, server.Today.AddDays(-3));

        var held = (await SupplyStock.BatchesAsync(server, store, rapid.ItemId)).Concat(await SupplyStock.BatchesAsync(server, store, costly.ItemId)).ToList();
        held.Sum(b => b.QuantityOnHand).ShouldBe(44m + 8m);
        var scope = $"storeId={store}";

        // Closing stock today is the batches on hand: quantity, cost and MRP.
        var today = await RunAsync(admin, "closing-stock", $"{Day(server.Today)}&{scope}");
        today.Rows.Count.ShouldBe(2);
        (today.Total("quantity"), today.Total("valueAtCost"), today.Total("valueAtMrp"))
            .ShouldBe((held.Sum(b => b.QuantityOnHand), held.Sum(b => b.QuantityOnHand * b.PurchaseRate), held.Sum(b => b.QuantityOnHand * b.Mrp)));

        // Yesterday's is the ledger replayed to the end of that day: only the receipts had happened.
        var yesterday = await RunAsync(admin, "closing-stock", $"{Day(server.Today.AddDays(-1))}&{scope}");
        yesterday.Rows.Count.ShouldBe(2);
        (yesterday.Total("quantity"), yesterday.Total("valueAtCost")).ShouldBe((60m, 50m * 16m + 10m * 100m));
        var rapidYesterday = yesterday.Rows.Single(r => yesterday.Text(r, "item") == rapidName);
        (yesterday.Money(rapidYesterday, "quantity"), yesterday.Text(rapidYesterday, "batch")).ShouldBe((50m, rapid.Batch.BatchNumber));

        // Before the receipts there was nothing.
        (await RunAsync(admin, "closing-stock", $"{Day(server.Today.AddDays(-4))}&{scope}")).Rows.ShouldBeEmpty();

        // The valuation is quantity × rate and × MRP, by item, by store and by category; the margin is the MRP less its GST, less the cost.
        var valuation = await RunAsync(admin, "stock-valuation", scope);
        (valuation.Total("valueAtCost"), valuation.Total("valueAtMrp")).ShouldBe((today.Total("valueAtCost"), today.Total("valueAtMrp")));
        valuation.Rows.Count.ShouldBe(2);
        valuation.Money(valuation.Rows.Single(r => valuation.Text(r, "key") == rapidName), "valueAtCost").ShouldBe(44m * 16m);
        valuation.Total("margin").ShouldBe(Math.Round(held.Sum(b => b.QuantityOnHand * b.Mrp / (1m + b.GstRate / 100m)) - held.Sum(b => b.QuantityOnHand * b.PurchaseRate), 2), 0.011m);
        var byStore = await RunAsync(admin, "stock-valuation", $"{scope}&groupBy=store");
        byStore.Rows.ShouldHaveSingleItem();
        byStore.Total("valueAtCost").ShouldBe(valuation.Total("valueAtCost"));
        (await RunAsync(admin, "stock-valuation", $"{scope}&groupBy=category")).Total("valueAtMrp").ShouldBe(valuation.Total("valueAtMrp"));

        // By store, and by where the store is (no location was typed for this one).
        var warehouse = await RunAsync(admin, "warehouse-wise-stock", scope);
        var warehouseRow = warehouse.Rows.ShouldHaveSingleItem();
        (warehouse.Money(warehouseRow, "items"), warehouse.Money(warehouseRow, "batches"), warehouse.Money(warehouseRow, "valueAtCost"), warehouse.Money(warehouseRow, "share"))
            .ShouldBe((2m, 2m, valuation.Total("valueAtCost"), 100m));
        var location = await RunAsync(admin, "location-wise-stock", scope);
        var locationRow = location.Rows.ShouldHaveSingleItem();
        (location.Text(locationRow, "location"), location.Money(locationRow, "valueAtCost")).ShouldBe(("Location not recorded", valuation.Total("valueAtCost")));

        // The stock transactions are the ledger of one item: 50 came in, 7 went out and 1 came back; its balance is what is on the shelf.
        var card = await RunAsync(admin, "stock-transaction", $"{Period}&{scope}&itemId={rapid.ItemId}");
        card.Rows.Count.ShouldBe(4);
        (card.Total("quantityIn"), card.Total("quantityOut")).ShouldBe((51m, 7m));
        card.Money(card.Rows.Last(), "balance").ShouldBe(44m);
        card.Text(card.Rows[0], "movement").ShouldBe("Goods received");

        // Product analysis: opening + what came in - what went out = closing, over the three days and over today alone,
        // and its totals are the stock transactions' totals.
        var whole = await RunAsync(admin, "product-analysis", $"{Period}&{scope}&itemId={rapid.ItemId}");
        var product = whole.Rows.ShouldHaveSingleItem();
        whole.Money(product, "opening").ShouldBe(0m);
        (whole.Money(product, "purchases"), whole.Money(product, "returns"), whole.Money(product, "sold"), whole.Money(product, "closing")).ShouldBe((50m, 1m, 7m, 44m));
        (whole.Money(product, "opening") + whole.Money(product, "purchases") + whole.Money(product, "returns") - whole.Money(product, "sold")).ShouldBe(whole.Money(product, "closing"));
        (whole.Money(product, "purchases") + whole.Money(product, "returns")).ShouldBe(card.Total("quantityIn"));
        whole.Money(product, "sold").ShouldBe(card.Total("quantityOut"));
        var justToday = await RunAsync(admin, "product-analysis", $"{Day(server.Today)}&{scope}&itemId={rapid.ItemId}");
        var todays = justToday.Rows.ShouldHaveSingleItem();
        (justToday.Money(todays, "opening"), justToday.Money(todays, "purchases"), justToday.Money(todays, "closing")).ShouldBe((50m, 0m, 44m));
        (justToday.Money(todays, "opening") + justToday.Money(todays, "returns") - justToday.Money(todays, "sold")).ShouldBe(justToday.Money(todays, "closing"));

        // What it sold for and earned is the sales margin report's.
        var margin = await RunAsync(admin, "sales-margin-by-product", $"{Period}&{scope}&itemId={rapid.ItemId}");
        (whole.Money(product, "salesValue"), whole.Money(product, "cost"), whole.Money(product, "margin"))
            .ShouldBe((margin.Total("taxable"), margin.Total("cost"), margin.Total("margin")));

        // Sold against the shelf: the sales report's quantities and the batches' on hand, by product and by batch.
        var salesByProduct = await RunAsync(admin, "sales-by-product", $"{Period}&{scope}&itemId={rapid.ItemId}");
        var consolidated = await RunAsync(admin, "sales-by-product-consolidated", $"{Period}&{scope}&itemId={rapid.ItemId}");
        var consolidatedRow = consolidated.Rows.ShouldHaveSingleItem();
        (consolidated.Money(consolidatedRow, "sold"), consolidated.Money(consolidatedRow, "returned"), consolidated.Money(consolidatedRow, "net"))
            .ShouldBe((salesByProduct.Total("sold"), salesByProduct.Total("returned"), salesByProduct.Total("net")));
        (consolidated.Total("taxable"), consolidated.Total("value")).ShouldBe((salesByProduct.Total("taxable"), salesByProduct.Total("value")));
        var productVsStock = await RunAsync(admin, "product-sold-vs-stock", $"{Period}&{scope}&itemId={rapid.ItemId}");
        var productRow = productVsStock.Rows.ShouldHaveSingleItem();
        (productVsStock.Money(productRow, "net"), productVsStock.Money(productRow, "onHand")).ShouldBe((6m, 44m));
        var batchVsStock = await RunAsync(admin, "batch-sold-vs-stock", $"{Period}&{scope}&itemId={rapid.ItemId}");
        var batchRow = batchVsStock.Rows.ShouldHaveSingleItem();
        (batchVsStock.Text(batchRow, "batch"), batchVsStock.Money(batchRow, "net"), batchVsStock.Money(batchRow, "onHand")).ShouldBe((rapid.Batch.BatchNumber, 6m, 44m));

        // The top sellers: by quantity the cheap tablet leads, by amount the dear one, each as the sales report has it.
        var byQuantity = await RunAsync(admin, "top-products-by-quantity", $"{Period}&{scope}&top=5");
        var byAmount = await RunAsync(admin, "top-products-by-amount", $"{Period}&{scope}&top=5");
        byQuantity.Text(byQuantity.Rows[0], "item").ShouldBe(rapidName);
        byAmount.Text(byAmount.Rows[0], "item").ShouldBe(costlyName);
        byQuantity.Money(byQuantity.Rows[0], "net").ShouldBe(6m);
        byQuantity.Money(byQuantity.Rows[0], "value").ShouldBe(salesByProduct.Total("value"));
        byAmount.Money(byAmount.Rows[0], "value").ShouldBe(400m);
        (await RunAsync(admin, "top-products-by-quantity", $"{Period}&{scope}&top=1")).Rows.ShouldHaveSingleItem();

        // The HSN reports are the sales tax register for the same invoices and returns.
        var hsnReport = await RunAsync(admin, "sales-return-hsn", $"{Period}&{scope}");
        var salesTax = await RunAsync(admin, "sales-tax", $"{Period}&{scope}&groupBy=hsn");
        var withUqc = await RunAsync(admin, "sales-hsn-tax", $"{Period}&{scope}");
        (hsnReport.Total("netTaxable"), hsnReport.Total("netGst")).ShouldBe((salesTax.Total("taxable"), salesTax.Total("tax")));
        (hsnReport.Total("netQuantity"), hsnReport.Total("returnQuantity"), hsnReport.Total("salesQuantity")).ShouldBe((8m, 1m, 9m));
        (withUqc.Total("taxable"), withUqc.Total("tax"), withUqc.Total("value"), withUqc.Total("quantity"))
            .ShouldBe((salesTax.Total("taxable"), salesTax.Total("tax"), salesTax.Total("value"), salesTax.Total("quantity")));
        var hsn = withUqc.Rows.ShouldHaveSingleItem();
        (withUqc.Text(hsn, "hsn"), withUqc.Text(hsn, "uqc"), withUqc.Money(hsn, "quantity")).ShouldBe(("300490", "TBS", 8m));

        // Where the goods came from: the product inward analysis is what was received, returned to stock and moved in.
        var inward = await RunAsync(admin, "product-inward-analysis", $"{Period}&{scope}&itemId={rapid.ItemId}");
        var inwardRow = inward.Rows.ShouldHaveSingleItem();
        (inward.Money(inwardRow, "purchases"), inward.Money(inwardRow, "transfersIn"), inward.Money(inwardRow, "returns"), inward.Money(inwardRow, "total")).ShouldBe((50m, 0m, 1m, 51m));
        inward.Money(inwardRow, "total").ShouldBe(card.Total("quantityIn"));
    }

    [Fact]
    public async Task Supplier_and_medicine_wise_purchases_free_quantity_inward_and_expiry_agree_with_the_receipts()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var store = await SupplyStock.NewStoreAsync(admin, "Purchase stock store");
        var central = await SupplyStock.NewStoreAsync(admin, "Purchase central store");
        var item = await SupplyStock.NewMedicineAsync(admin, "Cefazolin purchase");
        var vendor = await NewVendorAsync(admin);
        var other = await NewVendorAsync(admin);

        // 10 vials bought; then 8 bought and 2 free, expiring in 45 days (a short-dated batch the receiving store accepts); 5 more into the central store.
        var invoiceA = await SupplyStock.ReceiveAsync(server, admin, store, item, vendor, $"PA{SupplyStock.Letters(6)}", 10m);
        var shortLot = $"PB{SupplyStock.Letters(6)}";
        var invoiceB = await GoodsReceipts.IntoStockAsync(server, admin, new CreateGoodsReceiptRequest(
            vendor, store, null, $"INV-{SupplyStock.Letters(10)}", server.Today, server.Today, null,
            [new GoodsReceiptLineInput(item, null, shortLot, null, server.Today.AddDays(45), 8m, 2m, 80m, 120m, 0m, null, AcceptShortExpiry: true)], SendForApproval: true));
        await SupplyStock.ReceiveAsync(server, admin, central, item, other, $"PC{SupplyStock.Letters(6)}", 5m);

        // Three vials move from the central store to this one, and are counted in.
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var moved = (await admin.PostAsync<JsonElement>("/api/v1/inventory/transfers", new DispatchTransferRequest(central, store, null, [new TransferLineInput(item, 3m, null)]))).GetProperty("id").GetGuid();
        await pharmacist.PostAsync($"/api/v1/inventory/transfers/{moved}/receive", new ReceiveTransferRequest(null, null));

        var scope = $"{Period}&storeId={store}&vendorId={vendor}&itemId={item}";
        var list = await RunAsync(admin, "consolidated-purchase-list", scope);
        var listed = list.Rows.ShouldHaveSingleItem();
        (list.Money(listed, "quantity"), list.Money(listed, "free")).ShouldBe((18m, 2m));

        // The supplier-wise and the medicine-wise purchases are the consolidated list's quantity, value and tax.
        var bySupplier = await RunAsync(admin, "supplier-wise-purchase", scope);
        var supplierRow = bySupplier.Rows.ShouldHaveSingleItem();
        (bySupplier.Money(supplierRow, "quantity"), bySupplier.Money(supplierRow, "free"), bySupplier.Money(supplierRow, "taxable"), bySupplier.Money(supplierRow, "invoices"))
            .ShouldBe((list.Money(listed, "quantity"), list.Money(listed, "free"), list.Money(listed, "taxable"), 2m));
        bySupplier.Money(supplierRow, "total").ShouldBe(list.Money(listed, "total"));
        var byMedicine = await RunAsync(admin, "medicine-wise-supplier-purchase", scope);
        var medicineRow = byMedicine.Rows.ShouldHaveSingleItem();
        (byMedicine.Money(medicineRow, "quantity"), byMedicine.Money(medicineRow, "taxable"), byMedicine.Money(medicineRow, "total"), byMedicine.Money(medicineRow, "invoices"))
            .ShouldBe((list.Money(listed, "quantity"), list.Money(listed, "taxable"), list.Money(listed, "total"), 2m));
        byMedicine.Money(medicineRow, "lowestRate").ShouldBe(80m);

        // The same item from the other supplier is a row of its own in the medicine-wise view of both.
        var both = await RunAsync(admin, "medicine-wise-supplier-purchase", $"{Period}&itemId={item}");
        both.Rows.Count.ShouldBe(2);
        both.Rows.Select(r => both.Text(r, "vendor")).Distinct().Count().ShouldBe(2);

        // Free quantity: the receipts' free vials, with the invoice they came on.
        var free = await RunAsync(admin, "free-quantity-details", scope);
        var freeRow = free.Rows.ShouldHaveSingleItem();
        (free.Money(freeRow, "free"), free.Money(freeRow, "freeBase"), free.Money(freeRow, "quantity")).ShouldBe((2m, 2m, 8m));
        free.Total("free").ShouldBe(list.Money(listed, "free"));

        // The purchase analysis by supplier is the register's purchases; the month view lists the month's.
        var register = await RunAsync(admin, "purchase-register", $"{Period}&storeId={store}&vendorId={vendor}");
        var analysis = await RunAsync(admin, "purchase-analysis", $"{Period}&storeId={store}&vendorId={vendor}");
        analysis.Total("purchases").ShouldBe(register.Total("total"));
        analysis.Total("net").ShouldBe(analysis.Total("purchases") - analysis.Total("returns"));
        (invoiceA.NetAmount + invoiceB.NetAmount).ShouldBe(analysis.Total("purchases"));

        // Inward: received (free included) + transferred in + returned to stock, in base units, and the stock card agrees.
        var inward = await RunAsync(admin, "product-inward-analysis", $"{Period}&storeId={store}&itemId={item}");
        var inwardRow = inward.Rows.ShouldHaveSingleItem();
        (inward.Money(inwardRow, "purchases"), inward.Money(inwardRow, "transfersIn"), inward.Money(inwardRow, "returns"), inward.Money(inwardRow, "total")).ShouldBe((20m, 3m, 0m, 23m));
        var card = await RunAsync(admin, "stock-transaction", $"{Period}&storeId={store}&itemId={item}");
        card.Total("quantityIn").ShouldBe(inward.Money(inwardRow, "total"));

        // The short-dated batch is listed under the supplier it came from, and under no one else.
        var expiring = await RunAsync(admin, "expiry-distributor-wise", $"storeId={store}&days=60");
        var expiringRow = expiring.Rows.ShouldHaveSingleItem();
        (expiring.Text(expiringRow, "batch"), expiring.Money(expiringRow, "quantity"), expiring.Money(expiringRow, "daysLeft")).ShouldBe((shortLot, 10m, 45m));
        expiring.Text(expiringRow, "supplier").ShouldStartWith("Report Distributors");
        (await RunAsync(admin, "expiry-distributor-wise", $"storeId={store}&days=60&vendorId={vendor}")).Rows.ShouldHaveSingleItem();
        (await RunAsync(admin, "expiry-distributor-wise", $"storeId={store}&days=60&vendorId={other}")).Rows.ShouldBeEmpty();
        (await RunAsync(admin, "expiry-distributor-wise", $"storeId={store}&days=30")).Rows.ShouldBeEmpty();
        var nearExpiry = await RunAsync(admin, "near-expiry-stock", $"storeId={store}&days=60");
        nearExpiry.Rows.Count.ShouldBe(expiring.Rows.Count);

        // The manufacturer-wise report carries the same purchases and the stock.
        var maker = await RunAsync(admin, "manufacturer-wise", $"{Period}&storeId={store}&manufacturer=Test%20Pharma");
        maker.Rows.ShouldHaveSingleItem();
        (maker.Total("purchaseTaxable"), maker.Total("stockCost")).ShouldBe((register.Total("taxable"), (await SupplyStock.BatchesAsync(server, store, item)).Sum(b => b.QuantityOnHand * b.PurchaseRate)));
    }

    [Fact]
    public async Task Surplus_deficit_low_and_excess_follow_the_levels_set_and_a_still_item_is_non_moving()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var store = await SupplyStock.NewStoreAsync(admin, "Levels store");
        var vendor = await NewVendorAsync(admin);
        var surplus = await SupplyStock.NewMedicineAsync(admin, "Surplusol");
        var deficit = await SupplyStock.NewMedicineAsync(admin, "Deficitol");
        var balanced = await SupplyStock.NewMedicineAsync(admin, "Balancol");
        await SupplyStock.ReceiveAsync(server, admin, store, surplus, vendor, $"SU{SupplyStock.Letters(6)}", 30m);
        await SupplyStock.ReceiveAsync(server, admin, store, deficit, vendor, $"DE{SupplyStock.Letters(6)}", 4m);
        await SupplyStock.ReceiveAsync(server, admin, store, balanced, vendor, $"BA{SupplyStock.Letters(6)}", 15m);

        // Reorder level, reorder quantity, minimum and maximum, as the store has set them.
        await admin.PutAsync($"/api/v1/inventory/stores/{store}/levels/{surplus}", new SaveStoreItemLevelRequest(10m, 20m, 5m, 25m, null));
        await admin.PutAsync($"/api/v1/inventory/stores/{store}/levels/{deficit}", new SaveStoreItemLevelRequest(10m, 20m, 5m, 50m, null));
        await admin.PutAsync($"/api/v1/inventory/stores/{store}/levels/{balanced}", new SaveStoreItemLevelRequest(10m, 20m, 5m, 25m, null));
        var scope = $"storeId={store}";

        var surplusReport = await RunAsync(admin, "inventory-surplus", scope);
        var surplusRow = surplusReport.Rows.ShouldHaveSingleItem();
        surplusReport.Text(surplusRow, "item").ShouldStartWith("Surplusol");
        (surplusReport.Money(surplusRow, "onHand"), surplusReport.Money(surplusRow, "maximum"), surplusReport.Money(surplusRow, "excess"), surplusReport.Money(surplusRow, "excessValue"))
            .ShouldBe((30m, 25m, 5m, 5m * 80m));

        var deficitReport = await RunAsync(admin, "inventory-deficit", scope);
        var deficitRow = deficitReport.Rows.ShouldHaveSingleItem();
        deficitReport.Text(deficitRow, "item").ShouldStartWith("Deficitol");
        (deficitReport.Money(deficitRow, "onHand"), deficitReport.Money(deficitRow, "shortfall")).ShouldBe((4m, 6m));

        // What to order is the reorder list's own suggestion.
        var reorder = (await admin.GetAsync<List<ReorderRow>>($"/api/v1/inventory/reports/reorder?storeId={store}")).Single(r => r.ItemId == deficit);
        deficitReport.Money(deficitRow, "toOrder").ShouldBe(reorder.SuggestedQuantity);

        // Low and excess, by the supplier each was last bought from; asking for another supplier lists nothing.
        var low = await RunAsync(admin, "low-stock-supplier-wise", scope);
        var lowRow = low.Rows.ShouldHaveSingleItem();
        (low.Text(lowRow, "item"), low.Money(lowRow, "shortfall"), low.Money(lowRow, "toOrder")).ShouldBe((deficitReport.Text(deficitRow, "item"), 6m, deficitReport.Money(deficitRow, "toOrder")));
        low.Text(lowRow, "supplier").ShouldStartWith("Report Distributors");
        var excess = await RunAsync(admin, "excess-stock-supplier-wise", scope);
        var excessRow = excess.Rows.ShouldHaveSingleItem();
        (excess.Text(excessRow, "item"), excess.Money(excessRow, "excess"), excess.Money(excessRow, "excessValue")).ShouldBe((surplusReport.Text(surplusRow, "item"), 5m, 400m));
        excess.Text(excessRow, "supplier").ShouldBe(low.Text(lowRow, "supplier"));
        (await RunAsync(admin, "low-stock-supplier-wise", $"{scope}&vendorId={vendor}")).Rows.ShouldHaveSingleItem();
        (await RunAsync(admin, "excess-stock-supplier-wise", $"{scope}&vendorId={Guid.NewGuid()}")).Rows.ShouldBeEmpty();

        // Nothing has been issued or sold from the store: the stock stands still, and every item with stock is listed, as in the dead-stock report.
        var still = await RunAsync(admin, "non-moving-medicines", $"{scope}&days=30");
        still.Rows.Count.ShouldBe(3);
        still.Rows.Select(r => still.Text(r, "item")).ShouldContain(i => i!.StartsWith("Balancol", StringComparison.Ordinal));
        var balancedRow = still.Rows.Single(r => still.Text(r, "item")!.StartsWith("Balancol", StringComparison.Ordinal));
        (still.Money(balancedRow, "quantity"), still.Money(balancedRow, "valueAtCost"), still.Text(balancedRow, "lastIssued")).ShouldBe((15m, 1200m, null));
        (await RunAsync(admin, "dead-stock", $"{scope}&days=30")).Rows.Count.ShouldBe(still.Rows.Count);

        // A sold item is no longer idle.
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var moving = await OwnMedicine.OnTheShelfAsync(server, pharmacist, tablets: 20m, name: $"Movingol {SupplyStock.Letters(6)}", storeId: store);
        await SellAsync(pharmacist, moving, null, 2m, [new SalePayment(PaymentMode.Cash, 64m, null)]);
        var after = await RunAsync(admin, "non-moving-medicines", $"{scope}&days=30");
        after.Rows.Count.ShouldBe(3);
        after.Rows.ShouldNotContain(r => after.Text(r, "item")!.StartsWith("Movingol", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_indent_raised_and_part_issued_and_the_transfers_sent_and_received_show_in_the_indent_and_dispatch_reports()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var checker = await server.SignInAsync(HospitalServer.Users.Admin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var central = await SupplyStock.NewStoreAsync(admin, "Dispatch central");
        var ward = await SupplyStock.NewStoreAsync(admin, "Dispatch ward");
        var clinic = await SupplyStock.NewStoreAsync(admin, "Dispatch clinic");
        var counter = await SupplyStock.NewStoreAsync(admin, "Dispatch counter");
        var item = await SupplyStock.NewMedicineAsync(admin, "Dispatchol");
        var vendor = await NewVendorAsync(admin);
        await SupplyStock.ReceiveAsync(server, admin, central, item, vendor, $"DI{SupplyStock.Letters(6)}", 40m);

        // The ward asks the central store for 5: approved by someone else, and 3 handed over so far.
        var indentId = (await admin.PostAsync<JsonElement>("/api/v1/inventory/indents",
            new CreateIndentRequest(central, ward, null, IndentPriority.Urgent, "Ward round", [new IndentLineInput(item, 5m, null)]))).GetProperty("id").GetGuid();
        await checker.PostAsync($"/api/v1/inventory/indents/{indentId}/approve", new ApproveIndentRequest(null));
        var indentLine = (await checker.GetAsync<IndentDetail>($"/api/v1/inventory/indents/{indentId}")).Lines.Single();
        await checker.PostAsync<JsonElement>($"/api/v1/inventory/indents/{indentId}/issue", new IssueIndentRequest([new IndentIssueLineInput(indentLine.Id, 3m, null)], "Ward nurse", null));

        // The central store dispatches 4 to the clinic (still on the road) and 6 to the counter (counted in).
        var onTheRoad = (await admin.PostAsync<JsonElement>("/api/v1/inventory/transfers", new DispatchTransferRequest(central, clinic, null, [new TransferLineInput(item, 4m, null)]))).GetProperty("id").GetGuid();
        var arrived = (await admin.PostAsync<JsonElement>("/api/v1/inventory/transfers", new DispatchTransferRequest(central, counter, null, [new TransferLineInput(item, 6m, null)]))).GetProperty("id").GetGuid();
        await pharmacist.PostAsync($"/api/v1/inventory/transfers/{arrived}/receive", new ReceiveTransferRequest(null, null));
        (await admin.GetAsync<TransferDetail>($"/api/v1/inventory/transfers/{onTheRoad}")).Status.ShouldBe(TransferStatus.InTransit);

        var scope = $"{Period}&storeId={central}";

        // The indent report: who asked whom, and the quantities asked, approved, issued and still pending.
        var indents = await RunAsync(admin, "indent-report", scope);
        var indent = indents.Rows.ShouldHaveSingleItem();
        (indents.Text(indent, "from"), indents.Text(indent, "to"), indents.Text(indent, "priority"), indents.Text(indent, "status")).ShouldBe((indents.Text(indent, "from"), indents.Text(indent, "to"), "Urgent", "Partly issued"));
        indents.Text(indent, "from").ShouldStartWith("Dispatch central");
        indents.Text(indent, "to").ShouldStartWith("Dispatch ward");
        (indents.Money(indent, "asked"), indents.Money(indent, "approved"), indents.Money(indent, "issued"), indents.Money(indent, "pending")).ShouldBe((5m, 5m, 3m, 2m));

        // The requisition status of the ward: one indent, partly issued, still open.
        var requisitions = await RunAsync(admin, "branch-requisition-status", $"{Period}&storeId={ward}");
        var requisition = requisitions.Rows.ShouldHaveSingleItem();
        (requisitions.Money(requisition, "indents"), requisitions.Money(requisition, "partly"), requisitions.Money(requisition, "issued"), requisitions.Money(requisition, "waiting")).ShouldBe((1m, 1m, 0m, 0m));
        requisitions.Figure("open").ShouldBe(1m);
        var requisitionIndents = await RunAsync(admin, "branch-requisition-status", $"{Period}&storeId={ward}&groupBy=indent");
        var asked = requisitionIndents.Rows.ShouldHaveSingleItem();
        (requisitionIndents.Text(asked, "status"), requisitionIndents.Money(asked, "pending")).ShouldBe(("Partly issued", 2m));

        // The dispatch status: the indent's issue and the two transfers; the one on the road shows how long it has been out.
        var dispatches = await RunAsync(admin, "branch-dispatch-status", scope);
        dispatches.Rows.Count.ShouldBe(3);
        dispatches.Rows.Select(r => dispatches.Text(r, "kind")).Order().ShouldBe(["Indent issue", "Stock transfer", "Stock transfer"]);
        var road = dispatches.Rows.Single(r => dispatches.Text(r, "to")!.StartsWith("Dispatch clinic", StringComparison.Ordinal));
        dispatches.Text(road, "status")!.ShouldContain("transit", Case.Insensitive);
        dispatches.Text(road, "receivedAt").ShouldBeNull();
        var delivered = dispatches.Rows.Single(r => dispatches.Text(r, "to")!.StartsWith("Dispatch counter", StringComparison.Ordinal));
        dispatches.Text(delivered, "status")!.ShouldContain("Received", Case.Insensitive);
        dispatches.Text(delivered, "receivedAt").ShouldNotBeNull();
        dispatches.Total("quantity").ShouldBe(3m + 4m + 6m);

        // The transfer summary by sending and receiving store: what was sent, what arrived and what is still in transit, at cost.
        var summary = await RunAsync(admin, "inter-branch-transfer-summary", scope);
        summary.Rows.Count.ShouldBe(2);
        var roadRow = summary.Rows.Single(r => summary.Text(r, "to")!.StartsWith("Dispatch clinic", StringComparison.Ordinal));
        (summary.Money(roadRow, "sentQuantity"), summary.Money(roadRow, "receivedQuantity"), summary.Money(roadRow, "transitQuantity"), summary.Money(roadRow, "transitValue"))
            .ShouldBe((4m, 0m, 4m, 4m * 80m));
        var arrivedRow = summary.Rows.Single(r => summary.Text(r, "to")!.StartsWith("Dispatch counter", StringComparison.Ordinal));
        (summary.Money(arrivedRow, "sentQuantity"), summary.Money(arrivedRow, "receivedQuantity"), summary.Money(arrivedRow, "transitQuantity"), summary.Money(arrivedRow, "sentValue"))
            .ShouldBe((6m, 6m, 0m, 6m * 80m));
        summary.Total("sentQuantity").ShouldBe(10m);
    }

    [Fact]
    public async Task Stock_changes_and_the_audit_report_say_who_did_what_without_naming_a_patient()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var checker = await server.SignInAsync(HospitalServer.Users.Admin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var secondPharmacist = await server.SignInAsync(HospitalServer.Users.SecondPharmacist);
        var accountant = await server.SignInAsync(HospitalServer.Users.Accountant);
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var store = await SupplyStock.NewStoreAsync(admin, "Audit store");
        var vendor = await NewVendorAsync(admin);
        var item = await SupplyStock.NewMedicineAsync(admin, "Auditol");
        await SupplyStock.ReceiveAsync(server, admin, store, item, vendor, $"AU{SupplyStock.Letters(6)}", 20m);
        var batch = (await SupplyStock.BatchesAsync(server, store, item)).Single();

        // Three vials are written off as damaged: one person asks, another approves.
        var adjustment = await admin.PostAsync<JsonElement>("/api/v1/inventory/adjustments",
            new CreateAdjustmentRequest(store, AdjustmentReason.Damage, "Cold box failed", [new AdjustmentLineInput(batch.Id, -3m)]));
        var adjustmentId = adjustment.GetProperty("id").GetGuid();
        await checker.PostAsync($"/api/v1/inventory/adjustments/{adjustmentId}/approve");

        var history = await RunAsync(admin, "stock-update-history", $"{Period}&storeId={store}&itemId={item}");
        var change = history.Rows.ShouldHaveSingleItem();
        (history.Text(change, "kind"), history.Text(change, "reason"), history.Money(change, "quantity"), history.Money(change, "value"))
            .ShouldBe(("Stock adjustment", "Damage", -3m, -3m * 80m));
        history.Text(change, "raisedBy").ShouldNotBeNullOrWhiteSpace();
        history.Text(change, "postedBy").ShouldNotBeNullOrWhiteSpace();
        history.Text(change, "raisedBy").ShouldNotBe(history.Text(change, "postedBy"));
        history.Total("quantity").ShouldBe(-3m);

        // An invoice to a registered patient is cancelled on another pharmacist's ask, with the accountant approving.
        var surname = "Auditwise" + SupplyStock.Letters(6);
        var patient = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Latha", surname, isVip: false);
        var medicine = await OwnMedicine.OnTheShelfAsync(server, pharmacist, tablets: 10m, storeId: store);
        var sold = await SellAsync(pharmacist, medicine, patient.Id, 2m, [new SalePayment(PaymentMode.Cash, 64m, null)]);
        var path = $"/api/v1/pharmacy/sales/{sold.Id}/cancel";
        var asked = await secondPharmacist.PostAsync<ApprovalRequestDto>(path, new PharmacyReasonRequest("Billed to the wrong customer"));
        await MakerChecker.ApproveAsync(accountant, asked);
        (await pharmacist.GetAsync<PharmacySaleDetail>($"/api/v1/pharmacy/sales/{sold.Id}")).Status.ShouldBe(SaleStatus.Cancelled);

        using var response = await pharmacist.SendRawAsync(HttpMethod.Get, $"/api/v1/analytics/reports/pharmacy-audit-report/run?{Period}&storeId={store}&pageSize=500");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var body = await response.Content.ReadAsStringAsync(Ct);
        body.ShouldNotContain(surname, Case.Insensitive, "an invoice is listed by number and value, never by the patient");
        body.ShouldNotContain(patient.Uhid);
        var audit = JsonSerializer.Deserialize<Run>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        audit.Columns.Select(c => c.Key).ShouldNotContain("patient");

        var cancelled = audit.Rows.Single(r => audit.Text(r, "event") == "Sales invoice cancelled");
        (audit.Text(cancelled, "document"), audit.Text(cancelled, "detail"), audit.Money(cancelled, "amount")).ShouldBe((sold.InvoiceNumber, "Billed to the wrong customer", sold.NetAmount));
        audit.Text(cancelled, "by").ShouldNotBeNullOrWhiteSpace();
        audit.Text(cancelled, "by").ShouldNotBe("Not recorded");

        // The write-off is there too: raised, then approved, each by its own person, with the reason.
        var events = audit.Rows.Select(r => audit.Text(r, "event")).ToList();
        events.ShouldContain("Stock write-off raised");
        events.ShouldContain("Stock write-off approved");
        events.ShouldContain("Goods receipt posted");
        var raised = audit.Rows.Single(r => audit.Text(r, "event") == "Stock write-off raised");
        var approved = audit.Rows.Single(r => audit.Text(r, "event") == "Stock write-off approved");
        audit.Text(raised, "detail")!.ShouldContain("Cold box failed");
        audit.Text(raised, "by").ShouldNotBe(audit.Text(approved, "by"));
    }

    [Fact]
    public async Task The_pharmacist_the_front_office_and_the_administrator_open_and_download_all_thirty_one_reports_the_mis_analyst_the_stock_ones_and_the_clinical_roles_none()
    {
        string[] mis =
        [
            "sales-by-product-consolidated", "top-products-by-quantity", "top-products-by-amount", "batch-sold-vs-stock", "product-sold-vs-stock", "supplier-wise-purchase",
            "medicine-wise-supplier-purchase", "purchase-analysis", "product-inward-analysis", "sales-return-hsn", "sales-hsn-tax", "manufacturer-wise", "free-quantity-details", "pharmacy-audit-report",
        ];
        string[] indent = ["indent-report", "inter-branch-transfer-summary", "branch-requisition-status", "branch-dispatch-status"];
        string[] stock =
        [
            "closing-stock", "stock-update-history", "stock-valuation", "location-wise-stock", "warehouse-wise-stock", "stock-transaction", "product-analysis", "inventory-surplus",
            "inventory-deficit", "expiry-distributor-wise", "non-moving-medicines", "low-stock-supplier-wise", "excess-stock-supplier-wise",
        ];
        string[] all = [.. mis, .. indent, .. stock];
        all.Length.ShouldBe(31);

        // Each of them opens every report and downloads it: across the three of them, every report in Excel, CSV and PDF.
        string[] users = [HospitalServer.Users.Pharmacist, HospitalServer.Users.FrontOffice, HospitalServer.Users.HospitalAdmin];
        for (var person = 0; person < users.Length; person++)
        {
            var user = users[person];
            var client = await server.SignInAsync(user);
            var listed = await ListedAsync(client);
            for (var report = 0; report < all.Length; report++)
            {
                var id = all[report];
                listed.ShouldContain(id, $"{user} should be offered {id}");
                using var run = await client.SendRawAsync(HttpMethod.Get, $"/api/v1/analytics/reports/{id}/run?{Period}&pageSize=50");
                run.StatusCode.ShouldBe(HttpStatusCode.OK, $"{user} running {id}: {await run.Content.ReadAsStringAsync(Ct)}");
                await ReportDownloads.ShouldDownloadAsync(client, user, id, Period, ReportDownloads.Rotating(person, report));
            }
        }

        // The MIS analyst reads the MIS, indent and stock reports; the audit report lists staff, not patients, so it is theirs too.
        var analyst = await server.SignInAsync(HospitalServer.Users.MisAnalyst);
        var analystReports = await ListedAsync(analyst);
        foreach (var id in all)
        {
            analystReports.ShouldContain(id, $"the MIS analyst should be offered {id}");
            using var run = await analyst.SendRawAsync(HttpMethod.Get, $"/api/v1/analytics/reports/{id}/run?{Period}&pageSize=50");
            run.StatusCode.ShouldBe(HttpStatusCode.OK, $"the MIS analyst running {id}: {await run.Content.ReadAsStringAsync(Ct)}");
        }

        // Doctors, nurses and cashiers have none of them.
        foreach (var user in new[] { HospitalServer.Users.Doctor, HospitalServer.Users.Nurse, HospitalServer.Users.Cashier })
        {
            var client = await server.SignInAsync(user);
            using var catalogue = await client.SendRawAsync(HttpMethod.Get, "/api/v1/analytics/reports");
            if (catalogue.StatusCode == HttpStatusCode.OK)
            {
                var listed = (await catalogue.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("reports").EnumerateArray().Select(r => r.GetProperty("id").GetString()).ToList();
                listed.ShouldNotContain(id => all.Contains(id!), $"{user} should not be offered any of them");
            }
            else
            {
                catalogue.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            }

            foreach (var id in all)
            {
                using var refused = await client.SendRawAsync(HttpMethod.Get, $"/api/v1/analytics/reports/{id}/run?{Period}");
                refused.StatusCode.ShouldBeOneOf([HttpStatusCode.Forbidden, HttpStatusCode.NotFound], $"{user} running {id}");
                await ReportDownloads.ShouldBeRefusedAsync(client, user, id, Period);
            }
        }
    }

    /// <summary>The receipts of the store as of <paramref name="day"/> at noon in India (the ledger of a test is written today).</summary>
    private async Task BackdateReceiptsAsync(Guid storeId, DateOnly day)
    {
        var at = new DateTimeOffset(day.ToDateTime(new TimeOnly(12, 0)), TimeSpan.FromHours(5.5));
        await using var scope = server.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<StockLedgerEntry>().IgnoreQueryFilters()
            .Where(e => e.StoreId == storeId && e.MovementType == StockMovementType.Grn)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.OccurredAt, at), Ct)).ShouldBeGreaterThan(0);
    }

    private async Task<Guid> NewVendorAsync(ApiClient admin) =>
        (await admin.PostAsync<JsonElement>("/api/v1/purchase/vendors", new SaveVendorRequest(
            $"VR-{SupplyStock.Letters(8)}", $"Report Distributors {SupplyStock.Letters(5)}", null, null, $"DL-{SupplyStock.Letters(8)}", server.Today.AddYears(2), null, null, null, null, 30, 4m, null, true, null)))
        .GetProperty("id").GetGuid();

    private static Task<PharmacySaleCreated> SellAsync(ApiClient seller, OwnMedicine medicine, Guid? patientId, decimal units, SalePayment[] payments) =>
        seller.PostAsync<PharmacySaleCreated>("/api/v1/pharmacy/sales/counter", new CounterSaleRequest(
            medicine.StoreId, patientId, patientId is null ? "Walk-in customer" : null, null, null, [new CounterSaleLine(medicine.ItemId, units, medicine.Batch.BatchId)], 0m, payments, false));

    /// <summary>One unit of the line goes back to the shelf; a refund that needs a second signature is approved by the accountant.</summary>
    private static async Task ReturnAsync(ApiClient pharmacist, ApiClient approver, Guid saleId, Guid saleItemId)
    {
        var path = $"/api/v1/pharmacy/sales/{saleId}/returns";
        using var response = await pharmacist.SendRawAsync(HttpMethod.Post, path, new SaleReturnRequest([new SaleReturnLine(saleItemId, 1m, true)], "One strip back"));
        if (response.StatusCode == HttpStatusCode.Accepted)
        {
            await MakerChecker.ApproveAsync(approver, await ApiClient.ReadAsync<ApprovalRequestDto>(response, HttpMethod.Post, path));
            return;
        }

        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
    }

    private static async Task<List<string?>> ListedAsync(ApiClient client) =>
        (await client.GetAsync<JsonElement>("/api/v1/analytics/reports")).GetProperty("reports").EnumerateArray().Select(r => r.GetProperty("id").GetString()).ToList();

    private static async Task<Run> RunAsync(ApiClient client, string reportId, string query) =>
        await client.GetAsync<Run>($"/api/v1/analytics/reports/{reportId}/run?{query}&pageSize=500");

    private sealed record Column(string Key, string Label);

    private sealed record Headline(string Key, JsonElement Value);

    private sealed record Run(List<Column> Columns, List<JsonElement[]> Rows, JsonElement[]? Totals, List<Headline> Summary)
    {
        private int Index(string key) => Columns.FindIndex(c => c.Key == key) is var i and >= 0 ? i : throw new InvalidOperationException($"No column {key}.");

        public decimal Money(JsonElement[] row, string key) => row[Index(key)].GetDecimal();

        public string? Text(JsonElement[] row, string key) => row[Index(key)].ValueKind == JsonValueKind.Null ? null : row[Index(key)].GetString();

        public decimal Total(string key) => Totals![Index(key)].ValueKind == JsonValueKind.Null ? 0m : Totals[Index(key)].GetDecimal();

        public decimal Figure(string key) => Summary.Single(f => f.Key == key).Value.GetDecimal();
    }
}
