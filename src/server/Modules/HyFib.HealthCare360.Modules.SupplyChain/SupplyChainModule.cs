using HyFib.HealthCare360.Modules.SupplyChain.Features.Adjustments;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Assets;
using HyFib.HealthCare360.Modules.SupplyChain.Features.ColdChain;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Indents;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Items;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Maintenance;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Purchase;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Receipts;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Reports;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Stock;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Stores;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Transfers;
using HyFib.HealthCare360.Modules.SupplyChain.Features.VendorAccounts;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Vendors;
using HyFib.HealthCare360.Modules.SupplyChain.Services;
using HyFib.HealthCare360.Platform.Numbering;

namespace HyFib.HealthCare360.Modules.SupplyChain;

public static class SupplyChainPermissions
{
    public const string ItemsManage = "inventory.items.manage";

    /// <summary>
    /// Approve a drug handled less strictly (no longer controlled or high-alert, or on a lower schedule), or an item taken
    /// off the cold chain, asked for by someone else who keeps the item master (<see cref="Services.DrugClassApprovals"/>).
    /// </summary>
    public const string DrugClassApprove = "inventory.drug_class.approve";
    public const string StockRead = "inventory.stock.read";
    public const string IndentsRaise = "inventory.indents.raise";

    /// <summary>
    /// Decide an indent, approve or reject it: apart from <see cref="IndentsIssue"/>, so that a department's own staff can
    /// issue the goods while someone else decides. Nothing is issued before the indent is approved.
    /// </summary>
    public const string IndentsApprove = "inventory.indents.approve";
    public const string IndentsIssue = "inventory.indents.issue";
    public const string Transfers = "inventory.transfers";
    public const string AdjustmentsApprove = "inventory.adjustments.approve";

    /// <summary>Approve a batch held on a recall released for use, asked for by someone else (<see cref="Services.RecallReleaseApprovals"/>).</summary>
    public const string RecallRelease = "inventory.recall.release";
    public const string Counts = "inventory.counts";
    public const string PurchaseManage = "purchase.manage";
    public const string PurchaseApprove = "purchase.approve";
    public const string GrnReceive = "purchase.grn.receive";

    /// <summary>
    /// Make purchase entries for the pharmacy: convert a purchase order, or enter a supplier's bill directly, without the
    /// rest of <see cref="GrnReceive"/> (returns to suppliers, debit notes) or the Purchase menu. Given to the pharmacist; the
    /// hospital gives it to the one administrator who shares the work, through a role of its own.
    /// </summary>
    public const string PurchaseEntry = "purchase.entry";

    /// <summary>Record payments to suppliers against purchase invoices, and what each supplier was owed when the books began (RPT-06).</summary>
    public const string PaymentsManage = "purchase.payments.manage";

    /// <summary>Checks a goods receipt against the supplier's invoice and posts it into stock: never the one who entered it.</summary>
    public const string GrnApprove = "purchase.grn.approve";
    /// <summary>Enter a cold-chain unit's temperature (the twice-daily register) and what was done about an excursion.</summary>
    public const string ColdChainRecord = "inventory.cold_chain.record";

    /// <summary>Set up a store's refrigerators and freezers, their allowed range and their data loggers' keys.</summary>
    public const string ColdChainManage = "inventory.cold_chain.manage";
    public const string AssetsRead = "assets.read";
    public const string AssetsManage = "assets.manage";
    public const string AssetsMaintenance = "assets.maintenance";

    /// <summary>Everyone who picks items or stores on a screen (indents, POs, GRNs, counts, transfers).</summary>
    internal static readonly string[] CatalogReaders =
        [ItemsManage, StockRead, IndentsRaise, IndentsApprove, IndentsIssue, Transfers, Counts, PurchaseManage, GrnReceive, PurchaseEntry];

    internal static readonly string[] VendorReaders = [PurchaseManage, PurchaseApprove, GrnReceive, PurchaseEntry, GrnApprove, AssetsManage, AssetsMaintenance, PaymentsManage];

