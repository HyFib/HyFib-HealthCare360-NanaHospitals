using System.Text.Json;
using HyFib.HealthCare360.Platform.Features;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// The department switches of MODULE-ROLLOUT-PLAN.md, section 3.2: each in a section of the Features screen, on by default
/// (an upgrade switches nothing off), with what it needs. A switch is not turned on before what it needs, and not turned
/// off while something that needs it is on: the refusal names what to change first, and nothing is changed on the
/// administrator's behalf.
/// </summary>
public sealed class FeatureRulesTests
{
    private static readonly HashSet<string> Nothing = new(StringComparer.Ordinal);

    [Fact]
    public void A_switch_code_is_never_renamed_or_removed()
    {
        // Settings rows, rollout profiles and the staff app's links name switches by code: renaming one would leave its
        // saved value behind, and a profile that names it unreadable. A new switch is added to this list.
        FeatureCatalog.All.Select(f => f.Code).ShouldBe(
        [
            "frontOffice", "appointments", "healthCheckups",
            "stores", "pharmacy", "assets",
            "billing", "insurance", "doctorFees",
            "emr", "emergency", "mrd", "ams",
            "laboratory", "radiology", "cardiology", "bloodBank",
            "wards",
            "operationTheatre", "dialysis", "physiotherapy", "mtp",
            "cssd", "dietary", "canteen", "linen", "housekeeping", "biomedicalWaste", "mortuary", "ambulance",
            "crm", "feedback", "quality",
            "hr",
            "mis", "aiAssistant",
            "patientPortal", "telehealth", "abdm", "remoteMonitoring", "fhirApi",
        ]);
        FeatureCatalog.All.Select(f => f.Name).ShouldBeUnique();
        FeatureCatalog.All.Select(f => f.OffTitle).ShouldBeUnique();
    }

    [Fact]
    public void The_screen_shows_the_switches_section_by_section()
    {
        FeatureSections.All.Select(s => s.Code).ShouldBeUnique();
        FeatureSections.All.Select(s => s.Name).ShouldBeUnique();
        FeatureCatalog.All.ShouldAllBe(f => FeatureSections.All.Contains(f.Section));

        // The catalogue's order is the screen's: each section once, in the sections' order, with its switches together and
        // none of them empty.
        var runs = FeatureCatalog.All.Select(f => f.Section).Where((section, i) => i == 0 || section != FeatureCatalog.All[i - 1].Section);
        runs.ShouldBe(FeatureSections.All);
    }

    [Fact]
    public void Every_department_that_worked_before_its_switch_is_on_until_turned_off()
    {
        // Upgrading the installed hospital, the training database or the test server changes nothing: only ABDM, which
        // sends records outside the hospital, waits to be turned on. A new database takes its rollout profile instead.
        FeatureCatalog.All.Where(f => !f.DefaultEnabled).Select(f => f.Key).ShouldBe([FeatureKeys.Abdm]);
    }

    [Fact]
    public void What_each_switch_needs()
    {
        // Each from what the department's code calls on: check-in opens a front office visit, a check-up package and a
        // ward stay are charged through Billing, a sale takes the stores' stock, a diet order is for an admitted patient.
        FeatureCatalog.All.Where(f => f.Needs.Count > 0)
            .Select(f => $"{f.Code} needs {string.Join(", ", FeatureRules.NeedsOf(f).Select(n => n.Code))}")
            .ShouldBe(
            [
                "appointments needs frontOffice",
                "healthCheckups needs frontOffice, billing",
                "pharmacy needs stores",
                "insurance needs billing",
                "doctorFees needs billing",
                "emergency needs frontOffice, emr",
                "ams needs emr",
                "wards needs billing",
                "dietary needs wards",
                "telehealth needs appointments",
            ]);
        FeatureRules.NeededBy(FeatureCatalog.Billing).Select(f => f.Code).ShouldBe(["healthCheckups", "insurance", "doctorFees", "wards"]);
        FeatureRules.NeededBy(FeatureCatalog.Dialysis).ShouldBeEmpty();
    }

    [Fact]
    public void A_switch_needs_only_switches_of_the_catalogue_and_never_itself()
    {
        foreach (var feature in FeatureCatalog.All)
        {
            feature.Needs.ShouldBeUnique(feature.Code);
            feature.Needs.ShouldAllBe(key => FeatureCatalog.Find(key) != null, feature.Code);
            NeedsThroughOthers(feature).ShouldNotContain(feature.Key, $"{feature.Code} needs itself through the switches it needs.");
        }
    }

    [Fact]
    public void Turning_a_switch_on_is_refused_while_something_it_needs_is_off()
    {
        var refused = FeatureRules.Refusal(FeatureCatalog.Wards, enabled: true, Nothing).ShouldNotBeNull();

        refused.Code.ShouldBe(FeatureRules.NeedsCode);
        refused.Type.ShouldBe(ErrorType.BusinessRule);
        refused.Message.ShouldBe("Wards, beds and nursing needs Billing: turn it on first.");
        JsonSerializer.Serialize(refused.Data).ShouldBe("""{"feature":"wards","needs":["billing"]}""");

        var two = FeatureRules.Refusal(FeatureCatalog.HealthCheckups, enabled: true, Nothing).ShouldNotBeNull();
        two.Message.ShouldBe("Health check-ups needs Front office and Billing: turn them on first.");

        // Only what is still off is named.
        FeatureRules.Refusal(FeatureCatalog.HealthCheckups, enabled: true, On(FeatureKeys.Billing))!.Message
            .ShouldBe("Health check-ups needs Front office: turn it on first.");
    }

