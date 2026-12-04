using HyFib.HealthCare360.Integrations.Laboratory.Hl7;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Integrations.Tests.Laboratory;

public sealed class Hl7ResultMapperTests
{
    private static readonly TimeSpan Ist = TimeSpan.FromHours(5.5);

    private static Hl7Message Parse(string text)
    {
        Hl7Message.TryParse(text, out var message, out var error).ShouldBeTrue(error);
        return message;
    }

    private static Hl7MappingResult Map(string text, IReadOnlyList<string>? sampleIdFields = null) =>
        Hl7ResultMapper.Map(Parse(text), "BC5380", sampleIdFields, text, LabSamples.ReceivedAt, LabSamples.India);

    [Fact]
    public void Maps_an_oru_message_to_one_result_message_per_sample()
    {
        var mapped = Map(LabSamples.HematologyOru);

        mapped.Error.ShouldBeNull();
        var message = mapped.Messages.ShouldHaveSingleItem();
        message.InstrumentCode.ShouldBe("BC5380");
        message.SampleBarcode.ShouldBe("SMP-26090042");
        message.RawMessage.ShouldBe(LabSamples.HematologyOru);
        message.ReceivedAt.ShouldBe(LabSamples.ReceivedAt);
        message.Results.Select(r => r.ChannelCode).ShouldBe(["WBC", "HGB", "RBC-MORPH", "PLT"]);
    }

    [Fact]
    public void Reads_value_units_flags_status_and_observation_time()
    {
        var results = Map(LabSamples.HematologyOru).Messages[0].Results;

        results[0].ShouldBe(new InstrumentResult("WBC", "7.8", "10*3/uL", "N", new DateTimeOffset(2026, 9, 25, 10, 29, 0, Ist)) { Status = "F" });
        // No OBX-14: the order's observation time (OBR-7) applies.
        results[1].ShouldBe(new InstrumentResult("HGB", "10.2", "g/dL", "L", new DateTimeOffset(2026, 9, 25, 10, 25, 0, Ist)) { Status = "F" });
        results[2].Value.ShouldBe("Normocytic & normochromic");
        results[2].Units.ShouldBeNull();
        results[2].Flags.ShouldBeNull();
    }

    [Fact]
    public void Skips_encapsulated_data_and_passes_on_a_result_that_could_not_be_obtained_as_such()
    {
        var results = Map(LabSamples.HematologyOru).Messages[0].Results;

        results.Select(r => r.ChannelCode).ShouldNotContain("HIST");
        results.Where(r => r.Kind != InstrumentResultKind.Value).Select(r => (r.ChannelCode, r.Kind, r.Status))
            .ShouldBe([("PLT", InstrumentResultKind.NotObtained, "X")]);
    }

    [Fact]
    public void Oul_messages_inherit_the_specimen_declared_before_the_orders()
    {
        var message = Map(LabSamples.ChemistryOul).Messages.ShouldHaveSingleItem();

        message.SampleBarcode.ShouldBe("SMP-OUL-1");
        message.Results.Select(r => (r.ChannelCode, r.Value)).ShouldBe([("GLU", "98"), ("CRP", "<5")]);
        // No OBX-14 or OBR-7: the message time (MSH-7) applies.
        message.Results[0].ResultedAt.ShouldBe(new DateTimeOffset(2026, 9, 25, 11, 0, 0, Ist));
    }

    [Fact]
    public void Oru_specimen_segments_after_an_order_belong_to_that_order()
    {
        var text = string.Join('\r',
            @"MSH|^~\&|XN|Sysmex|HC360|Nana|20260925||ORU^R01|M1|P|2.5.1",
            "OBR|1||ORDER-SIDE-ID",
            "SPM|1|SPM-BARCODE-9||BLD",
            "OBX|1|NM|WBC||6.1|10*3/uL|||||F");

        Map(text).Messages.ShouldHaveSingleItem().SampleBarcode.ShouldBe("SPM-BARCODE-9");
    }

