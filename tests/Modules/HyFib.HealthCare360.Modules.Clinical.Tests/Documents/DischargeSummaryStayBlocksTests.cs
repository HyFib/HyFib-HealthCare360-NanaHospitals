using HyFib.HealthCare360.Modules.Clinical.Documents;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Domain.Emergency;
using HyFib.HealthCare360.Modules.Clinical.Features.DischargeSummaries;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Documents;

namespace HyFib.HealthCare360.Modules.Clinical.Tests.Documents;

/// <summary>
/// The blocks of the discharge summary that come from the records of the stay (docs/design/insurance-claim-documents.md,
/// section 3): each prints what its record holds, a value the record lacks prints as not recorded, a block with nothing to
/// say is left out, the title follows how the stay ended, and no amount is printed.
/// </summary>
public sealed class DischargeSummaryStayBlocksTests
{
    private const string NotRecorded = "<span class=\"not-recorded\">not recorded</span>";

    private static readonly TimeSpan Ist = new(5, 30, 0);
    private static readonly DateTimeOffset AdmittedAt = new(2026, 9, 20, 10, 30, 0, Ist);
    private static readonly DateTimeOffset ToIcu = new(2026, 9, 22, 15, 0, 0, Ist);
    private static readonly DateTimeOffset BackToWard = new(2026, 9, 24, 9, 0, 0, Ist);
    private static readonly DateTimeOffset DischargedAt = new(2026, 9, 25, 11, 0, 0, Ist);

    private static readonly CodingLine Nstemi = new(CodingEntryKind.Diagnosis, "I21.4", "Acute subendocardial myocardial infarction", true);
    private static readonly CodingLine Diabetes = new(CodingEntryKind.Diagnosis, "E11.9", "Type 2 diabetes mellitus without complications", false);
    private static readonly CodingLine KneeReplacement =
        new(CodingEntryKind.Procedure, "0SRD0J9", "Replacement of Left Knee Joint with Synthetic Substitute, Cemented, Open Approach", false);

    [Fact]
    public void The_stay_prints_the_ip_number_the_admission_the_days_the_bill_counts_and_every_bed()
    {
        var body = Body(Print() with { Stay = Stay() });

        body.ShouldContain("<h3>Stay</h3>");
        body.ShouldContain(Fact("IP number", "IP-2026-000456"));
        body.ShouldContain(Fact("Admission", "Emergency, from the emergency department"));
        body.ShouldContain(Fact("Admitted", "20 Sep 2026, 10:30 am"));
        body.ShouldContain(Fact("Discharged", "25 Sep 2026, 11:00 am · routine discharge"));
        body.ShouldContain(Fact("Length of stay", "5 days (counted at midnight)"));
        body.ShouldContain(Fact("Critical-care days", "2"));
        body.ShouldNotContain("Referred by");
        body.ShouldContain("<tr><th>Ward</th><th>Bed</th><th>Bed class</th><th>From</th><th>To</th><th>Reason</th></tr>");
        body.ShouldContain("<tr><td>General Ward</td><td>W-12</td><td>General ward</td><td>20 Sep 2026, 10:30 am</td><td>22 Sep 2026, 3:00 pm</td><td>—</td></tr>");
        body.ShouldContain(
            "<tr><td>ICU</td><td>ICU-03</td><td>ICU (critical care)</td><td>22 Sep 2026, 3:00 pm</td><td>24 Sep 2026, 9:00 am</td><td>Falling oxygen saturation</td></tr>");
        body.ShouldContain(
            $"<tr><td>General Ward</td><td>W-07</td><td>General ward</td><td>24 Sep 2026, 9:00 am</td><td>25 Sep 2026, 11:00 am</td><td>{NotRecorded}</td></tr>");
    }

    [Fact]
    public void One_day_a_count_by_calendar_day_and_the_referring_doctor_are_printed_as_recorded()
    {
        var stay = Stay() with { Source = StayAdmissionSource.Referral, ReferredBy = "Dr Sunil Iyer, Iyer Clinic", Days = new StayDays(1, 0, true) };

        var body = Body(Print() with { Stay = stay });

        body.ShouldContain(Fact("Admission", "Emergency, referred"));
        body.ShouldContain(Fact("Length of stay", "1 day (counted by calendar day)"));
        body.ShouldContain(Fact("Critical-care days", "0"));
        body.ShouldContain(Fact("Referred by", "Dr Sunil Iyer, Iyer Clinic"));
        Body(Print() with { Stay = stay with { ReferredBy = null } }).ShouldContain(Fact("Referred by", NotRecorded));
    }

