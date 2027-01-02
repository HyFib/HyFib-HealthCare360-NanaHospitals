namespace HyFib.HealthCare360.Modules.Billing;

/// <summary>
/// Billing, insurance and doctor-fee permissions (<c>&lt;area&gt;.&lt;resource&gt;.&lt;action&gt;</c>). The defaults keep
/// duties separate: counters create bills and collect money, while cancellations, discounts above a user's limit,
/// refunds, credit notes and doctor payouts are approved by accounts/administration.
/// </summary>
public static class BillingPermissions
{
    public const string ChargesRead = "billing.charges.read";
    public const string ChargesManage = "billing.charges.manage";
    public const string OpCreate = "billing.op.create";
    public const string IpManage = "billing.ip.manage";
    public const string BillsFinalize = "billing.bills.finalize";
    public const string BillsCancel = "billing.bills.cancel";
    public const string DiscountsApprove = "billing.discounts.approve";
    public const string PaymentsCollect = "billing.payments.collect";
    public const string RefundsRequest = "billing.refunds.request";
    public const string RefundsApprove = "billing.refunds.approve";
    public const string Deposits = "billing.deposits";
    public const string Shifts = "billing.shifts";
    public const string TariffsManage = "billing.tariffs.manage";
    public const string TallyExport = "billing.tally.export";
    public const string TallyConfigure = "billing.tally.configure";

    /// <summary>
    /// Gateway reconciliation (settlements, exceptions, recording missed online receipts, sending failed refunds again) and
    /// card and UPI terminal reconciliation (importing the acquirer's settlement reports, reviewing what does not match).
    /// </summary>
    public const string GatewayReconcile = "billing.gateway.reconcile";

    /// <summary>
    /// The e-invoice register (GST rule 48(4)): download a B2B tax invoice's e-invoice JSON for the portal, record the IRN
    /// it gave, and record its cancellation.
    /// </summary>
    public const string EInvoice = "billing.einvoice";

    /// <summary>
    /// Check the receipts of in-patient advances and send them to patients on WhatsApp, or hold them back. The hospital's
    /// administrators only (Nana Hospitals, 28 Dec 2026). Whoever took an advance does not check it.
    /// </summary>
    public const string AdvancesSend = "billing.advances.send";

    /// <summary>Read the GST returns: GSTR-1 (with the GSTN offline tool's JSON) and GSTR-3B of the facility's GSTIN.</summary>
    public const string GstReturns = "billing.gst.returns";

    public const string PayersManage = "insurance.payers.manage";
    public const string PoliciesManage = "insurance.policies.manage";
    public const string PreAuthManage = "insurance.preauth.manage";
    public const string ClaimsManage = "insurance.claims.manage";

    /// <summary>
    /// Approve an insurance write-off someone else asked for (the insurer's deductions on a settlement, or a rejected
    /// claim's unpaid balance) above <c>billing.claimWriteOff.approvalAbove</c> (MAKER-CHECKER.md, slice 12).
    /// </summary>
    public const string ClaimWriteOffApprove = "insurance.claims.writeoff.approve";
    public const string ShareRulesManage = "doctorfees.rules.manage";
    public const string PayoutsManage = "doctorfees.payouts.manage";

    private static readonly string[] Approvers = [SystemRoles.HospitalAdmin, SystemRoles.Accountant];