    /// <summary>
    /// DX-7: the order-oriented OUL^R24 carries each order's SPM after its OBR, as ORU^R01 does. Read as the
    /// specimen-oriented OULs are (the SPM before the orders it applies to), the first sample's SPM went to the second
    /// order, whose potassium then landed on the first patient's tube, and the first order's glucose had no sample id.
    /// </summary>
    [Fact]
    public void An_order_oriented_oul_carries_each_orders_specimen_after_its_order()
    {
        var text = string.Join('\r',
            @"MSH|^~\&|AU480|Beckman|HC360|Nana|20260925110000||OUL^R24^OUL_R24|M24|P|2.5.1",
            "PID|1||UHID00012345",
            "OBR|1|||GLU^Glucose",
            "SPM|1|1000000005||SER",
            "OBX|1|NM|GLU^Glucose||98|mg/dL|||||F",
            "OBR|2|||K^Potassium",
            "SPM|1|1000000013||SER",
            "OBX|1|NM|K^Potassium||4.1|mmol/L|||||F");

        var messages = Map(text).Messages;

        messages.Select(m => (m.SampleBarcode, m.Results.Single().ChannelCode)).ShouldBe([("1000000005", "GLU"), ("1000000013", "K")]);
    }

    [Fact]
    public void A_specimen_oriented_oul_still_carries_its_specimen_to_every_order_after_it()
    {
        var text = string.Join('\r',
            @"MSH|^~\&|cobas|Roche|HC360|Nana|20260925110000||OUL^R22^OUL_R22|M22|P|2.5.1",
            "PID|1||UHID00012345",
            "SPM|1|1000000005||SER",
            "OBR|1|||GLU^Glucose",
            "OBX|1|NM|GLU^Glucose||98|mg/dL|||||F",
            "OBR|2|||K^Potassium",
            "OBX|1|NM|K^Potassium||4.1|mmol/L|||||F",
            "SPM|2|1000000013||SER",
            "OBR|3|||CREA^Creatinine",
            "OBX|1|NM|CREA^Creatinine||0.9|mg/dL|||||F");

        var messages = Map(text).Messages;

        messages.Select(m => (m.SampleBarcode, string.Join(",", m.Results.Select(r => r.ChannelCode))))
            .ShouldBe([("1000000005", "GLU,K"), ("1000000013", "CREA")]);
    }

    [Fact]
    public void Splits_results_by_sample_and_merges_repeated_samples()
    {
        var text = string.Join('\r',
            @"MSH|^~\&|AU480|Beckman|HC360|Nana|20260925||ORU^R01|M2|P|2.3.1",
            "OBR|1||S-1",
            "OBX|1|NM|GLU||98|mg/dL|||||F",
            "OBR|2||S-2",
            "OBX|1|NM|GLU||120|mg/dL|||||F",
            "OBR|3||S-1",
            "OBX|1|NM|CREA||1.1|mg/dL|||||F");

        var messages = Map(text).Messages;

        messages.Select(m => m.SampleBarcode).ShouldBe(["S-1", "S-2"]);
        messages[0].Results.Select(r => r.ChannelCode).ShouldBe(["GLU", "CREA"]);
    }

    [Fact]
    public void Configured_sample_id_fields_take_precedence() =>
        Map(LabSamples.HematologyOru, ["OBR-2"]).Messages.ShouldHaveSingleItem().SampleBarcode.ShouldBe("ORD-77");

    [Fact]
    public void Coded_and_structured_numeric_values_are_rendered_as_text()
    {
        var text = string.Join('\r',
            @"MSH|^~\&|LAB|X|HC360|Nana|20260925||ORU^R01|M3|P|2.5.1",
            "OBR|1||S-9",
            "OBX|1|CE|BLDGRP^Blood group||B+^B Positive^L||||||F",
            "OBX|2|SN|WIDAL^Widal titre||^1^:^160||||||F",
            "OBX|3|SN|HCV^HCV viral load||>^1000000|IU/mL|||||F",
            "OBX|4|ST|COMMENT||Line one~Line two||||||F",
            "OBX|5|SN|UPRO^Urine protein||^2^+||||||F");

        Map(text).Messages[0].Results.Select(r => r.Value).ShouldBe(["B Positive", "1:160", ">1000000", "Line one; Line two", "2+"]);
    }