    [Fact]
    public void A_stay_not_yet_discharged_says_so()
    {
        Body(Print() with { Stay = Stay() with { DischargedAt = null, Ending = null } }).ShouldContain(Fact("Discharged", "not yet discharged"));
    }

    [Fact]
    public void Without_the_record_of_the_stay_its_block_says_not_recorded_and_nothing_is_guessed()
    {
        var body = Body(Print());

        body.ShouldContain($"<div class=\"section\"><h3>Stay</h3>{NotRecorded}</div>");
        body.ShouldContain("<h2 class=\"summary-title\">Discharge summary</h2>");
        body.ShouldContain(Fact("Coding (medical records)", "pending with medical records"));
        body.ShouldNotContain("Insurance and medico-legal");
        body.ShouldNotContain("Provisional diagnosis at admission");
        body.ShouldNotContain("<h3>Critical care</h3>");
        body.ShouldNotContain("<h3>Operations</h3>");
        body.ShouldNotContain("<h3>Outcome</h3>");
    }

    [Fact]
    public void An_insured_stay_names_the_payer_the_tpa_the_masked_policy_the_member_and_the_approved_pre_authorisation()
    {
        var body = Body(Print() with { Stay = Stay(), Cover = Cover() });

        body.ShouldContain("<h3>Insurance and medico-legal</h3>");
        body.ShouldContain(Fact("Insurer / payer", "Example General Insurance"));
        body.ShouldContain(Fact("TPA", "Example Health TPA"));
        body.ShouldContain(Fact("Policy number", "XXXXXX4321"));
        body.ShouldContain(Fact("Member ID", "M-778899"));
        body.ShouldContain(Fact("Pre-authorisation", "PA-2026-0042 · approval ref. AL-12345"));
        body.ShouldContain(Fact("Medico-legal case", "No"));
        body.ShouldNotContain("MLC number");
    }

    [Fact]
    public void A_cover_prints_what_it_has_and_leaves_out_a_tpa_it_has_none_of()
    {
        var body = Body(Print() with { Cover = Cover() with { Tpa = null, MemberId = null, ApprovalReference = null } });

        body.ShouldNotContain("<div class=\"label\">TPA</div>");
        body.ShouldContain(Fact("Member ID", NotRecorded));
        body.ShouldContain(Fact("Pre-authorisation", "PA-2026-0042"));
        Body(Print() with { Cover = Cover() with { PreAuthorizationNumber = null } }).ShouldContain(Fact("Pre-authorisation", NotRecorded));
    }

    [Fact]
    public void A_stay_the_patient_pays_for_that_is_not_medico_legal_has_no_insurance_block()
    {
        Body(Print() with { Stay = Stay() }).ShouldNotContain("Insurance and medico-legal");
    }

    [Fact]
    public void A_medico_legal_stay_prints_its_number_police_station_injury_and_alcohol_and_that_the_fir_is_not_recorded()
    {
        var print = Print() with
        {
            Stay = Stay() with { IsMlc = true, MlcNumber = "MLC-2026-0007" },
            Mlc = new DischargeSummaryMlc("MLC-2026-0007", MlcCause.RoadTrafficAccident, new DateTimeOffset(2026, 9, 20, 8, 15, 0, Ist), false, "Shivajinagar"),
        };

        var body = Body(print);

        body.ShouldContain("<h3>Insurance and medico-legal</h3>");
        body.ShouldNotContain("Insurer / payer");
        body.ShouldContain(Fact("Medico-legal case", "Yes"));
        body.ShouldContain(Fact("MLC number", "MLC-2026-0007"));
        body.ShouldContain(Fact("Police station", "Shivajinagar"));
        body.ShouldContain(Fact("FIR number", NotRecorded));
        body.ShouldContain(Fact("Injury", "Road traffic accident, 20 Sep 2026, 8:15 am"));
        body.ShouldContain(Fact("Smell of alcohol on arrival", "No"));
    }

    [Fact]
    public void Without_its_medico_legal_record_the_case_details_are_not_recorded()
    {
        var body = Body(Print() with { Stay = Stay() with { IsMlc = true, MlcNumber = "MLC-2026-0007" } });

        body.ShouldContain(Fact("MLC number", "MLC-2026-0007"));
        body.ShouldContain(Fact("Police station", NotRecorded));
        body.ShouldContain(Fact("Injury", NotRecorded));
        body.ShouldContain(Fact("Smell of alcohol on arrival", NotRecorded));
        Body(Print() with { Stay = Stay() with { IsMlc = true } }).ShouldContain(Fact("MLC number", NotRecorded));
    }