    /// <summary>Whoever enters a supplier's bill as a goods receipt: the store, and the pharmacist for the pharmacy.</summary>
    internal static readonly string[] ReceiptMakers = [GrnReceive, PurchaseEntry];

    internal static readonly string[] AssetReaders = [AssetsRead, AssetsManage, AssetsMaintenance];

    internal static readonly string[] ColdChainReaders = [ColdChainRecord, ColdChainManage, StockRead];

    private static readonly string[] StoreStaff = [SystemRoles.StoreKeeper, SystemRoles.HospitalAdmin];
    private static readonly string[] Biomedical = [SystemRoles.BiomedicalEngineer, SystemRoles.HospitalAdmin];

    internal static IEnumerable<PermissionDefinition> All { get; } =
    [
        new(ItemsManage, "Inventory", "Maintain the item master, categories and stores", [.. StoreStaff, SystemRoles.PurchaseOfficer]),

        // The pharmacist decides whether a drug may be handled less strictly, or an item kept out of the cold chain; the store or
        // purchase officer asks.
        new(DrugClassApprove, "Inventory",
            "Approve a drug made less strictly handled (no longer controlled or high-alert, or a lower schedule) or an item taken off the cold chain (not your own)",
            [SystemRoles.Pharmacist, SystemRoles.HospitalAdmin]),
        new(StockRead, "Inventory", "View stock, batches, the stock ledger and inventory reports",
            [.. StoreStaff, SystemRoles.PurchaseOfficer, SystemRoles.Pharmacist]),

        // Every department indents; the pharmacy replenishes from the central store through indents too.
        new(IndentsRaise, "Inventory", "Raise indents (stock requests) to a store", [.. StoreStaff, SystemRoles.Nurse, SystemRoles.Pharmacist]),

        // Two permissions, so that a hospital can keep the decision with its administrators and let others issue. The store
        // keeper has both by default, as before they were two.
        new(IndentsApprove, "Inventory", "Approve or reject indents (stock requests) raised by someone else", StoreStaff),
        new(IndentsIssue, "Inventory", "Issue approved indents from a store, and short-close them", StoreStaff),

        // PH-04: pharmacies move stock between OP and IP pharmacy and back to the central store.
        new(Transfers, "Inventory", "Dispatch and receive stock transfers between stores", [.. StoreStaff, SystemRoles.Pharmacist]),
        new(AdjustmentsApprove, "Inventory", "Approve stock adjustments and write-offs (not your own)", [SystemRoles.HospitalAdmin]),

        // A recall is a patient-safety hold: the pharmacist decides when a recalled batch may be used again, and when a batch held
        // after a cold-chain excursion is.
        new(RecallRelease, "Inventory",
            "Approve a recalled batch, or a batch held after a cold-chain temperature excursion, released for use (not your own request)",
            [SystemRoles.Pharmacist, SystemRoles.HospitalAdmin]),
        new(Counts, "Inventory", "Run physical stock counts and raise stock adjustments", StoreStaff),
        new(PurchaseManage, "Purchase", "Vendors, purchase requisitions and purchase orders", [.. StoreStaff, SystemRoles.PurchaseOfficer]),
        new(PurchaseApprove, "Purchase", "Approve purchase requisitions and purchase orders", [SystemRoles.HospitalAdmin]),
        new(PaymentsManage, "Purchase", "Record payments to suppliers against purchase invoices and set suppliers' opening balances",
            [SystemRoles.Accountant, SystemRoles.PurchaseOfficer, SystemRoles.HospitalAdmin]),
        new(GrnReceive, "Purchase", "Receive goods against vendor invoices (GRN)", StoreStaff),
        new(PurchaseEntry, "Purchase", "Make purchase entries from the Pharmacy menu: convert a purchase order or enter a supplier's bill", [SystemRoles.Pharmacist]),

        // Maker-checker: the store keeper receives, someone else checks the receipt against the invoice and posts it.
        new(GrnApprove, "Purchase", "Check goods receipts against the supplier's invoice and post them into stock (not your own)",
            [SystemRoles.HospitalAdmin, SystemRoles.PurchaseOfficer]),

        // Whoever keeps a store with a refrigerator reads it twice a day: the pharmacy, the store and the wards' nurses (vaccines,
        // insulin kept on the ward).
        new(ColdChainRecord, "Inventory", "Record refrigerator and freezer temperatures and the action taken on an excursion",
            [.. StoreStaff, SystemRoles.Pharmacist, SystemRoles.Nurse]),
        new(ColdChainManage, "Inventory",
            "Set up refrigerators and freezers, their allowed temperatures and their data loggers; decide the batches an excursion held: usable (a second person approves) or discard",
            [.. StoreStaff, SystemRoles.Pharmacist]),

        // Ward staff must be able to see equipment and report breakdowns (AST-04).
        new(AssetsRead, "Assets", "View the asset register and report equipment breakdowns",
            [.. Biomedical, SystemRoles.StoreKeeper, SystemRoles.PurchaseOfficer, SystemRoles.Nurse]),
        new(AssetsManage, "Assets", "Register assets and contracts; decide condemnation and disposal", Biomedical),
        new(AssetsMaintenance, "Assets", "Preventive maintenance, breakdown tickets and calibration", Biomedical),
    ];
}