    [Fact]
    public void Messages_without_results_are_errors() =>
        Map(string.Join('\r', @"MSH|^~\&|LAB|X|HC360|Nana|20260925||ORU^R01|M4|P|2.5.1", "OBR|1||S-1")).Error
            .ShouldBe("The message contains no OBX results.");

    [Fact]
    public void Results_without_a_sample_id_are_kept_under_no_sample_id()
    {
        var text = string.Join('\r',
            @"MSH|^~\&|LAB|X|HC360|Nana|20260925||ORU^R01|M5|P|2.5.1",
            "OBR|1",
            "OBX|1|NM|GLU||98|mg/dL|||||F",
            "OBR|2||S-1",
            "OBX|1|NM|CREA||1.1|mg/dL|||||F");

        var mapped = Map(text);

        mapped.Error.ShouldBeNull();
        mapped.Messages.Select(m => (m.SampleBarcode, m.Results.ShouldHaveSingleItem().ChannelCode)).ShouldBe([("", "GLU"), ("S-1", "CREA")]);
    }

    [Fact]
    public void A_preliminary_result_keeps_its_status_and_the_notes_after_it_are_its_comment()
    {
        var text = string.Join('\r',
            @"MSH|^~\&|LAB|X|HC360|Nana|20260925||ORU^R01|M8|P|2.5.1",
            "OBR|1||S-1",
            "NTE|1|L|Order note from the ward",
            "OBX|1|NM|GLU||98|mg/dL||N|||P",
            "NTE|1|I|Lipaemic sample~index 2",
            "NTE|2|I|Rerun advised",
            "OBX|2|NM|CREA||1.1|mg/dL|||||F",
            "SPM|1|S-1",
            "NTE|1|I|Not a result note");

        var results = Map(text).Messages.ShouldHaveSingleItem().Results;

        results.Select(r => (r.ChannelCode, r.Status, r.Comment)).ShouldBe(
            [("GLU", "P", "Lipaemic sample index 2 Rerun advised"), ("CREA", "F", null)]);
    }

    [Fact]
    public void A_message_that_only_deletes_a_result_is_passed_on_so_the_lis_withdraws_it()
    {
        var mapped = Map(string.Join('\r', @"MSH|^~\&|LAB|X|HC360|Nana|20260925||ORU^R01|M6|P|2.5.1", "OBR|1||S-1", "OBX|1|NM|GLU||98|mg/dL|||||D"));

        mapped.Error.ShouldBeNull();
        var result = mapped.Messages.ShouldHaveSingleItem().Results.ShouldHaveSingleItem();
        (result.ChannelCode, result.Value, result.Kind, result.Status).ShouldBe(("GLU", "98", InstrumentResultKind.Withdrawn, "D"));
    }

    [Fact]
    public void Results_posted_in_error_deleted_or_not_obtained_need_no_value_and_keep_what_the_analyser_said()
    {
        var text = string.Join('\r',
            @"MSH|^~\&|AU480|Beckman|HC360|Nana|20260925103000||ORU^R01|M9|P|2.5.1",
            "OBR|1||S-1||||20260925102500",
            "OBX|1|NM|K^Potassium||5.2|mmol/L||HH|||W|||20260925102900",
            "NTE|1|L|Sample of another patient",
            "OBX|2||NA^Sodium|||||||| d",
            "OBX|3|NM|CL^Chloride|||mmol/L||||| X ",
            "OBX|4|NM|GLU^Glucose||98|mg/dL||N|||F",
            "OBX|5|NM|CREA^Creatinine||||||||F");

        var results = Map(text).Messages.ShouldHaveSingleItem().Results;

        // A value with no value is still nothing to store: CREA goes.
        results.Select(r => (r.ChannelCode, r.Value, r.Kind, r.Status)).ShouldBe(
        [
            ("K", "5.2", InstrumentResultKind.Withdrawn, "W"),
            ("NA", "", InstrumentResultKind.Withdrawn, "D"),
            ("CL", "", InstrumentResultKind.NotObtained, "X"),
            ("GLU", "98", InstrumentResultKind.Value, "F"),
        ]);
        results[0].ShouldBe(new InstrumentResult("K", "5.2", "mmol/L", "HH", new DateTimeOffset(2026, 9, 25, 10, 29, 0, Ist))
        {
            Status = "W",
            Kind = InstrumentResultKind.Withdrawn,
            Comment = "Sample of another patient",
        });
    }