    [Theory]
    [InlineData(MlcCause.SexualAssault)]
    [InlineData(MlcCause.AcidAttack)]
    public void For_a_sexual_offence_or_an_acid_attack_only_the_case_number_and_police_station_are_printed(MlcCause cause)
    {
        var print = Print() with
        {
            Stay = Stay() with { IsMlc = true, MlcNumber = "MLC-2026-0009" },
            Mlc = new DischargeSummaryMlc("MLC-2026-0009", cause, new DateTimeOffset(2026, 9, 19, 23, 40, 0, Ist), true, "Shivajinagar"),
        };

        var body = Body(print);

        body.ShouldContain(Fact("Medico-legal case", "Yes"));
        body.ShouldContain(Fact("MLC number", "MLC-2026-0009"));
        body.ShouldContain(Fact("Police station", "Shivajinagar"));
        body.ShouldNotContain("<div class=\"label\">Injury</div>");
        body.ShouldNotContain("Smell of alcohol");
        body.ShouldNotContain("19 Sep 2026");
        body.ShouldNotContain("sexual");
        body.ShouldNotContain("assault");
        body.ShouldNotContain("acid");
        DischargeSummaryStayBlocks.CauseKey(cause).ShouldBeNull();
    }

    [Fact]
    public void Every_admission_kind_source_ending_and_printable_injury_cause_has_its_own_words()
    {
        List<string>[] keys =
        [
            [.. Enum.GetValues<StayAdmissionKind>().Select(DischargeSummaryStayBlocks.KindKey)],
            [.. Enum.GetValues<StayAdmissionSource>().Select(DischargeSummaryStayBlocks.SourceKey)],
            [.. Enum.GetValues<StayEnding>().Select(DischargeSummaryStayBlocks.EndingKey)],
            [.. Enum.GetValues<MlcCause>().Except([MlcCause.SexualAssault, MlcCause.AcidAttack]).Select(c => DischargeSummaryStayBlocks.CauseKey(c)!)],
        ];

        foreach (var set in keys)
        {
            set.ShouldBeUnique();
            set.ShouldAllBe(key => key != null && DocumentText.English[key].Length > 0);
        }
    }

    [Fact]
    public void A_verified_coding_prints_its_date_and_its_diagnoses_with_the_provisional_diagnosis_of_the_admission()
    {
        var coding = new DischargeSummaryCoding(CodingStatus.Verified, new DateTimeOffset(2026, 9, 27, 11, 0, 0, Ist), [Nstemi, Diabetes], []);

        var body = Body(Print() with { Stay = Stay(), Coding = coding });

        body.ShouldContain(Fact("Provisional diagnosis at admission", "Chest pain, query acute coronary syndrome"));
        body.ShouldContain(Fact("Coding (medical records)", "verified 27 Sep 2026"));
        body.ShouldContain("<tr><td>Primary</td><td>I21.4</td><td>Acute subendocardial myocardial infarction</td></tr>");
        body.ShouldContain("<tr><td>Additional</td><td>E11.9</td><td>Type 2 diabetes mellitus without complications</td></tr>");
    }

    [Fact]
    public void A_coding_not_yet_verified_says_where_it_stands()
    {
        var stay = Stay() with { ProvisionalDiagnosis = null };
        var coded = new DischargeSummaryCoding(CodingStatus.Coded, null, [], []);

        var body = Body(Print() with { Stay = stay, Coding = coded });

        body.ShouldContain(Fact("Provisional diagnosis at admission", NotRecorded));
        body.ShouldContain(Fact("Coding (medical records)", "coded, awaiting verification"));
        body.ShouldNotContain("<td>Primary</td>");
        Body(Print() with { Stay = stay }).ShouldContain(Fact("Coding (medical records)", "pending with medical records"));
        Body(Print() with { Coding = coded with { Status = CodingStatus.Pending } }).ShouldContain(Fact("Coding (medical records)", "pending with medical records"));
    }