/// <summary>Inventory, stores, purchase, indents, vendors and asset management (SRS INV-01..08, AST-01..06).</summary>
public sealed class SupplyChainModule : IModule
{
    public string Name => "supplychain";

    public IEnumerable<PermissionDefinition> Permissions => SupplyChainPermissions.All;

    public IEnumerable<NumberSeriesDefinition> NumberSeries => SupplyChainNumberSeries.All;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<StockService>();
        services.AddScoped<DrugClassApprovals>();
        services.AddScoped<ItemPriceApprovals>();
        services.AddScoped<RecallReleaseApprovals>();
        services.AddScoped<ColdChainReleaseApprovals>();
        services.AddScoped<PurchaseService>();
        services.AddScoped<IGstPurchaseSource, GoodsReceiptGstSource>();
        services.AddScoped<GoodsReceiptService>();
        services.AddScoped<IndentService>();
        services.AddScoped<TransferService>();
        services.AddScoped<VendorAccountService>();
        services.AddScoped<VendorPaymentService>();
        services.AddScoped<IVendorAccountsSource, VendorAccountsDayBookSource>();

        // The day's goods receipts as purchases for Billing's Tally day book (Billing reads them without referencing this module).
        services.AddScoped<IPurchaseAccountsSource, PurchaseAccountsDayBookSource>();
        services.AddScoped<PharmacyStoreRegistration>();
        services.AddScoped<PharmacyStoreSupplySource>();
        services.AddScoped<IPharmacyStoreSupplySource>(sp => sp.GetRequiredService<PharmacyStoreSupplySource>());
        services.AddScoped<IGstReturnSource>(sp => sp.GetRequiredService<PharmacyStoreSupplySource>());
        services.AddScoped<AdjustmentService>();
        services.AddScoped<InventoryReportService>();
        services.AddScoped<AssetService>();
        services.AddScoped<MaintenanceService>();
        services.AddScoped<ColdChainService>();
        services.AddHostedService<AssetReminderJob>();
        services.AddHostedService<ColdChainJob>();
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        ItemEndpoints.Map(endpoints);
        ColdChainEndpoints.Map(endpoints);
        ColdStoragePlaceEndpoints.Map(endpoints);
        StoreEndpoints.Map(endpoints);
        StoreLevelEndpoints.Map(endpoints);
        StockEndpoints.Map(endpoints);
        InventoryReportEndpoints.Map(endpoints);
        IndentEndpoints.Map(endpoints);
        TransferEndpoints.Map(endpoints);
        AdjustmentEndpoints.Map(endpoints);
        VendorEndpoints.Map(endpoints);
        PurchaseEndpoints.Map(endpoints);
        VendorAccountEndpoints.Map(endpoints);
        VendorPaymentEndpoints.Map(endpoints);
        GoodsReceiptEndpoints.Map(endpoints);
        AssetEndpoints.Map(endpoints);
        MaintenanceEndpoints.Map(endpoints);
    }
}
