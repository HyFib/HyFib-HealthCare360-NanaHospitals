using HyFib.HealthCare360.Modules.SupplyChain.Domain;

namespace HyFib.HealthCare360.Modules.Pharmacy.Domain;

public enum MedicalCampStatus
{
    /// <summary>Planned or running: medicines are issued to it and what comes back unused is taken back.</summary>
    Open = 0,

    /// <summary>Over: its issues and returns are final and only its reports read it.</summary>
    Closed,

    /// <summary>Did not take place; nothing was left issued to it.</summary>
    Cancelled,
}

/// <summary>
/// A medical camp the hospital holds away from its premises (a village health camp, a school screening, an eye camp), where
/// medicines are given free of cost. The pharmacy records the camp, issues medicines to it from a pharmacy store
/// (<see cref="CampIssue"/>), earliest expiry first, and takes back what comes home unused. Nothing is billed or sold: the
/// stock leaves at cost, and the camp reports show what each camp gave out and what it cost.
/// </summary>
public sealed class MedicalCamp : AuditableEntity, IFacilityScoped
{
    public Guid FacilityId { get; set; }
    public string Number { get; set; } = string.Empty;

    /// <summary>What the camp is called ("Free eye camp, Andipatti").</summary>
    public string Name { get; private set; } = string.Empty;

    /// <summary>The day the camp is held (IST).</summary>
    public DateOnly CampDate { get; private set; }

    /// <summary>Where it is held: village, school or hall.</summary>
    public string Place { get; private set; } = string.Empty;

    /// <summary>Who organises or sponsors it (a trust, a panchayat, a company's CSR), when not the hospital alone.</summary>
    public string? Organiser { get; private set; }

    /// <summary>The doctor in charge at the camp.</summary>
    public string? DoctorName { get; private set; }

    /// <summary>The pharmacy store its medicines go out from, offered first on its issues.</summary>
    public Guid StoreId { get; private set; }

    /// <summary>
    /// How many people the camp saw, as staff counted them: written when it is closed (or before). It may be more than the
    /// people recorded by name (<see cref="CampVisitor"/>), never fewer: read it through <see cref="CountSeen"/>.
    /// </summary>
    public int? PeopleSeen { get; private set; }

    public string? Notes { get; private set; }
    public MedicalCampStatus Status { get; private set; }
    public DateTimeOffset? ClosedAt { get; private set; }
    public Guid? ClosedByUserId { get; private set; }
    public string? CancelReason { get; private set; }

    /// <summary>
    /// When medicines last went to the camp or came back: every issue and return touches it, so a close or a cancellation
    /// made at the same moment conflicts with it instead of passing it by.
    /// </summary>
    public DateTimeOffset? LastMovedAt { get; private set; }

    public bool IsOpen => Status == MedicalCampStatus.Open;

    public static MedicalCamp Plan(string number, string name, DateOnly campDate, string place, string? organiser, string? doctorName, Guid storeId, int? peopleSeen, string? notes)
    {
        var camp = new MedicalCamp { Number = number };
        camp.Set(name, campDate, place, organiser, doctorName, storeId, peopleSeen, notes);
        return camp;
    }

    /// <summary>Changes the camp's details while it is open; a closed or cancelled camp is a record and stays as it was.</summary>
    public Result Update(string name, DateOnly campDate, string place, string? organiser, string? doctorName, Guid storeId, int? peopleSeen, string? notes)
    {
        if (!IsOpen)
        {
            return Closed();
        }

        Set(name, campDate, place, organiser, doctorName, storeId, peopleSeen, notes);
        return Result.Success();
    }

    /// <summary>Whether medicines may be issued to the camp or taken back from it.</summary>
    public Result EnsureOpen() => IsOpen ? Result.Success() : Closed();

    /// <summary>Medicines went to the camp or came back now (<see cref="LastMovedAt"/>).</summary>
    public Result RecordMovement(DateTimeOffset now)
    {
        if (!IsOpen)
        {
            return Closed();
        }

        LastMovedAt = now;
        return Result.Success();
    }

