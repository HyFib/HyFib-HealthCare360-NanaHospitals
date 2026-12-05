using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Services.EventHandlers;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.Billing.Services;

/// <summary>What a merge of two patient records does with each record of Billing's that names a patient (<see cref="IPatientMergeMap"/>).</summary>
internal sealed class BillingPatientMergeMap : IPatientMergeMap
{
    public void Describe(PatientMergeMap map) =>
        map
            .Moves<Bill>(nameof(Bill.PatientId), typeof(PatientsMergedHandler))
            .Moves<Charge>(nameof(Charge.PatientId), typeof(PatientsMergedHandler))
            .Moves<ChargeRefusal>(nameof(ChargeRefusal.PatientId), typeof(PatientsMergedHandler))
            .Moves<CreditNote>(nameof(CreditNote.PatientId), typeof(PatientsMergedHandler))
            .Moves<DebitNote>(nameof(DebitNote.PatientId), typeof(PatientsMergedHandler))
            .Moves<DiscountApproval>(nameof(DiscountApproval.PatientId), typeof(PatientsMergedHandler))
            .Moves<DoctorFeeAccrual>(nameof(DoctorFeeAccrual.PatientId), typeof(PatientsMergedHandler))
            .Moves<GatewayOrder>(nameof(GatewayOrder.PatientId), typeof(PatientsMergedHandler))
            .Moves<InsuranceClaim>(nameof(InsuranceClaim.PatientId), typeof(PatientsMergedHandler))
            .Moves<IpAccount>(nameof(IpAccount.PatientId), typeof(PatientsMergedHandler))
            .Moves<PatientAdvance>(nameof(PatientAdvance.PatientId), typeof(PatientsMergedHandler))
            .Moves<PatientPolicy>(nameof(PatientPolicy.PatientId), typeof(PatientsMergedHandler))
            .Moves<PaymentDispute>(nameof(PaymentDispute.PatientId), typeof(PatientsMergedHandler))
            .Moves<PosTransaction>(nameof(PosTransaction.PatientId), typeof(PatientsMergedHandler))
            .Moves<PreAuthorization>(nameof(PreAuthorization.PatientId), typeof(PatientsMergedHandler))
            .Moves<Receipt>(nameof(Receipt.PatientId), typeof(PatientsMergedHandler))
            .Moves<ReceiptReversal>(nameof(ReceiptReversal.PatientId), typeof(PatientsMergedHandler))
            .Moves<Refund>(nameof(Refund.PatientId), typeof(PatientsMergedHandler))
            .Moves<RefundReversal>(nameof(RefundReversal.PatientId), typeof(PatientsMergedHandler));
}
