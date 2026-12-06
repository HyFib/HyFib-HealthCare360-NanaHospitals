namespace HyFib.HealthCare360.Modules.Tasks.Domain;

/// <summary>What the module knows about a kind of task: its title, who works it by default and how long it may take.</summary>
public sealed record TaskTypeDefinition(string Code, string Title, string? DefaultRole, int DefaultSlaMinutes);

/// <summary>The kinds of task the module opens by itself, and the manual one.</summary>
public static class TaskTypes
{
    public const string Manual = "manual";
    public const string OpdVitals = "opd.vitals";
    public const string OpdConsultation = "opd.consultation";
    public const string PharmacyDispense = "pharmacy.dispense";
    public const string BillingSettle = "billing.settle";
    public const string IpDischarge = "ip.discharge";

    public const string VisitSource = "patients.visit";
    public const string AdmissionSource = "inpatient.admission";

    public static IReadOnlyList<TaskTypeDefinition> All { get; } =
    [
        new(OpdVitals, "Record vitals", SystemRoles.Nurse, 15),
        new(OpdConsultation, "Consultation", SystemRoles.Doctor, 30),
        new(PharmacyDispense, "Dispense medicines", SystemRoles.Pharmacist, 15),
        new(BillingSettle, "Settle bill", SystemRoles.Cashier, 10),
        new(IpDischarge, "Complete the discharge", SystemRoles.Nurse, 120),
        new(Manual, "Task", null, 0),
    ];

    public static TaskTypeDefinition? Find(string? code) => All.FirstOrDefault(t => string.Equals(t.Code, code, StringComparison.Ordinal));

    public static string TitleOf(string code) => Find(code)?.Title ?? code;
}
