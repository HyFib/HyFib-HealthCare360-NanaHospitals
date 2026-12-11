using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.OperationTheatre;
using HyFib.HealthCare360.Modules.SpecialtyCare.Services;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.SpecialtyCare.Tests.Ot;

/// <summary>
/// An operation as the documents of a stay print it (<see cref="StayOperationsSource"/>): what the surgeon signed, the
/// side, the team, the anaesthesia, what was found and sent, and each implant with what a recall traces it by.
/// </summary>
public sealed class StayOperationsSourceTests
{
    private static readonly Guid Surgeon = Guid.CreateVersion7();
    private static readonly Guid Assistant = Guid.CreateVersion7();
    private static readonly Guid Anaesthetist = Guid.CreateVersion7();

    private static readonly IReadOnlyDictionary<Guid, string> Names = new Dictionary<Guid, string>
    {
        [Surgeon] = "Dr. Arun Prakash",
        [Assistant] = "Dr. Kavya Nair",
        [Anaesthetist] = "Dr. Suresh Babu",
    };

    [Fact]
    public void An_operation_prints_what_the_surgeon_signed_with_the_team_the_findings_and_the_implants()
    {
        var note = new OperationNote
        {
            ProcedurePerformed = "Right total knee arthroplasty, cemented",
            Findings = "Tricompartmental osteoarthritis",
            EstimatedBloodLossMl = 250,
            Drains = "One suction drain",
            Specimens = [new("Bone cuts", SpecimenDestination.Histopathology, null), new("Joint fluid", SpecimenDestination.Microbiology, "MB-1")],
            Complications = "None",
            SignedAt = new DateTimeOffset(2026, 9, 21, 13, 0, 0, TimeSpan.Zero),
        };
        var implant = new SurgeryMaterial
        {
            Kind = MaterialKind.Implant,
            ItemName = "Knee femoral component",
            Brand = "Example Knee",
            Manufacturer = "Example Orthopaedics",
            Specification = "Size 4, right",
            LotNumber = "L2026-118",
            SerialNumber = "SN-55021",
            Quantity = 1,
        };

        var operation = StayOperationsSource.Operation(Booking(), note, [implant], Names);

        operation.Procedure.ShouldBe("Right total knee arthroplasty, cemented");
        (operation.ServiceCode, operation.Side).ShouldBe(("PROC-TKR", "Right"));
        (operation.Surgeon, operation.Anaesthetist, operation.Anaesthesia).ShouldBe(("Dr. Arun Prakash", "Dr. Suresh Babu", "Spinal"));
        operation.Assistants.ShouldBe(["Dr. Kavya Nair"]);
        (operation.Findings, operation.BloodLossMl, operation.Drains, operation.Complications)
            .ShouldBe(("Tricompartmental osteoarthritis", 250, "One suction drain", "None"));
        operation.Specimens.ShouldBe(["Bone cuts (histopathology)", "Joint fluid (microbiology)"]);
        operation.Implants.ShouldBe([new StayImplant("Knee femoral component", "Example Knee", "Example Orthopaedics", "Size 4, right", "L2026-118", "SN-55021", 1)]);
    }

    [Fact]
    public void Until_the_surgeon_signs_the_note_an_operation_prints_the_procedure_booked_and_no_findings()
    {
        var operation = StayOperationsSource.Operation(Booking(), note: null, [], Names);

        operation.Procedure.ShouldBe("Total knee replacement");
        (operation.NoteSignedAt, operation.Findings, operation.BloodLossMl).ShouldBe((null, null, null));
        operation.Specimens.ShouldBeEmpty();
    }

    [Fact]
    public void A_team_member_not_on_record_is_left_out_rather_than_named_wrongly()
    {
        var booking = Booking();
        booking.AssistantIds = [Assistant, Guid.CreateVersion7()];

        StayOperationsSource.Operation(booking, null, [], Names).Assistants.ShouldBe(["Dr. Kavya Nair"]);
    }

    [Theory]
    [InlineData(Laterality.NotApplicable, null)]
    [InlineData(Laterality.Left, "Left")]
    [InlineData(Laterality.Right, "Right")]
    [InlineData(Laterality.Bilateral, "Bilateral")]
    public void The_side_prints_as_the_ot_register_writes_it(Laterality laterality, string? side) =>
        StayOperationsSource.SideOf(laterality).ShouldBe(side);

    private static SurgeryBooking Booking() => new()
    {
        BookingNumber = "NHOT260000031",
        ProcedureName = "Total knee replacement",
        ProcedureCode = "PROC-TKR",
        Laterality = Laterality.Right,
        SurgeonId = Surgeon,
        AssistantIds = [Assistant],
        AnaesthetistId = Anaesthetist,
        AnaesthesiaType = AnaesthesiaType.Spinal,
        Status = SurgeryStatus.Completed,
        StartedAt = new DateTimeOffset(2026, 9, 21, 9, 30, 0, TimeSpan.Zero),
        CompletedAt = new DateTimeOffset(2026, 9, 21, 11, 10, 0, TimeSpan.Zero),
    };
}
