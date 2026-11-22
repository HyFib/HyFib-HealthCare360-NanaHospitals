namespace HyFib.HealthCare360.Modules.SpecialtyCare.Domain.BloodBank;

/// <summary>What becomes of a unit of the donation when the reaction that held it, or that its hold was lifted from, closes.</summary>
public enum HoldSettlement
{
    /// <summary>Nothing changes: held on the ward (discarded when it comes back), already free, or held for another reaction.</summary>
    Unchanged,

    /// <summary>In stock, and the donation is implicated: discarded.</summary>
    Discard,

    /// <summary>Lifted earlier and issued since, and the donation is implicated: held again, so it is not started, and discarded when it comes back.</summary>
    HoldAgain,

    /// <summary>Not implicated, but another reaction to the donation is still open: held for that one.</summary>
    MoveToOpenReaction,

    /// <summary>Not implicated, and no other reaction to the donation is open: the hold is lifted.</summary>
    Lift,
}

/// <summary>
/// The other units of a donation a reaction put on hold, when the blood bank closes the reaction. Closed as possibly,
/// probably or definitely caused by the transfusion (<see cref="TransfusionReaction.Implicates"/>), the donation is
/// implicated: every unit still in stock is discarded, whether it is held or an officer lifted its hold; one on the ward
/// stays held (held again if its hold was lifted), so it is not started, and is discarded when it comes back. Closed as
/// unlikely or excluded, the units it holds are released, unless another reaction to the same donation is still open,
/// which then holds them; a unit already lifted is left as it is.
/// </summary>
public static class ReactionHolds
{
    public static HoldSettlement Settle(BloodComponent unit, Guid reactionId, bool implicates, bool anotherReactionOpen)
    {
        ArgumentNullException.ThrowIfNull(unit);
        if (implicates)
        {
            return unit.IsInStock ? HoldSettlement.Discard
                : unit.Status == BloodUnitStatus.Issued && !unit.IsHeld ? HoldSettlement.HoldAgain
                : HoldSettlement.Unchanged;
        }

        return unit.HoldReactionId != reactionId ? HoldSettlement.Unchanged
            : anotherReactionOpen ? HoldSettlement.MoveToOpenReaction
            : HoldSettlement.Lift;
    }
}
