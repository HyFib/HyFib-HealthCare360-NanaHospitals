namespace HyFib.HealthCare360.Modules.Billing.Domain;

/// <summary>
/// Which of a visit's services an OP bill holds. The hospital bills the consultation and the investigations apart (Nana
/// Hospitals, 23 Dec 2026): two bills, each with its own number, payment, cancellation and refund.
/// </summary>
public enum OpBillKind
{
    /// <summary>
    /// All of them on one bill: a bill at a package, whose price covers services of both kinds; one under a payer's
    /// pre-authorisation, which is one approval and one claim; and every bill drafted before the two were billed apart. An
    /// in-patient bill is always whole.
    /// </summary>
    Whole = 0,

    /// <summary>The consultation, and whatever is no investigation: registration, procedures, physiotherapy, consumables.</summary>
    Consultation,

    /// <summary>Laboratory, radiology and cardiology tests.</summary>
    Investigation,
}

/// <summary>Which OP bill of its visit each service goes on.</summary>
public static class OpBillKinds
{
    public static OpBillKind For(ServiceCategory category) => category is ServiceCategory.Laboratory or ServiceCategory.Radiology or ServiceCategory.Cardiology
        ? OpBillKind.Investigation
        : OpBillKind.Consultation;

    /// <summary>Whether an OP bill on these terms is billed apart, or whole (<see cref="OpBillKind.Whole"/>).</summary>
    public static bool BilledApart(BillPayerTerms terms, Guid? packageId)
    {
        ArgumentNullException.ThrowIfNull(terms);
        return packageId is null && terms.PreAuthorizationId is null;
    }
}