    [Fact]
    public void Turning_a_switch_off_is_refused_while_something_that_needs_it_is_on()
    {
        var on = On(FeatureKeys.Billing, FeatureKeys.Insurance, FeatureKeys.Wards, FeatureKeys.Dialysis);

        var refused = FeatureRules.Refusal(FeatureCatalog.Billing, enabled: false, on).ShouldNotBeNull();

        refused.Code.ShouldBe(FeatureRules.NeededCode);
        refused.Message.ShouldBe("Billing cannot be turned off while Insurance and TPA; and Wards, beds and nursing need it: turn them off first.");
        JsonSerializer.Serialize(refused.Data).ShouldBe("""{"feature":"billing","neededBy":["insurance","wards"]}""");

        FeatureRules.Refusal(FeatureCatalog.Wards, enabled: false, On(FeatureKeys.Billing, FeatureKeys.Wards, FeatureKeys.Dietary))!.Message
            .ShouldBe("Wards, beds and nursing cannot be turned off while Dietary needs it: turn it off first.");
    }

    [Fact]
    public void A_branch_refusal_names_the_branch()
    {
        FeatureRules.Refusal(FeatureCatalog.Pharmacy, enabled: true, Nothing, "Theni")!.Message
            .ShouldBe("Pharmacy needs Stores and purchase at Theni: turn it on first.");
        FeatureRules.Refusal(FeatureCatalog.Stores, enabled: false, On(FeatureKeys.Stores, FeatureKeys.Pharmacy), "Theni")!.Message
            .ShouldBe("Stores and purchase cannot be turned off at Theni while Pharmacy needs it: turn it off first.");
    }

    [Fact]
    public void A_switch_whose_needs_are_kept_is_never_refused()
    {
        FeatureRules.Refusal(FeatureCatalog.Wards, enabled: true, On(FeatureKeys.Billing)).ShouldBeNull();
        FeatureRules.Refusal(FeatureCatalog.Dialysis, enabled: true, Nothing).ShouldBeNull();
        FeatureRules.Refusal(FeatureCatalog.Dialysis, enabled: false, On(FeatureKeys.Dialysis, FeatureKeys.BloodBank)).ShouldBeNull();

        // Turning off what nothing on needs: Billing with Wards already off.
        FeatureRules.Refusal(FeatureCatalog.Billing, enabled: false, On(FeatureKeys.Billing, FeatureKeys.Dialysis)).ShouldBeNull();
    }

    [Fact]
    public void Problems_lists_every_switch_on_without_what_it_needs()
    {
        var problems = FeatureRules.Problems(On(FeatureKeys.Dietary, FeatureKeys.Pharmacy, FeatureKeys.Emergency, FeatureKeys.FrontOffice));

        problems.Select(p => p.Message).ShouldBe(
        [
            "Pharmacy needs Stores and purchase.",
            "Emergency needs EMR and e-prescribing.",
            "Dietary needs Wards, beds and nursing.",
        ]);
        FeatureRules.Problems(On([.. FeatureCatalog.All.Select(f => f.Key)])).ShouldBeEmpty();
        FeatureRules.Problems(Nothing).ShouldBeEmpty();
    }

    [Fact]
    public void Names_are_listed_as_a_sentence()
    {
        FeatureRules.Names([]).ShouldBe(string.Empty);
        FeatureRules.Names([FeatureCatalog.Billing]).ShouldBe("Billing");
        FeatureRules.Names([FeatureCatalog.FrontOffice, FeatureCatalog.Billing]).ShouldBe("Front office and Billing");
        FeatureRules.Names([FeatureCatalog.FrontOffice, FeatureCatalog.Billing, FeatureCatalog.Dialysis]).ShouldBe("Front office, Billing and Dialysis");

        // A name with a comma or an "and" of its own is kept apart with semicolons.
        FeatureRules.Names([FeatureCatalog.DoctorFees, FeatureCatalog.Insurance, FeatureCatalog.Wards])
            .ShouldBe("Doctor fees; Insurance and TPA; and Wards, beds and nursing");
    }

    private static HashSet<string> On(params string[] keys) => new(keys, StringComparer.Ordinal);

    /// <summary>Every switch <paramref name="feature"/> needs, directly or through the switches it needs.</summary>
    private static HashSet<string> NeedsThroughOthers(FeatureDefinition feature)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        var next = new Queue<string>(feature.Needs);
        while (next.TryDequeue(out var key))
        {
            if (found.Add(key) && FeatureCatalog.Find(key) is { } needed)
            {
                foreach (var further in needed.Needs)
                {
                    next.Enqueue(further);
                }
            }
        }

        return found;
    }
}
