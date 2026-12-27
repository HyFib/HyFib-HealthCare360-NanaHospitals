using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.FrontOffice;

namespace HyFib.HealthCare360.Modules.Patients.Tests;

/// <summary>
/// People who come to meet the management or for repair work, in the visitor register: what must be entered for each, and
/// that a repair person is not checked out without what they did.
/// </summary>
public sealed class HospitalVisitTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 26, 9, 0, 0, TimeSpan.Zero);

    private static readonly RecordHospitalVisitRequest Meeting = new(
        VisitorKind.Management, "Test Visitor", "Example Supplies", null, "Managing director", "Rate contract", null, null, null, 4);

    private static readonly RecordHospitalVisitRequest Repair = new(
        VisitorKind.Repair, "Test Technician", null, null, null, "AC not cooling", "Ward 3", null, null, 8);

    [Fact]
    public void A_management_visit_needs_whom_and_why_and_a_repair_what_and_where()
    {
        Problems(Meeting).ShouldBeEmpty();
        Problems(Repair).ShouldBeEmpty();
        Problems(Meeting with { VisitorName = " ", PersonToMeet = null, Purpose = " " }).ShouldBe(["PersonToMeet", "Purpose", "VisitorName"]);
        Problems(Repair with { Purpose = null, Location = "" }).ShouldBe(["Location", "Purpose"]);
    }

    [Fact]
    public void A_patients_visitor_a_wrong_phone_number_and_a_pass_over_a_week_are_refused()
    {
        Problems(Meeting with { Kind = VisitorKind.Patient }).ShouldContain("Kind");
        Problems(Meeting with { Kind = (VisitorKind)99 }).ShouldContain("Kind");
        Problems(Meeting with { Phone = "12" }).ShouldBe(["Phone"]);
        Problems(Repair with { ValidHours = 169 }).ShouldBe(["ValidHours"]);
        Problems(Repair with { ValidHours = 0 }).ShouldBe(["ValidHours"]);
    }

    [Fact]
    public void Recording_the_work_needs_what_was_done_and_whether_it_is_finished()
    {
        var validator = new FinishRepairRequestValidator();

        validator.Validate(new FinishRepairRequest("Gas refilled", true)).IsValid.ShouldBeTrue();
        validator.Validate(new FinishRepairRequest("Part to be ordered", false)).IsValid.ShouldBeTrue();
        validator.Validate(new FinishRepairRequest(" ", true)).IsValid.ShouldBeFalse();
        validator.Validate(new FinishRepairRequest("Gas refilled", null)).IsValid.ShouldBeFalse();
    }

    [Fact]
    public void A_repair_person_is_checked_out_with_what_they_did_and_only_once()
    {
        var pass = Pass(VisitorKind.Repair);

        pass.Close(VisitorPassStatus.CheckedOut, At).Error!.Code.ShouldBe("visitor.work_needed");
        pass.Status.ShouldBe(VisitorPassStatus.Active);

        pass.FinishRepair(" Gas refilled ", finished: false, At).IsSuccess.ShouldBeTrue();

        (pass.Status, pass.CheckedOutAt, pass.WorkDone, pass.WorkFinished).ShouldBe((VisitorPassStatus.CheckedOut, At, "Gas refilled", false));
        pass.FinishRepair("Again", finished: true, At).Error!.Code.ShouldBe("visitor.closed");
        pass.Close(VisitorPassStatus.Revoked, At).Error!.Code.ShouldBe("visitor.closed");
        pass.WorkDone.ShouldBe("Gas refilled");
    }

    [Fact]
    public void A_repair_pass_issued_by_mistake_is_revoked_without_any_work()
    {
        var pass = Pass(VisitorKind.Repair);

        pass.Close(VisitorPassStatus.Revoked, At).IsSuccess.ShouldBeTrue();

        (pass.Status, pass.WorkDone, pass.WorkFinished).ShouldBe((VisitorPassStatus.Revoked, null, null));
    }

    [Theory]
    [InlineData(VisitorKind.Patient)]
    [InlineData(VisitorKind.Management)]
    public void Other_visitors_are_checked_out_as_before_and_take_no_work(VisitorKind kind)
    {
        var pass = Pass(kind);

        pass.FinishRepair("Gas refilled", finished: true, At).Error!.Code.ShouldBe("visitor.not_repair");
        pass.Close(VisitorPassStatus.CheckedOut, At).IsSuccess.ShouldBeTrue();

        (pass.Status, pass.CheckedOutAt, pass.WorkDone).ShouldBe((VisitorPassStatus.CheckedOut, At, null));
    }

    [Fact]
    public void Past_their_time_only_a_repair_person_is_still_inside_until_they_are_checked_out()
    {
        var inside = VisitorPass.InsideAt(At.AddHours(9)).Compile();
        var repair = Pass(VisitorKind.Repair);

        inside(repair).ShouldBeTrue();
        inside(Pass(VisitorKind.Management)).ShouldBeFalse();
        inside(Pass(VisitorKind.Patient)).ShouldBeFalse();
        VisitorPass.InsideAt(At.AddHours(7)).Compile()(Pass(VisitorKind.Management)).ShouldBeTrue();

        repair.FinishRepair("Gas refilled", finished: true, At.AddHours(9)).IsSuccess.ShouldBeTrue();
        inside(repair).ShouldBeFalse();
    }

    private static VisitorPass Pass(VisitorKind kind) => new() { Kind = kind, VisitorName = "Test Visitor", ValidFrom = At, ValidUntil = At.AddHours(8) };

    private static string[] Problems(RecordHospitalVisitRequest request) =>
        [.. new RecordHospitalVisitRequestValidator().Validate(request).Errors.Select(e => e.PropertyName).Distinct().Order(StringComparer.Ordinal)];
}