    /// <summary>
    /// How many people a camp saw: the count staff wrote, or the people recorded by name when those are more (or no count was
    /// written). Null when it has neither. A camp kept with only a count, from before people were recorded, keeps that count.
    /// </summary>
    public static int? CountSeen(int? counted, int recorded) => recorded > (counted ?? 0) ? recorded : counted;

    /// <summary>
    /// Closes the camp: its issues and what came back are then final, and no one is added to the people recorded at it
    /// (<paramref name="recorded"/> of them). Unused medicines are taken back before closing; whatever is still out counts as
    /// given at the camp. The count of people seen is never fewer than those recorded; without one, it is theirs.
    /// </summary>
    public Result Close(int? peopleSeen, int recorded, Guid? userId, DateTimeOffset now)
    {
        if (!IsOpen)
        {
            return Closed();
        }

        if (peopleSeen is < 0)
        {
            return Error.Field("peopleSeen", "The number of people seen cannot be negative.");
        }

        if (peopleSeen < recorded)
        {
            return Error.Field("peopleSeen",
                $"{recorded} {(recorded == 1 ? "person is" : "people are")} recorded at this camp, so the number seen cannot be less. Leave it empty to use {recorded}.");
        }

        PeopleSeen = CountSeen(peopleSeen ?? PeopleSeen, recorded);
        Status = MedicalCampStatus.Closed;
        ClosedAt = now;
        ClosedByUserId = userId;
        return Result.Success();
    }

    /// <summary>
    /// Cancels a camp that did not take place. Only while nothing is left issued to it (<paramref name="netIssued"/>, issued less
    /// returned): medicines already sent are taken back first, so the stock is whole again. Nor while people are recorded at it
    /// (<paramref name="recorded"/>): it took place.
    /// </summary>
    public Result Cancel(string reason, decimal netIssued, int recorded, Guid? userId, DateTimeOffset now)
    {
        if (!IsOpen)
        {
            return Closed();
        }

        if (netIssued > 0)
        {
            return Error.Rule("camp.has_issues",
                $"Medicines are still issued to camp {Number}: take back what was not given out first. A camp that took place is closed, not cancelled.");
        }

        if (recorded > 0)
        {
            return Error.Rule("camp.has_visitors",
                $"{recorded} {(recorded == 1 ? "person is" : "people are")} recorded at camp {Number}: a camp that took place is closed, not cancelled.");
        }

        Status = MedicalCampStatus.Cancelled;
        CancelReason = reason.Trim();
        ClosedAt = now;
        ClosedByUserId = userId;
        return Result.Success();
    }

    private Error Closed() => Error.Rule("camp.closed", $"Camp {Number} is {(Status == MedicalCampStatus.Closed ? "closed" : "cancelled")}: its issues and returns are final.");

    private void Set(string name, DateOnly campDate, string place, string? organiser, string? doctorName, Guid storeId, int? peopleSeen, string? notes)
    {
        Name = name.Trim();
        CampDate = campDate;
        Place = place.Trim();
        Organiser = Clean(organiser);
        DoctorName = Clean(doctorName);
        StoreId = storeId;
        PeopleSeen = peopleSeen;
        Notes = Clean(notes);
    }

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}

/// <summary>
/// Medicines sent from a pharmacy store to a <see cref="MedicalCamp"/>, free of cost (no bill, no sale): the camp's kit taken out
/// in the morning, or a top-up during the day. FEFO picks the batches. Each line keeps its batch, cost, MRP and GST rate as they
/// were when it left, so the camp reports value it at cost and show the GST paid on what was given away. Unused medicines come
/// back into the same batch (<see cref="ReturnLine"/>) while the camp is open.
/// </summary>
public sealed class CampIssue : AuditableEntity, IFacilityScoped
{
    public Guid FacilityId { get; set; }
    public string Number { get; set; } = string.Empty;
    public Guid CampId { get; set; }
    public Guid StoreId { get; set; }
    public DateTimeOffset IssuedAt { get; set; }
    public Guid? IssuedByUserId { get; set; }

    /// <summary>Who the medicines were handed to or what they are for ("Camp kit", "Given to the camp nurse").</summary>
    public string? Remarks { get; set; }

