using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;

namespace HyFib.HealthCare360.Modules.Pharmacy.Tests;

public sealed class MedicalCampTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 4, 30, 0, TimeSpan.Zero);
    private static readonly Guid Store = Guid.NewGuid();

    private static MedicalCamp Camp() =>
        MedicalCamp.Plan("NHMC260001", " Free eye camp ", new DateOnly(2026, 12, 21), " Andipatti panchayat hall ", "Rotary Club of Theni", " ", Store, null, null);

    private static CampIssue Issue(params (decimal Quantity, decimal Cost, decimal Mrp, decimal Rate)[] lines)
    {
        var issue = new CampIssue { Number = "NHCI26000001" };
        foreach (var (quantity, cost, mrp, rate) in lines)
        {
            issue.Lines.Add(new CampIssueLine { ItemName = "Paracetamol 500 mg tab", BatchNumber = "PCM01", Quantity = quantity, UnitCost = cost, UnitMrp = mrp, GstRate = rate });
        }

        return issue;
    }

    [Fact]
    public void A_planned_camp_is_open_with_its_details_trimmed()
    {
        var camp = Camp();

        camp.Status.ShouldBe(MedicalCampStatus.Open);
        camp.Name.ShouldBe("Free eye camp");
        camp.Place.ShouldBe("Andipatti panchayat hall");
        camp.DoctorName.ShouldBeNull();
        camp.EnsureOpen().IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void A_closed_camp_takes_no_more_issues_and_its_details_stay_as_they_were()
    {
        var camp = Camp();
        camp.Close(140, 0, Guid.NewGuid(), Now).IsSuccess.ShouldBeTrue();

        camp.Status.ShouldBe(MedicalCampStatus.Closed);
        camp.PeopleSeen.ShouldBe(140);
        camp.EnsureOpen().Error!.Code.ShouldBe("camp.closed");
        camp.RecordMovement(Now).Error!.Code.ShouldBe("camp.closed");
        camp.Update("Renamed", camp.CampDate, "Elsewhere", null, null, Store, null, null).Error!.Code.ShouldBe("camp.closed");
        camp.Name.ShouldBe("Free eye camp");
        camp.Close(150, 0, null, Now).Error!.Code.ShouldBe("camp.closed");
    }

    [Fact]
    public void Closing_without_a_count_keeps_the_count_written_before()
    {
        var camp = Camp();
        camp.Update(camp.Name, camp.CampDate, camp.Place, camp.Organiser, "Dr. K. Selvi", Store, 90, null).IsSuccess.ShouldBeTrue();

        camp.Close(null, 0, null, Now).IsSuccess.ShouldBeTrue();

        camp.PeopleSeen.ShouldBe(90);
        camp.DoctorName.ShouldBe("Dr. K. Selvi");
    }

    [Fact]
    public void A_camp_with_medicines_still_out_is_not_cancelled()
    {
        var camp = Camp();

        camp.Cancel("Rain", 10m, 0, null, Now).Error!.Code.ShouldBe("camp.has_issues");
        camp.Status.ShouldBe(MedicalCampStatus.Open);

        camp.Cancel(" Rain, postponed ", 0m, 0, null, Now).IsSuccess.ShouldBeTrue();
        camp.Status.ShouldBe(MedicalCampStatus.Cancelled);
        camp.CancelReason.ShouldBe("Rain, postponed");
    }

    [Fact]
    public void What_comes_back_is_taken_off_what_the_camp_gave_and_its_value()
    {
        var issue = Issue((100m, 0.80m, 2m, 12m), (30m, 10m, 25m, 5m));
        var tablets = issue.Lines[0];

        issue.ReturnLine(tablets.Id, 40m, Now).IsSuccess.ShouldBeTrue();

        tablets.OutstandingQuantity.ShouldBe(60m);
        tablets.CostValue.ShouldBe(48m);
        tablets.MrpValue.ShouldBe(120m);
        tablets.InputGst.ShouldBe(5.76m);
        issue.CostValue.ShouldBe(348m);
        issue.MrpValue.ShouldBe(870m);
        issue.LastReturnedAt.ShouldBe(Now);
    }

    [Fact]
    public void No_more_comes_back_than_went_out()
    {
        var issue = Issue((10m, 1m, 2m, 12m));
        var line = issue.Lines[0];
        issue.ReturnLine(line.Id, 6m, Now).IsSuccess.ShouldBeTrue();

        issue.ReturnLine(line.Id, 5m, Now).Error!.Code.ShouldBe("camp_return.exceeds_issued");
        issue.ReturnLine(line.Id, 0m, Now).Error!.Code.ShouldBe("camp_return.exceeds_issued");
        issue.ReturnLine(Guid.NewGuid(), 1m, Now).Error!.Code.ShouldBe("camp_issue_line.not_found");
        line.ReturnedQuantity.ShouldBe(6m);
    }

    [Theory]
    [InlineData(DrugSchedule.H1, false)]
    [InlineData(DrugSchedule.X, false)]
    [InlineData(DrugSchedule.H, true)]
    public void Register_medicines_are_not_issued_to_a_camp(DrugSchedule schedule, bool controlled)
    {
        CampMedicines.Refusal("Tab. Cefixime 200 mg", schedule, controlled)!.Code.ShouldBe("camp.register_item");
    }

    [Theory]
    [InlineData(DrugSchedule.None)]
    [InlineData(DrugSchedule.Otc)]
    [InlineData(DrugSchedule.G)]
    [InlineData(DrugSchedule.H)]
    public void Other_medicines_go_to_a_camp(DrugSchedule schedule)
    {
        CampMedicines.Refusal("Tab. Paracetamol 500 mg", schedule, isControlled: false).ShouldBeNull();
    }
}
