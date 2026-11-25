namespace HyFib.HealthCare360.Modules.SpecialtyCare.Domain.BloodBank;

/// <summary>
/// A labelled blood component unit in inventory (BB-03..05). The status machine keeps unsafe units out of stock:
/// a unit leaves quarantine only when it is grouped, every TTI marker is non-reactive and a second officer has verified
/// those results, and it can never be reserved or issued once expired.
/// </summary>
public sealed class BloodComponent : AuditableEntity, IFacilityScoped
{
    public Guid FacilityId { get; set; }
    public Guid DonationId { get; set; }

    /// <summary>Donation bag number + component suffix ("NH26000123-R"); printed as a barcode.</summary>
    public string UnitNumber { get; set; } = string.Empty;

    public BloodComponentType ComponentType { get; set; }
    public BloodGroup BloodGroup { get; set; }
    public int VolumeMl { get; set; }
    public DateTimeOffset CollectedAt { get; set; }
    public DateTimeOffset PreparedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public BloodUnitStatus Status { get; set; }
    public TtiPanel Tti { get; set; } = new();
    public string? StorageLocation { get; set; }
    public Guid? ReservedForRequestId { get; set; }
    public DateTimeOffset? ReservedAt { get; set; }
    public DateTimeOffset? IssuedAt { get; set; }
    public DateTimeOffset? DiscardedAt { get; set; }
    public string? DiscardReason { get; set; }

    /// <summary>
    /// The transfusion reaction that put this unit on hold (<see cref="PlaceHold"/>): another unit of the same donation caused
    /// it, and what harmed that patient (bacteria, TRALI, the donor's plasma) may be in this unit too. The status is left
    /// alone, so quarantine still means screening is not complete; a held unit can no longer be reserved, cross-matched,
    /// issued or started, until a blood bank officer lifts the hold (<see cref="LiftHold"/>).
    /// </summary>
    public Guid? HoldReactionId { get; set; }

    public DateTimeOffset? HeldAt { get; set; }
    public string? HoldReason { get; set; }
    public DateTimeOffset? HoldLiftedAt { get; set; }

    /// <summary>
    /// The reaction whose hold a blood bank officer lifted (<see cref="LiftHold"/>): the link is kept, so that the reaction,
    /// closed later as implicating the donation, still reaches the unit (<see cref="ReactionHolds.Settle"/>), and a unit sent
    /// back from the ward afterwards is not restocked.
    /// </summary>
    public Guid? LiftedReactionId { get; set; }

    /// <summary>The shortest clinical reason a blood bank officer gives to lift a hold before the reaction is closed.</summary>
    public const int MinimumHoldReleaseReason = 10;

    public bool IsHeld => HoldReactionId is not null;

    /// <summary>On hold and still in the blood bank's hands or on the ward: a discarded or expired unit is no longer offered anyway.</summary>
    public bool IsOnHold => IsHeld && Status is not (BloodUnitStatus.Discarded or BloodUnitStatus.Expired);

    public bool IsExpiredAt(DateTimeOffset now) => now >= ExpiresAt;

    /// <summary>
    /// Holds a unit of the donation a reaction was reported against. A reservation is released (the request it was for is
    /// returned in <paramref name="releasedFromRequestId"/>). Returns false for a unit that is already held, discarded or
    /// expired. A unit whose hold an officer lifted earlier is held again.
    /// </summary>
    public bool PlaceHold(Guid reactionId, string reason, DateTimeOffset now, out Guid? releasedFromRequestId)
    {
        releasedFromRequestId = null;
        if (IsHeld || Status is BloodUnitStatus.Discarded or BloodUnitStatus.Expired)
        {
            return false;
        }

        if (Status == BloodUnitStatus.Reserved)
        {
            releasedFromRequestId = ReservedForRequestId;
            ReleaseReservation(now);
        }

        HoldReactionId = reactionId;
        HeldAt = now;
        HoldReason = reason.Trim();
        HoldLiftedAt = null;
        return true;
    }