    /// <summary>
    /// The pharmacy's own GSTIN in force on the day of issue (<see cref="PharmacyGstRegistration"/>), when the goods left a
    /// store under it: the input tax the pharmacy took on them is then the pharmacy's to deal with, not the hospital's. No
    /// invoice is made either way; null when the hospital's GSTIN applied.
    /// </summary>
    public string? SellerGstin { get; set; }

    /// <summary>Touched by every return so two returns of one line cannot both succeed.</summary>
    public DateTimeOffset? LastReturnedAt { get; private set; }

    public List<CampIssueLine> Lines { get; set; } = [];

    /// <summary>What went out, at cost.</summary>
    public decimal CostValue => Lines.Sum(l => l.CostValue);

    /// <summary>What went out, at MRP: what the patients would have paid.</summary>
    public decimal MrpValue => Lines.Sum(l => l.MrpValue);

    /// <summary>Takes back part of a line, unused, into its batch.</summary>
    public Result ReturnLine(Guid lineId, decimal quantity, DateTimeOffset now)
    {
        var line = Lines.FirstOrDefault(l => l.Id == lineId);
        if (line is null)
        {
            return Error.NotFound(nameof(CampIssueLine), lineId);
        }

        if (quantity <= 0 || quantity > line.OutstandingQuantity)
        {
            return Error.Rule("camp_return.exceeds_issued", $"{line.ItemName}: at most {StockErrors.Format(line.OutstandingQuantity)} can be taken back.");
        }

        line.ReturnedQuantity += quantity;
        LastReturnedAt = now;
        return Result.Success();
    }
}

/// <summary>One batch sent to a camp; in the audit trail with its issue (what went, and what came back).</summary>
[AuditedWithParent]
public sealed class CampIssueLine : Entity
{
    public Guid CampIssueId { get; set; }
    public Guid ItemId { get; set; }
    public string ItemName { get; set; } = string.Empty;
    public string? HsnCode { get; set; }
    public Guid BatchId { get; set; }
    public string BatchNumber { get; set; } = string.Empty;
    public DateOnly? ExpiryDate { get; set; }
    public decimal Quantity { get; set; }

    /// <summary>Taken back unused into the batch.</summary>
    public decimal ReturnedQuantity { get; internal set; }

    /// <summary>The batch's cost a base unit, before GST (what the store values it at).</summary>
    public decimal UnitCost { get; set; }

    public decimal UnitMrp { get; set; }

    /// <summary>The item's GST rate on the day of issue.</summary>
    public decimal GstRate { get; set; }

    /// <summary>Still at the camp: issued less taken back, which the camp gave out once it is closed.</summary>
    public decimal OutstandingQuantity => Quantity - ReturnedQuantity;

    public decimal CostValue => Money.Round(OutstandingQuantity * UnitCost);

    public decimal MrpValue => Money.Round(OutstandingQuantity * UnitMrp);

    /// <summary>The GST on what was given out at cost: the input tax paid on it (CGST Act s.17(5)(h) for goods given away free).</summary>
    public decimal InputGst => CampMedicines.InputGst(OutstandingQuantity * UnitCost, GstRate);
}

/// <summary>The rules of medicines given free at a camp.</summary>
public static class CampMedicines
{
    /// <summary>
    /// A medicine that is entered in a statutory register against a named patient and prescriber (Schedule H1 or X, or a
    /// controlled drug) is not given out at a camp: it is dispensed at the counter on a prescription.
    /// </summary>
    public static Error? Refusal(string itemName, DrugSchedule schedule, bool isControlled) =>
        Item.NeedsRegister(schedule, isControlled)
            ? Error.Rule("camp.register_item",
                $"{itemName} is a Schedule {schedule} or controlled medicine, entered in the drug register against a named patient and prescriber: it is not issued to a camp. Dispense it at the counter on a prescription.")
            : null;

    /// <summary>GST at <paramref name="rate"/>% on a cost of <paramref name="cost"/>, rounded to the paisa.</summary>
    public static decimal InputGst(decimal cost, decimal rate) => Money.Round(cost * rate / 100m);
}