    [Fact]
    public void Each_critical_care_period_is_printed_with_the_reason_for_the_move()
    {
        var body = Body(Print() with { Stay = Stay() });

        body.ShouldContain("<h3>Critical care</h3>");
        body.ShouldContain("<tr><td>ICU</td><td>22 Sep 2026, 3:00 pm</td><td>24 Sep 2026, 9:00 am</td><td>Falling oxygen saturation</td></tr>");
        Table(body, "Critical care").ShouldNotContain("General Ward");
    }

    [Fact]
    public void A_patient_admitted_straight_to_critical_care_is_said_to_be_so_and_a_move_without_a_reason_is_not_recorded()
    {
        var stay = Stay() with
        {
            Beds =
            [
                new StayBedPeriod("ICU", "ICU-03", null, true, AdmittedAt, ToIcu, null),
                new StayBedPeriod("General Ward", "W-07", "General ward", false, ToIcu, BackToWard, "Stable off oxygen"),
                new StayBedPeriod("HDU", "HDU-02", "HDU", true, BackToWard, DischargedAt, null),
            ],
        };

        var body = Body(Print() with { Stay = stay });

        body.ShouldContain($"<tr><td>ICU</td><td>ICU-03</td><td>{NotRecorded} (critical care)</td>");
        body.ShouldContain("<tr><td>ICU</td><td>20 Sep 2026, 10:30 am</td><td>22 Sep 2026, 3:00 pm</td><td>admitted to critical care</td></tr>");
        body.ShouldContain($"<tr><td>HDU</td><td>24 Sep 2026, 9:00 am</td><td>25 Sep 2026, 11:00 am</td><td>{NotRecorded}</td></tr>");
        Table(body, "Critical care").ShouldNotContain("General Ward");
    }

    [Fact]
    public void A_stay_without_critical_care_has_no_critical_care_block()
    {
        var stay = Stay() with { Beds = [new StayBedPeriod("General Ward", "W-12", "General ward", false, AdmittedAt, DischargedAt, null)] };

        Body(Print() with { Stay = stay }).ShouldNotContain("<h3>Critical care</h3>");
    }

    [Fact]
    public void An_operation_prints_its_team_the_signed_note_every_implant_and_the_procedure_codes()
    {
        var coding = new DischargeSummaryCoding(CodingStatus.Verified, new DateTimeOffset(2026, 9, 27, 11, 0, 0, Ist), [Nstemi], [KneeReplacement]);

        var body = Body(Print() with { Operations = [Knee()], Coding = coding });

        body.ShouldContain("<h3>Operations</h3>");
        body.ShouldContain("<div class=\"head\">21 Sep 2026 9:10 am–11:25 am · Total knee replacement (hospital code ORTH-TKR)</div>");
        body.ShouldContain(Fact("Side", "Left"));
        body.ShouldContain(Fact("Surgeon", "Dr Rahul Desai"));
        body.ShouldContain(Fact("Assistants", "Dr Meera Iyer, Dr Nikhil Shah"));
        body.ShouldContain(Fact("Anaesthetist", "Dr Sanjay Kulkarni"));
        body.ShouldContain(Fact("Anaesthesia", "Spinal with femoral nerve block"));
        body.ShouldContain(Fact("Findings", "Grade IV osteoarthritis, medial compartment"));
        body.ShouldContain(Fact("Blood loss", "250 ml"));
        body.ShouldContain(Fact("Drains", "One suction drain"));
        body.ShouldContain(Fact("Specimens sent", "Bone cuts (histopathology)"));
        body.ShouldContain(Fact("Complications", "None"));
        body.ShouldContain("<tr><th>Implant</th><th>Brand</th><th>Manufacturer</th><th>Size / specification</th><th>Lot</th><th>Serial</th><th>Qty</th></tr>");
        body.ShouldContain(
            "<tr><td>Femoral component</td><td>Example Knee</td><td>Example Orthopaedics</td><td>Size 4, left</td><td>LOT-77A</td><td>SN-000123</td><td>1</td></tr>");
        body.ShouldContain($"<tr><td>Bone cement</td><td>{NotRecorded}</td><td>{NotRecorded}</td><td>40 g</td><td>LOT-9</td><td>{NotRecorded}</td><td>1.5</td></tr>");
        body.ShouldContain("<div class=\"head\">Procedure codes (ICD-10-PCS)</div>");
        body.ShouldContain("<tr><td>0SRD0J9</td><td>Replacement of Left Knee Joint with Synthetic Substitute, Cemented, Open Approach</td></tr>");
    }