    /// <summary>
    /// Lifts the hold, for a reason of at least <see cref="MinimumHoldReleaseReason"/> characters, keeping the reaction it was
    /// for (<see cref="LiftedReactionId"/>). Refused once that reaction was closed as implicating the donation
    /// (<paramref name="closedAs"/>, <see cref="TransfusionReaction.Implicates"/>): the unit is discarded, not released.
    /// </summary>
    public Result LiftHold(string reason, DateTimeOffset now, ReactionImputability? closedAs = null)
    {
        if (!IsHeld)
        {
            return Error.Rule("bloodbank.unit_not_on_hold", $"Unit {UnitNumber} is not on hold.");
        }

        if (closedAs is { } imputability && TransfusionReaction.Implicates(imputability))
        {
            return Error.Rule("bloodbank.reaction_implicates_unit",
                $"The reaction that put unit {UnitNumber} on hold was closed as {imputability}: its donation is implicated, so the hold is not lifted. The unit is discarded (from the ward, when it comes back).");
        }

        if ((reason?.Trim().Length ?? 0) < MinimumHoldReleaseReason)
        {
            return Error.Field("reason", $"Give the reason the hold is lifted (at least {MinimumHoldReleaseReason} characters).");
        }

        LiftedReactionId = HoldReactionId;
        HoldReactionId = null;
        HoldLiftedAt = now;
        return Result.Success();
    }

    /// <summary>
    /// Keeps the unit held for another reaction to its donation that is still open, when the one holding it closes as not
    /// implicating the donation (<see cref="ReactionHolds.Settle"/>).
    /// </summary>
    public void MoveHold(Guid reactionId)
    {
        if (IsHeld)
        {
            HoldReactionId = reactionId;
        }
    }

    /// <summary>The unit is not on hold (<see cref="HoldReactionId"/>): checked before it is reserved, cross-matched or issued.</summary>
    public Result EnsureUsable()
    {
        if (!IsHeld)
        {
            return Result.Success();
        }

        return Error.Rule("bloodbank.unit_on_hold",
            $"Unit {UnitNumber} is on hold: another unit of the same donation caused a transfusion reaction. It is not reserved, cross-matched or issued until a blood bank officer lifts the hold.");
    }

    public bool IsInStock => Status is BloodUnitStatus.Quarantine or BloodUnitStatus.Available or BloodUnitStatus.Reserved;

    public static BloodComponent Prepare(Donation donation, BloodComponentType type, int? volumeMl, string? storageLocation, DateTimeOffset now) => new()
    {
        FacilityId = donation.FacilityId,
        DonationId = donation.Id,
        UnitNumber = $"{donation.BagNumber}-{ComponentShelfLife.Suffix(type)}",
        ComponentType = type,
        BloodGroup = donation.BloodGroup,
        VolumeMl = volumeMl ?? ComponentShelfLife.DefaultVolumeMl(type, donation.VolumeMl),
        CollectedAt = donation.CollectedAt,
        PreparedAt = now,
        ExpiresAt = ComponentShelfLife.ExpiryFor(type, donation.CollectedAt),
        Status = BloodUnitStatus.Quarantine,
        Tti = donation.Tti with { },
        StorageLocation = storageLocation,
    };

    /// <summary>Grouped with every marker non-reactive, and still in quarantine until the results are verified.</summary>
    public bool AwaitingVerification => Status == BloodUnitStatus.Quarantine && Tti.AllNonReactive && BloodCompatibility.IsKnown(BloodGroup);

    /// <summary>
    /// Copies the donation's lab results. Any reactive marker discards the unit at once; results that clear it leave it in
    /// quarantine, awaiting verification (<see cref="Release"/>).
    /// </summary>
    public void ApplyLabResults(BloodGroup group, TtiPanel tti, DateTimeOffset now)
    {
        if (Status != BloodUnitStatus.Quarantine)
        {
            return;
        }

        BloodGroup = group;
        Tti = tti with { };
        if (tti.AnyReactive)
        {
            MarkDiscarded($"Reactive TTI screen: {string.Join(", ", tti.ReactiveMarkers)}", now);
        }
    }

    /// <summary>
    /// Releases the unit to stock once the donation's results are verified: only a unit grouped with every marker
    /// non-reactive leaves quarantine (an expired one goes to expired).
    /// </summary>
    public void Release(DateTimeOffset now)
    {
        if (AwaitingVerification)
        {
            Status = IsExpiredAt(now) ? BloodUnitStatus.Expired : BloodUnitStatus.Available;
        }
    }

    public Result Reserve(Guid requestId, DateTimeOffset now)
    {
        var usable = EnsureUsable();
        if (usable.IsFailure)
        {
            return usable;
        }

        if (IsExpiredAt(now))
        {
            return Error.Rule("bloodbank.unit_expired", $"Unit {UnitNumber} has expired.");
        }

        if (Status == BloodUnitStatus.Reserved && ReservedForRequestId == requestId)
        {
            return Result.Success();
        }

        if (Status != BloodUnitStatus.Available)
        {
            return Error.Rule("bloodbank.unit_unavailable", $"Unit {UnitNumber} is {Status.ToString().ToLowerInvariant()}, not available.");
        }

        Status = BloodUnitStatus.Reserved;
        ReservedForRequestId = requestId;
        ReservedAt = now;
        return Result.Success();
    }