    [Theory]
    [InlineData("F", InstrumentResultKind.Value)]
    [InlineData("P", InstrumentResultKind.Value)]
    [InlineData("C", InstrumentResultKind.Value)]
    [InlineData("", InstrumentResultKind.Value)]
    [InlineData("W", InstrumentResultKind.Withdrawn)]
    [InlineData("D", InstrumentResultKind.Withdrawn)]
    [InlineData("X", InstrumentResultKind.NotObtained)]
    public void Reads_the_result_status_as_the_lis_acts_on_it(string status, InstrumentResultKind kind) =>
        Hl7ResultMapper.Kind(status).ShouldBe(kind);

    [Theory]
    [InlineData("ORU^R01", true)]
    [InlineData("ORU^R30", true)]
    [InlineData("OUL^R22", true)]
    [InlineData("ADT^A01", false)]
    [InlineData("QRY^Q02", false)]
    [InlineData("ORU^R02", false)]
    public void Recognises_result_messages(string type, bool expected) =>
        Hl7ResultMapper.IsResultMessage(Parse($@"MSH|^~\&|LAB|X|HC360|Nana|20260925||{type}|M7|P|2.5.1")).ShouldBe(expected);

    [Fact]
    public void The_patient_the_pid_names_goes_with_the_samples_results()
    {
        Map(LabSamples.HematologyOru).Messages.ShouldHaveSingleItem().Patient.ShouldBe(new InstrumentPatient("UHID00012345", "SHARMA RAVI"));
        Map(LabSamples.ChemistryOul).Messages.ShouldHaveSingleItem().Patient.ShouldBe(new InstrumentPatient("UHID00012345", null));
    }

    [Theory]
    // The UHID as HC360's 2.5.1 orders send it, alone or among the analyser's own ids.
    [InlineData("UHID1^^^HC360^MR", "UHID1")]
    [InlineData("LAB-77^^^XN550^PI~UHID1^^^HC360^MR", "UHID1")]
    [InlineData("UHID1^^^hc360", "UHID1")]
    // A medical record number no other authority assigned, and a bare id: a 2.3.1 order's UHID sent back, or one typed in.
    [InlineData("UHID1^^^^MR", "UHID1")]
    [InlineData(" UHID1 ", "UHID1")]
    // Not taken for the UHID: another system's record number, the analyser's own patient number, one of several bare ids.
    [InlineData("UHID1^^^OLDHIS^MR", null)]
    [InlineData("77^^^^PI", null)]
    [InlineData("UHID1~UHID2", null)]
    [InlineData("", null)]
    public void The_patient_id_is_the_one_hc360_assigned_or_a_bare_one(string pid3, string? expected)
    {
        var text = string.Join('\r',
            @"MSH|^~\&|LAB|X|HC360|Nana|20260925||ORU^R01|M9|P|2.5.1",
            $"PID|1||{pid3}||SHARMA^RAVI",
            "OBR|1||S-1",
            "OBX|1|NM|GLU||98|mg/dL|||||F");

        Map(text).Messages.ShouldHaveSingleItem().Patient.ShouldBe(new InstrumentPatient(expected, "SHARMA RAVI"));
    }

