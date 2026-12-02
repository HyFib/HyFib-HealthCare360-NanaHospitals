using HyFib.HealthCare360.Modules.SupplyChain.Services;

namespace HyFib.HealthCare360.Modules.SupplyChain.Tests;

/// <summary>
/// Taking an item off the cold chain waits for a second person (SC-8), as a drug handled less strictly does: off it, the
/// item's stock is no longer held when its refrigerator goes out of range. Before, one person could untick it, and stock a
/// temperature excursion spoiled went on being issued.
/// </summary>
public sealed class ColdChainClassTests
{
    private static readonly DrugSafetyClass Insulin = new(DrugSchedule.H, IsControlled: false, IsHighAlert: true, IsColdChain: true);

    [Fact]
    public void Taking_an_item_off_the_cold_chain_handles_it_less_strictly()
    {
        Insulin.IsWeakenedBy(Insulin with { IsColdChain = false }).ShouldBeTrue();
        (Insulin with { IsColdChain = false }).IsWeakenedBy(Insulin).ShouldBeFalse("putting an item on the cold chain applies at once");
    }

    [Fact]
    public void A_reagent_with_no_schedule_is_held_to_the_cold_chain_too()
    {
        var reagent = new DrugSafetyClass(DrugSchedule.None, IsControlled: false, IsHighAlert: false, IsColdChain: true);

        reagent.IsWeakenedBy(reagent with { IsColdChain = false }).ShouldBeTrue();
    }

    [Fact]
    public void The_class_carries_the_cold_chain_onto_the_item_and_into_words()
    {
        var item = new Item { Code = "INS40", Name = "Insulin regular 40 IU/ml", IsColdChain = false };

        Insulin.ApplyTo(item);

        item.IsColdChain.ShouldBeTrue();
        DrugSafetyClass.Of(item).ShouldBe(Insulin);
        Insulin.Words().ShouldBe("Schedule H, not controlled, high-alert, kept at 2–8 °C (cold chain)");
        (Insulin with { IsColdChain = false }).Words().ShouldBe("Schedule H, not controlled, high-alert");
    }

    [Fact]
    public void The_pharmacist_is_told_what_leaving_the_cold_chain_switches_off() =>
        DrugClassApprovals.Consequences(Insulin, Insulin with { IsColdChain = false })
            .ShouldBe("It is no longer kept at 2–8 °C: when a refrigerator holding it goes out of range, its stock there is no longer held for a decision.");

    [Fact]
    public void A_request_asked_for_before_the_cold_chain_was_part_of_the_class_reads_as_not_cold_chain()
    {
        var asked = System.Text.Json.JsonSerializer.Deserialize<DrugSafetyClass>("""{"Schedule":2,"IsControlled":false,"IsHighAlert":false,"TelemedicineList":null}""")!;

        asked.IsColdChain.ShouldBeFalse();
    }
}