    public void ReleaseReservation(DateTimeOffset now)
    {
        if (Status != BloodUnitStatus.Reserved)
        {
            return;
        }

        Status = IsExpiredAt(now) ? BloodUnitStatus.Expired : BloodUnitStatus.Available;
        ReservedForRequestId = null;
        ReservedAt = null;
    }

    /// <summary>Hands the unit over for transfusion. Compatibility is checked by <see cref="IssueCompatibility"/> before this.</summary>
    public Result Issue(Guid requestId, DateTimeOffset now)
    {
        var usable = EnsureUsable();
        if (usable.IsFailure)
        {
            return usable;
        }

        if (IsExpiredAt(now))
        {
            return Error.Rule("bloodbank.unit_expired", $"Unit {UnitNumber} has expired and must not be transfused.");
        }

        if (!Tti.AllNonReactive)
        {
            return Error.Rule("bloodbank.unit_not_screened", $"Unit {UnitNumber} has not cleared TTI screening.");
        }

        var reservedForOther = Status == BloodUnitStatus.Reserved && ReservedForRequestId != requestId;
        if (reservedForOther || Status is not (BloodUnitStatus.Available or BloodUnitStatus.Reserved))
        {
            return Error.Rule("bloodbank.unit_unavailable", $"Unit {UnitNumber} cannot be issued for this request ({Status.ToString().ToLowerInvariant()}).");
        }

        Status = BloodUnitStatus.Issued;
        ReservedForRequestId = requestId;
        IssuedAt = now;
        return Result.Success();
    }

    /// <summary>
    /// A returned unit goes back to stock only if <see cref="ColdChain.CanRestock"/> allows it; otherwise it is
    /// discarded, because its storage temperature can no longer be guaranteed.
    /// </summary>
    public Result Return(DateTimeOffset issuedAt, DateTimeOffset returnedAt, bool temperatureMaintained)
    {
        if (Status != BloodUnitStatus.Issued)
        {
            return Error.Rule("bloodbank.unit_not_issued", $"Unit {UnitNumber} is not issued.");
        }

        var restock = ColdChain.CanRestock(ComponentType, issuedAt, returnedAt, temperatureMaintained);
        if (restock.IsSuccess && !IsExpiredAt(returnedAt))
        {
            Status = BloodUnitStatus.Available;
            ReservedForRequestId = null;
            ReservedAt = null;
            IssuedAt = null;
        }
        else
        {
            MarkDiscarded(restock.Error?.Message ?? "Expired while issued.", returnedAt);
        }

        return Result.Success();
    }

    /// <summary>
    /// A unit sent back from the ward that must not go back to stock, whatever the cold chain: the unit a transfusion reaction
    /// was reported to, or one whose donation a closed reaction implicated. It is discarded for <paramref name="reason"/>.
    /// </summary>
    public Result DiscardReturned(string reason, DateTimeOffset returnedAt)
    {
        if (Status != BloodUnitStatus.Issued)
        {
            return Error.Rule("bloodbank.unit_not_issued", $"Unit {UnitNumber} is not issued.");
        }

        MarkDiscarded(reason, returnedAt);
        return Result.Success();
    }

    /// <summary>Removes an in-stock unit (broken bag, haemolysis, clots, failed QC). Issued units are handled by <see cref="Return"/>.</summary>
    public Result Discard(string reason, DateTimeOffset now)
    {
        if (!IsInStock && Status != BloodUnitStatus.Expired)
        {
            return Error.Rule("bloodbank.unit_not_in_stock", $"Unit {UnitNumber} is {Status.ToString().ToLowerInvariant()} and cannot be discarded.");
        }

        MarkDiscarded(reason, now);
        return Result.Success();
    }

    private void MarkDiscarded(string reason, DateTimeOffset now)
    {
        Status = BloodUnitStatus.Discarded;
        ReservedForRequestId = null;
        ReservedAt = null;
        DiscardedAt = now;
        DiscardReason = reason.Trim();
    }

    /// <summary>Used by the daily expiry job; returns true when the unit changed.</summary>
    public bool MarkExpiredIfDue(DateTimeOffset now)
    {
        if (!IsInStock || !IsExpiredAt(now))
        {
            return false;
        }

        Status = BloodUnitStatus.Expired;
        ReservedForRequestId = null;
        ReservedAt = null;
        return true;
    }
}