    [Fact]
    public void Before_the_operation_note_is_signed_its_findings_are_not_printed()
    {
        var op = Knee() with
        {
            Procedure = "Microdiscectomy",
            ServiceCode = null,
            SiteLevel = "L4–L5",
            Surgeon = null,
            Assistants = [],
            Anaesthetist = null,
            NoteSignedAt = null,
            Implants = [],
        };

        var body = Body(Print() with { Operations = [op] });

        body.ShouldContain("<div class=\"head\">21 Sep 2026 9:10 am–11:25 am · Microdiscectomy</div>");
        body.ShouldContain(Fact("Side", "Left, L4–L5"));
        body.ShouldContain(Fact("Surgeon", NotRecorded));
        body.ShouldNotContain("<div class=\"label\">Assistants</div>");
        body.ShouldNotContain("<div class=\"label\">Anaesthetist</div>");
        body.ShouldContain(Fact("Findings", "<span class=\"not-recorded\">operation note not signed yet</span>"));
        body.ShouldNotContain("Grade IV osteoarthritis");
        body.ShouldNotContain("Blood loss");
        body.ShouldNotContain("<th>Implant</th>");
        body.ShouldNotContain("Procedure codes");
        Body(Print() with { Operations = [Knee() with { Side = null }] }).ShouldNotContain("<div class=\"label\">Side</div>");
    }

    [Fact]
    public void The_procedure_codes_are_printed_without_a_theatre_record_and_neither_leaves_the_block_out()
    {
        var body = Body(Print() with { Coding = new DischargeSummaryCoding(CodingStatus.Coded, null, [], [KneeReplacement]) });

        body.ShouldContain("<h3>Operations</h3>");
        body.ShouldContain("<tr><td>0SRD0J9</td>");
        body.ShouldNotContain("Surgeon");
        Body(Print()).ShouldNotContain("<h3>Operations</h3>");
    }

    [Fact]
    public void A_death_is_a_death_summary_with_the_time_the_causes_in_order_and_the_certificate()
    {
        var died = new DateTimeOffset(2026, 9, 25, 4, 20, 0, Ist);
        var print = Print() with
        {
            Stay = Stay(StayEnding.Expired) with { DischargedAt = died },
            Death = new DischargeSummaryDeath(
                died,
                [new CauseOfDeath("Cardiogenic shock", "6 hours"), new CauseOfDeath("Acute subendocardial myocardial infarction", "5 days"), new CauseOfDeath("Type 2 diabetes mellitus", null)],
                "MCCD-2026-0031"),
        };

        var body = Body(print);

        body.ShouldContain("<h2 class=\"summary-title\">Death summary</h2>");
        DischargeSummaryDocument.Footer(print).ShouldStartWith("Asha Rao · UHID NH-000123 · Death summary");
        body.ShouldContain(Fact("Discharged", "25 Sep 2026, 4:20 am · died"));
        body.ShouldContain("<h3>Outcome</h3>");
        body.ShouldContain(Fact("Date and time of death", "25 Sep 2026, 4:20 am"));
        body.ShouldContain(Fact(
            "Cause of death",
            "<div>(a) Cardiogenic shock — 6 hours</div><div>(b) Acute subendocardial myocardial infarction — 5 days</div><div>(c) Type 2 diabetes mellitus</div>"));
        body.ShouldContain(Fact("Medical certificate of cause of death", "issued, no. MCCD-2026-0031"));
    }

    [Fact]
    public void A_death_without_its_certificate_on_record_says_what_is_missing()
    {
        var body = Body(Print() with { Stay = Stay(StayEnding.Expired) with { CertificatePendingPostMortem = true } });

        body.ShouldContain("<h2 class=\"summary-title\">Death summary</h2>");
        body.ShouldContain(Fact("Date and time of death", NotRecorded));
        body.ShouldContain(Fact("Cause of death", NotRecorded));
        body.ShouldContain(Fact("Medical certificate of cause of death", "awaiting the post-mortem"));
        Body(Print() with { Stay = Stay(StayEnding.Expired) with { DeathCertificateNumber = "MCCD-2026-0032" } })
            .ShouldContain(Fact("Medical certificate of cause of death", "issued, no. MCCD-2026-0032"));
        Body(Print() with { Stay = Stay(StayEnding.Expired) }).ShouldContain(Fact("Medical certificate of cause of death", NotRecorded));
    }