    internal static IEnumerable<PermissionDefinition> All { get; } =
    [
        new(ChargesRead, "Billing", "View charges, bills, receipts, IP accounts and billing reports",
            [SystemRoles.Billing, SystemRoles.Cashier, SystemRoles.InsuranceDesk, SystemRoles.Accountant, SystemRoles.HospitalAdmin]),
        new(ChargesManage, "Billing", "Post manual charges and cancel unbilled charges", [SystemRoles.Billing, SystemRoles.HospitalAdmin]),
        new(OpCreate, "Billing", "Create and edit draft OP bills (services, discounts within the user's limit)",
            [SystemRoles.Billing, SystemRoles.Cashier, SystemRoles.FrontOffice, SystemRoles.HospitalAdmin]),
        new(IpManage, "Billing", "Manage IP accounts: packages, interim and final bills, settlement",
            [SystemRoles.Billing, SystemRoles.InsuranceDesk, SystemRoles.HospitalAdmin]),
        new(BillsFinalize, "Billing", "Finalize bills (allocates the bill number)", [SystemRoles.Billing, SystemRoles.Cashier, SystemRoles.HospitalAdmin]),
        new(BillsCancel, "Billing", "Approve and perform the cancellation of finalized bills", Approvers),
        new(DiscountsApprove, "Billing", "Approve discounts above a user's limit, a stay moved to another kind of payer or billed on another plan than its payer's, a stay or an out-patient bill billed at a package, a visit's payer changed to another kind or a lower price, and discharges with dues; set discount limits", Approvers),
        new(PaymentsCollect, "Billing", "Collect payments, POS and payment-link payments, pay out approved refunds",
            [SystemRoles.Cashier, SystemRoles.Billing, SystemRoles.FrontOffice, SystemRoles.HospitalAdmin]),
        new(RefundsRequest, "Billing", "Request refunds, credit notes and write-offs, and ask to reverse money that did not move (a receipt not received, a refund not paid out)",
            [SystemRoles.Cashier, SystemRoles.Billing, SystemRoles.HospitalAdmin]),
        new(RefundsApprove, "Billing", "Approve refunds (the pharmacy's invoice cancellations and returns paying money out or writing stock off included), credit notes, write-offs, reversals of money that did not move, and card and UPI settlement reports withdrawn as imported in error, someone else asked for", Approvers),
        new(Deposits, "Billing", "Collect in-patient advances (deposits)", [SystemRoles.Cashier, SystemRoles.Billing, SystemRoles.HospitalAdmin]),
        new(AdvancesSend, "Billing", "Check the receipts of in-patient advances someone else took, and send them to patients on WhatsApp or hold them back",
            [SystemRoles.HospitalAdmin]),
        new(Shifts, "Billing", "Open and close cashier shifts; day-end collection report",
            [SystemRoles.Cashier, SystemRoles.Billing, SystemRoles.FrontOffice, SystemRoles.Accountant, SystemRoles.HospitalAdmin]),
        new(TariffsManage, "Billing", "Maintain tariff plans, prices and packages", [SystemRoles.Billing, SystemRoles.HospitalAdmin]),
        new(TallyExport, "Billing", "Post and export the Tally day book, mark it imported and reconcile it with Tally", Approvers),
        new(TallyConfigure, "Billing", "Set the Tally ledger names the day book posts to", Approvers),
        new(GatewayReconcile, "Billing",
            "Reconcile online, card and UPI payments with the gateway's and the acquirer's settlements: record missed receipts, send failed refunds again, resolve exceptions",
            Approvers),
        new(EInvoice, "Billing", "Keep the GST e-invoice register: the e-invoice JSON of B2B invoices, their IRNs (asked of the portal or recorded), IRN cancellations and e-way bills",
            [SystemRoles.Billing, SystemRoles.Accountant, SystemRoles.Pharmacist, SystemRoles.HospitalAdmin]),
        new(GstReturns, "Billing", "Read the GST returns of the facility's GSTIN: GSTR-1 with its GSTN offline-tool JSON, and GSTR-3B",
            [SystemRoles.Accountant, SystemRoles.HospitalAdmin]),
        new(PayersManage, "Insurance", "Maintain insurers, TPAs, corporates, schemes and non-payable items", [SystemRoles.InsuranceDesk, SystemRoles.HospitalAdmin]),
        new(PoliciesManage, "Insurance", "Record and verify patient insurance policies",
            [SystemRoles.InsuranceDesk, SystemRoles.Billing, SystemRoles.HospitalAdmin]),
        new(PreAuthManage, "Insurance", "Manage cashless pre-authorisations and enhancements", [SystemRoles.InsuranceDesk, SystemRoles.HospitalAdmin]),
        new(ClaimsManage, "Insurance", "Submit claims, record queries and settlements, view receivable ageing",
            [SystemRoles.InsuranceDesk, SystemRoles.Accountant, SystemRoles.HospitalAdmin]),
        new(ClaimWriteOffApprove, "Insurance",
            "Approve an insurance write-off someone else asked for: the insurer's deductions, or a rejected claim's unpaid balance", Approvers),
        new(ShareRulesManage, "Doctor fees", "Maintain doctor revenue-sharing rules", Approvers),
        new(PayoutsManage, "Doctor fees", "View accruals and statements; prepare, approve and pay doctor payouts", Approvers),
    ];
}