    [Theory]
    // Family ^ given ^ further given names; the prefix (Mr) and the name type are not name parts.
    [InlineData("SHARMA^RAVI^KUMAR^^MR^^L", "SHARMA RAVI KUMAR")]
    // The whole name in the given name, or in the family name as HC360's orders send it back.
    [InlineData("^Ravi Sharma", "Ravi Sharma")]
    [InlineData("Ravi Kumar Sharma", "Ravi Kumar Sharma")]
    // The first repetition that has a name; a name holding a delimiter, escaped as HC360's orders write it.
    [InlineData("~SHARMA^RAVI", "SHARMA RAVI")]
    [InlineData(@"SHARMA\S\RAVI", "SHARMA^RAVI")]
    public void The_name_is_read_from_its_parts(string pid5, string expected)
    {
        var text = string.Join('\r',
            @"MSH|^~\&|LAB|X|HC360|Nana|20260925||ORU^R01|M10|P|2.5.1",
            $"PID|1||||{pid5}",
            "OBR|1||S-1",
            "OBX|1|NM|GLU||98|mg/dL|||||F");

        Map(text).Messages.ShouldHaveSingleItem().Patient.ShouldBe(new InstrumentPatient(null, expected));
    }

    [Fact]
    public void A_pid_field_listed_as_a_sample_id_field_is_not_read_as_the_patient()
    {
        var text = string.Join('\r',
            @"MSH|^~\&|LAB|X|HC360|Nana|20260925||ORU^R01|M11|P|2.3.1",
            "PID|1||SMP-555||SHARMA^RAVI",
            "OBR|1",
            "OBX|1|NM|GLU||98|mg/dL|||||F");

        var message = Map(text, ["PID-3"]).Messages.ShouldHaveSingleItem();
        message.SampleBarcode.ShouldBe("SMP-555");
        message.Patient.ShouldBe(new InstrumentPatient(null, "SHARMA RAVI"));

        // Listed after another field the analyser filled, PID-3 still holds what this analyser writes there: a sample id.
        Map(text.Replace("OBR|1", "OBR|1||S-1", StringComparison.Ordinal), ["OBR-3", "PID-3"]).Messages.ShouldHaveSingleItem()
            .Patient.ShouldBe(new InstrumentPatient(null, "SHARMA RAVI"));
        Map(text, ["PID-3", "pid-5"]).Messages.ShouldHaveSingleItem().Patient.ShouldBeNull();
    }

    [Fact]
    public void Without_a_pid_or_with_an_empty_one_no_patient_goes_with_the_results()
    {
        var withoutPid = string.Join('\r', @"MSH|^~\&|LAB|X|HC360|Nana|20260925||ORU^R01|M12|P|2.5.1", "OBR|1||S-1", "OBX|1|NM|GLU||98|mg/dL|||||F");
        var emptyPid = withoutPid.Replace("OBR|1", "PID|1\rOBR|1", StringComparison.Ordinal);

        Map(withoutPid).Messages.ShouldHaveSingleItem().Patient.ShouldBeNull();
        Map(emptyPid).Messages.ShouldHaveSingleItem().Patient.ShouldBeNull();
    }

    [Fact]
    public void One_sample_sent_under_two_patients_makes_two_messages()
    {
        var text = string.Join('\r',
            @"MSH|^~\&|LAB|X|HC360|Nana|20260925||ORU^R01|M13|P|2.5.1",
            "PID|1||UHID-A^^^HC360^MR||ARORA^ANIL",
            "OBR|1||S-1",
            "OBX|1|NM|GLU||98|mg/dL|||||F",
            "PID|2||UHID-B^^^HC360^MR||BOSE^BINA",
            "OBR|1||S-1",
            "OBX|1|NM|CREA||1.1|mg/dL|||||F",
            "PID|3||UHID-A^^^HC360^MR||ARORA^ANIL",
            "OBR|1||S-1",
            "OBX|1|NM|UREA||20|mg/dL|||||F");

        var messages = Map(text).Messages;

        messages.Select(m => (m.SampleBarcode, m.Patient!.Id, string.Join(",", m.Results.Select(r => r.ChannelCode))))
            .ShouldBe([("S-1", "UHID-A", "GLU,UREA"), ("S-1", "UHID-B", "CREA")]);
    }
}