    [Fact]
    public void A_stay_left_against_advice_prints_the_reason_who_explained_the_risks_who_signed_and_the_witness()
    {
        var stay = Stay(StayEnding.Lama) with
        {
            DischargeNotes = "Family wishes to continue treatment nearer home",
            AgainstAdvice = new StayAgainstAdvice(StayFormSigner.Relative, "Ravi Rao", "son", "Dr Kavita Menon", "Leela Thomas, staff nurse", true),
        };
        var print = Print() with { Stay = stay };

        var body = Body(print);

        body.ShouldContain("<h2 class=\"summary-title\">Discharge summary — left against medical advice</h2>");
        DischargeSummaryDocument.Footer(print).ShouldStartWith("Asha Rao · UHID NH-000123 · Discharge summary — left against medical advice");
        body.ShouldContain(Fact("Discharged", "25 Sep 2026, 11:00 am · left against medical advice (LAMA)"));
        body.ShouldContain(Fact("Reason given", "Family wishes to continue treatment nearer home"));
        body.ShouldContain(Fact("Risks explained by", "Dr Kavita Menon"));
        body.ShouldContain(Fact("Form signed by", "Ravi Rao, son"));
        body.ShouldContain(Fact("Witness", "Leela Thomas, staff nurse"));
        body.ShouldContain(Fact("Signed form on file", "Yes"));
        body.ShouldContain("<div class=\"ack-text small\">");
    }

    [Fact]
    public void A_discharge_against_advice_without_its_form_says_each_part_is_not_recorded()
    {
        var body = Body(Print() with { Stay = Stay(StayEnding.Dama) });

        body.ShouldContain("<h2 class=\"summary-title\">Discharge summary — left against medical advice</h2>");
        body.ShouldContain(Fact("Discharged", "25 Sep 2026, 11:00 am · discharged against medical advice (DAMA)"));
        body.ShouldContain(Fact("Reason given", NotRecorded));
        body.ShouldContain(Fact("Risks explained by", NotRecorded));
        body.ShouldContain(Fact("Form signed by", NotRecorded));
        body.ShouldContain(Fact("Witness", NotRecorded));
        body.ShouldContain(Fact("Signed form on file", NotRecorded));
    }

    [Theory]
    [InlineData(StayFormSigner.Patient, null, null, "the patient")]
    [InlineData(StayFormSigner.RefusedToSign, null, null, "refused to sign")]
    [InlineData(StayFormSigner.Relative, "Ravi Rao", null, "Ravi Rao")]
    [InlineData(StayFormSigner.Relative, null, "son", "son")]
    [InlineData(StayFormSigner.Relative, null, null, NotRecorded)]
    public void The_form_names_who_signed_it(StayFormSigner signer, string? name, string? relationship, string expected)
    {
        var stay = Stay(StayEnding.Lama) with { AgainstAdvice = new StayAgainstAdvice(signer, name, relationship, null, null, false) };

        var body = Body(Print() with { Stay = stay });

        body.ShouldContain(Fact("Form signed by", expected));
        body.ShouldContain(Fact("Signed form on file", "No"));
    }

    [Fact]
    public void A_transfer_out_says_where_and_why()
    {
        var body = Body(Print() with { Stay = Stay(StayEnding.Referred) with { DischargeNotes = "To a tertiary cardiac centre for bypass surgery" } });

        body.ShouldContain("<h2 class=\"summary-title\">Discharge summary — transferred</h2>");
        body.ShouldContain(Fact("Discharged", "25 Sep 2026, 11:00 am · transferred to another hospital"));
        body.ShouldContain(Fact("Transferred to, and why", "To a tertiary cardiac centre for bypass surgery"));
        Body(Print() with { Stay = Stay(StayEnding.Referred) }).ShouldContain(Fact("Transferred to, and why", NotRecorded));
    }

    [Fact]
    public void An_absconding_prints_the_wards_report_and_asks_no_one_to_acknowledge_the_summary()
    {
        var stay = Stay(StayEnding.Absconded) with
        {
            Absconding = new StayAbsconding(
                new DateTimeOffset(2026, 9, 23, 22, 45, 0, Ist), "Ward sister and security", true, "Shivajinagar", "DD-114/2026", true, "Ravi Rao (son)"),
        };

        var body = Body(Print() with { Stay = stay });

        body.ShouldContain("<h2 class=\"summary-title\">Summary of stay — absconded</h2>");
        body.ShouldContain(Fact("Last seen", "23 Sep 2026, 10:45 pm"));
        body.ShouldContain(Fact("Searched by", "Ward sister and security"));
        body.ShouldContain(Fact("Police informed", "Yes, Shivajinagar, DD-114/2026"));
        body.ShouldContain(Fact("Relatives informed", "Yes, Ravi Rao (son)"));
        body.ShouldNotContain("I have received this summary");
        body.ShouldNotContain("ack-text");
    }

