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

    /// <summary>
    /// On the ward and held for another reaction to the donation still open, and the donation is implicated: held for the
    /// reaction that implicates it, so closing the other one as not related can no longer lift it.
    /// </summary>
    HoldForImplicatingReaction,

    /// <summary>Not implicated, but another reaction to the donation is still open: held for that one.</summary>
    MoveToOpenReaction,

    /// <summary>Not implicated, and no other reaction to the donation is open: the hold is lifted.</summary>
    Lift,
}

/// <summary>
/// The other units of a donation, when the blood bank closes a reaction to one of them. Closed as possibly, probably or
/// definitely caused by the transfusion (<see cref="TransfusionReaction.Implicates"/>), the donation is implicated: every
/// one of its units is settled, whatever reaction held it or its hold was lifted from (the service reads them by donation),
/// so a unit lifted from one reaction and held, then lifted, for another is not missed. Every unit still in stock is
/// discarded; one on the ward ends held for the implicating reaction (held again if its hold was lifted, moved to it if
/// another reaction still holds it), so it is not started, its hold is never lifted, and it is discarded when it comes back.
/// Closed as unlikely or excluded, the units it holds are released, unless another reaction to the same donation is still
/// open, which then holds them; a unit already lifted is left as it is.
/// </summary>
public static class ReactionHolds
{
    public static HoldSettlement Settle(BloodComponent unit, Guid reactionId, bool implicates, bool anotherReactionOpen)
    {
        ArgumentNullException.ThrowIfNull(unit);
        if (implicates)
        {
            return unit.IsInStock ? HoldSettlement.Discard
                : unit.Status != BloodUnitStatus.Issued ? HoldSettlement.Unchanged
                : !unit.IsHeld ? HoldSettlement.HoldAgain
                : unit.HoldReactionId != reactionId ? HoldSettlement.HoldForImplicatingReaction
                : HoldSettlement.Unchanged;
        }

        return unit.HoldReactionId != reactionId ? HoldSettlement.Unchanged
            : anotherReactionOpen ? HoldSettlement.MoveToOpenReaction
            : HoldSettlement.Lift;
    }
}
