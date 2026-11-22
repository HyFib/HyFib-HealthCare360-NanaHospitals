using HyFib.HealthCare360.Modules.Patients.Domain;

namespace HyFib.HealthCare360.Modules.SpecialtyCare.Services;

/// <summary>
/// What the ward, the blood bank and the requesting doctor are told of a unit already issued from a donation another unit of
/// which caused a transfusion reaction. The ward's and the blood bank's notices go to every holder of the permission in the
/// facility, so they name the patient by UHID only (they are not given the name at all); the requesting doctor's own notice
/// may carry the name, as the restricted initials for a restricted (VIP) patient (<see cref="PatientNames.Restricted"/>).
/// A unit being transfused is stopped; one not yet started is not started. Either way the bag goes back to the blood bank.
/// </summary>
internal static class SiblingRecallNotices
{
    public const string BloodBankTitle = "Recall a blood unit from the ward";

    public static string WardTitle(bool transfusing) => transfusing ? "Stop this blood transfusion" : "Do not give this blood unit";

    /// <summary>The ward's notice (holders of <c>bloodbank.transfuse</c>): the patient by UHID only.</summary>
    public static string Ward(string unitNumber, string uhid, string reactionUnitNumber, bool transfusing) =>
        $"Unit {unitNumber} for patient {uhid} {State(transfusing)}. It is from the same donation as unit {reactionUnitNumber}, which caused a transfusion reaction. {Action(transfusing)}";

    /// <summary>The blood bank's notice (holders of <c>bloodbank.units.issue</c>): the patient by UHID only.</summary>
    public static string BloodBank(string unitNumber, string uhid, string reactionUnitNumber, bool transfusing) =>
        $"Unit {unitNumber}, issued for patient {uhid}, {State(transfusing)}; unit {reactionUnitNumber} of the same donation caused a transfusion reaction. Recall it from the ward.";

    /// <summary>The requesting doctor's own notice: the patient's name, or the restricted initials for a restricted patient, and the UHID.</summary>
    public static string Doctor(string unitNumber, string uhid, string fullName, bool restricted, string reactionUnitNumber, bool transfusing) =>
        $"Unit {unitNumber} for {(restricted ? PatientNames.Restricted(fullName) : fullName)} ({uhid}) {State(transfusing)}. It is from the same donation as unit {reactionUnitNumber}, which caused a transfusion reaction. {Action(transfusing)}";

    private static string State(bool transfusing) => transfusing ? "is being transfused now" : "is on the ward, not yet transfused";

    private static string Action(bool transfusing) => transfusing
        ? "Its transfusion is marked stopped in the record: stop the bag now, assess the patient, and return the bag to the blood bank."
        : "Do not start it; return it to the blood bank.";
}