    [Fact]
    public void An_absconding_without_the_wards_report_says_each_part_is_not_recorded()
    {
        var body = Body(Print() with { Stay = Stay(StayEnding.Absconded) });

        body.ShouldContain(Fact("Last seen", NotRecorded));
        body.ShouldContain(Fact("Searched by", NotRecorded));
        body.ShouldContain(Fact("Police informed", NotRecorded));
        body.ShouldContain(Fact("Relatives informed", NotRecorded));

        var told = Body(Print() with { Stay = Stay(StayEnding.Absconded) with { Absconding = new StayAbsconding(null, null, false, null, null, false, null) } });
        told.ShouldContain(Fact("Police informed", "No"));
        told.ShouldContain(Fact("Relatives informed", "No"));
    }

    [Fact]
    public void A_routine_discharge_has_no_outcome_block_and_asks_the_patient_or_attendant_to_acknowledge_the_summary()
    {
        var body = Body(Print() with { Stay = Stay() });

        body.ShouldNotContain("<h3>Outcome</h3>");
        body.ShouldContain("<div class=\"ack-text small\">I have received this summary and it has been explained to me.</div>");
        body.ShouldContain("<div class=\"line\">Signature of patient / attendant</div>");
        body.ShouldContain("<div class=\"line\">Name and relationship to the patient</div>");
        body.ShouldContain("<div class=\"line\">Date and time</div>");
    }

    [Fact]
    public void The_record_blocks_sit_beside_the_doctors_sections_in_the_order_of_the_claim_format_and_carry_no_amount()
    {
        var body = Body(Full(StayEnding.Lama));

        string[] marks =
        [
            "<h2 class=\"summary-title\">Discharge summary — left against medical advice</h2>", "<h3>Stay</h3>", "<h3>Insurance and medico-legal</h3>",
            "<h3>Diagnosis</h3>", "<div class=\"label\">Coding (medical records)</div>", "<h3>Presenting complaints</h3>", "<h3>Course in hospital</h3>",
            "<h3>Critical care</h3>", "<h3>Procedures</h3>", "<h3>Operations</h3>", "<h3>Investigations</h3>", "<h3>Condition at discharge</h3>",
            "<h3>Medicines on discharge</h3>", "<h3>Advice</h3>", "<h3>Follow-up</h3>", "<h3>Outcome</h3>",
            "In an emergency, come to the hospital casualty or call 020 4000 1000.", "<div class=\"line\">Dr Kavita Menon</div>", "<div class=\"ack-text small\">",
        ];
        var positions = marks.Select(m => body.IndexOf(m, StringComparison.Ordinal)).ToList();
        positions.ShouldAllBe(p => p >= 0);
        positions.ShouldBe(positions.Order().ToList());
        body.ShouldNotContain("₹");
    }

    [Fact]
    public void Text_from_the_records_is_encoded()
    {
        var stay = Stay() with { Beds = [new StayBedPeriod("<b>ICU</b>", "B1", null, true, AdmittedAt, DischargedAt, null)] };
        var op = Knee() with { Procedure = "<script>alert(1)</script>", Implants = [new StayImplant("<i>Stent</i>", null, null, null, null, null, 1m)] };
        var coding = new DischargeSummaryCoding(CodingStatus.Coded, null, [Nstemi with { Title = "<u>MI</u>" }], []);

        var body = Body(Print() with { Stay = stay, Operations = [op], Coding = coding });

        body.ShouldContain("&lt;b&gt;ICU&lt;/b&gt;");
        body.ShouldContain("&lt;i&gt;Stent&lt;/i&gt;");
        body.ShouldNotContain("<script");
        body.ShouldNotContain("<b>");
        body.ShouldNotContain("<i>");
        body.ShouldNotContain("<u>");
    }

    [Fact]
    public void For_a_patient_who_reads_hindi_or_tamil_the_record_blocks_are_in_their_language()
    {
        var print = Full(StayEnding.Normal);

        var hindi = DischargeSummaryDocument.Build(print, null, null, text: DocumentText.Hindi).ToHtml();
        hindi.ShouldContain("<h3>भर्ती का विवरण</h3>");
        hindi.ShouldContain(Fact("आईपी नंबर", "IP-2026-000456"));
        hindi.ShouldContain(Fact("भर्ती की अवधि", "5 दिन (आधी रात की गिनती से)"));
        hindi.ShouldContain("<h3>बीमा और मेडिको-लीगल</h3>");
        hindi.ShouldContain(Fact("मेडिको-लीगल केस", "नहीं"));
        hindi.ShouldContain("मुझे यह सारांश मिल गया है और मुझे समझा दिया गया है।");
        hindi.ShouldNotContain("Length of stay");
        hindi.ShouldNotContain("Insurance and medico-legal");

        var tamil = DischargeSummaryDocument.Build(print, null, null, text: DocumentText.Tamil).ToHtml();
        tamil.ShouldContain("<h3>மருத்துவமனையில் தங்கிய விவரம்</h3>");
        tamil.ShouldContain(Fact("தங்கிய நாட்கள்", "5 நாட்கள் (நள்ளிரவுக் கணக்கின்படி)"));
        tamil.ShouldContain(Fact("மருத்துவ-சட்ட வழக்கு (எம்எல்சி)", "இல்லை"));
        tamil.ShouldNotContain("Length of stay");
    }

    private static string Body(DischargeSummaryPrint print) => DischargeSummaryDocument.Body(print, null, null).ToString();

    /// <summary>The block under a heading, to its table's end.</summary>
    private static string Table(string body, string heading)
    {
        var start = body.IndexOf($"<h3>{heading}</h3>", StringComparison.Ordinal);
        start.ShouldBeGreaterThanOrEqualTo(0);
        return body[start..body.IndexOf("</table>", start, StringComparison.Ordinal)];
    }

    private static string Fact(string label, string value) => $"<div class=\"label\">{label}</div><div>{value}</div>";

    private static DischargeSummaryPrint Print() => DischargeSummaryDocumentTests.Print();

    private static DischargeSummaryPrint Full(StayEnding ending) => Print() with
    {
        Stay = Stay(ending),
        Cover = Cover(),
        Operations = [Knee()],
        Coding = new DischargeSummaryCoding(CodingStatus.Verified, new DateTimeOffset(2026, 9, 27, 11, 0, 0, Ist), [Nstemi, Diabetes], [KneeReplacement]),
    };

    /// <summary>
    /// Admitted from the emergency department to a ward, moved to the ICU on the 22nd and back on the 24th, discharged on the
    /// 25th: five days at the midnight census, two of them in critical care.
    /// </summary>
    private static StayDetails Stay(StayEnding? ending = StayEnding.Normal) => new(
        Guid.NewGuid(), "IP-2026-000456", Guid.NewGuid(), StayAdmissionKind.Emergency, StayAdmissionSource.Emergency, AdmittedAt,
        "Chest pain, query acute coronary syndrome", null, false, null, new DateTimeOffset(2026, 9, 25, 9, 0, 0, Ist), ending, DischargedAt, null,
        [
            new StayBedPeriod("General Ward", "W-12", "General ward", false, AdmittedAt, ToIcu, null),
            new StayBedPeriod("ICU", "ICU-03", "ICU", true, ToIcu, BackToWard, "Falling oxygen saturation"),
            new StayBedPeriod("General Ward", "W-07", "General ward", false, BackToWard, DischargedAt, null),
        ],
        new StayDays(5, 2, false));

    private static StayCover Cover() => new("Example General Insurance", "Example Health TPA", "XXXXXX4321", "M-778899", "PA-2026-0042", "AL-12345");

    private static StayOperation Knee() => new(
        Guid.NewGuid(), "OT-2026-0012", "Total knee replacement", "ORTH-TKR", "Left", null, "Dr Rahul Desai", ["Dr Meera Iyer", "Dr Nikhil Shah"],
        "Dr Sanjay Kulkarni", "Spinal with femoral nerve block", new DateTimeOffset(2026, 9, 21, 9, 10, 0, Ist), new DateTimeOffset(2026, 9, 21, 11, 25, 0, Ist),
        new DateTimeOffset(2026, 9, 21, 12, 0, 0, Ist), "Grade IV osteoarthritis, medial compartment", 250, "One suction drain", ["Bone cuts (histopathology)"], "None",
        [
            new StayImplant("Femoral component", "Example Knee", "Example Orthopaedics", "Size 4, left", "LOT-77A", "SN-000123", 1m),
            new StayImplant("Bone cement", null, null, "40 g", "LOT-9", null, 1.5m),
        ]);
}
