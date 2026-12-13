using System.Globalization;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Features.Inpatient;
using HyFib.HealthCare360.Platform.Documents;

namespace HyFib.HealthCare360.Modules.Billing.Documents;

/// <summary>
/// The provisional bill as it goes to the insurer or TPA (docs/design/insurance-claim-documents.md, section 4, and its
/// specimen): a statement of the stay's charges at a stated time, computed as the final bill will be, and never a bill. Its
/// blocks print in the specimen's order: 1 the header, 2 the patient and stay, 3 the payer and approvals, 4 the summary by
/// claim head, 5 the room and ICU by day, 8 the totals A to E, 9 the patient-share estimate, 7 the non-payable items with
/// their reasons, 10 the declarations and signatures, 11 the enclosures, and 6, the lines by head and day, last as an annex.
/// What HC360 does not record yet is printed as a marked gap with its id in the design (G1 the ROHINI ID, G2 the pre-auth's
/// estimate by head, G3 the policy's room and ICU limits, G8 implant supplier invoices, G13 a non-payable store item, G14 a
/// medicine's expiry and MRP), for the desk to complete by hand; nothing is estimated in its place. In English, the
/// language of the insurers' and TPAs' desks; a preview, not yet recorded as sent, is stamped so.
/// </summary>
internal static class ProvisionalBillDocument
{
    public const string Title = "Provisional bill for insurance approval — not a tax invoice";

    // The bill's header styles (BillDocument), and the blocks' own.
    private const string Styles = """
        .pb { font-size: 9.5pt; }
        .hdr td { vertical-align: top; }
        .h-org { display: flex; gap: 10px; align-items: flex-start; }
        .h-logo { max-height: 18mm; max-width: 40mm; object-fit: contain; }
        .h-name { font-size: 15px; font-weight: 700; color: #045E80; }
        .h-title { font-size: 12.5px; font-weight: 700; text-transform: uppercase; letter-spacing: .4px; max-width: 95mm; margin-left: auto; }
        .ids { margin-top: 2px; }
        .block { margin-top: 10px; }
        .block > h3 { font-size: 10.5pt; border-bottom: 1.5px solid #045E80; padding-bottom: 1px; margin-bottom: 4px; }
        .block > h3 .no { display: inline-block; min-width: 16px; margin-right: 4px; color: #045E80; }
        .block > h3 .sub { font-weight: 400; font-size: 8.5pt; color: #555; margin-left: 6px; }
        .kv { display: grid; grid-template-columns: auto 1fr auto 1fr auto 1fr; gap: 2px 10px; }
        .kv .k { color: #555; white-space: nowrap; }
        .kv .wide { grid-column: span 5; }
        table.t th { border-bottom: 1px solid #555; background: #F2F2F2; font-size: 8.5pt; }
        table.t td { border-bottom: 1px solid #E3E3E3; font-size: 8.5pt; }
        table.t tr.tot td { font-weight: 700; border-top: 1px solid #555; }
        table.t tr.head td { font-weight: 700; background: #F7F7F7; }
        .n { text-align: right; white-space: nowrap; font-variant-numeric: tabular-nums; }
        .gap { color: #8A5A00; font-style: italic; }
        .gap b { font-style: normal; border: 1px solid #8A5A00; border-radius: 3px; padding: 0 3px; font-size: 7.5pt; margin-left: 3px; }
        .np { font-weight: 700; color: #B10E1C; }
        .note { margin-top: 3px; }
        .totals { width: 62%; margin-left: auto; }
        .totals td { padding: 2px 4px; }
        .totals td.n { width: 28%; }
        .totals tr.strong td { font-weight: 700; border-top: 1px solid #555; }
        .checks { list-style: none; padding: 0; margin: 0; }
        .checks li::before { content: ""; display: inline-block; width: 9px; height: 9px; border: 1px solid #333; margin-right: 6px; vertical-align: -1px; }
        .signs { display: grid; grid-template-columns: 1fr 1fr 1fr; gap: 16px; margin-top: 26px; break-inside: avoid; }
        .signs div { border-top: 1px solid #333; padding-top: 2px; font-size: 8pt; color: #333; }
        .annex { break-before: page; }
        .stamp { position: fixed; top: 38%; left: 6%; font-size: 44px; color: rgba(200,0,0,.16); transform: rotate(-24deg); font-weight: 800; letter-spacing: 4px; }

        """;

    /// <summary>The provisional bill under the letterhead of the stay's facility, as the template of its type says.</summary>
    public static async Task<PrintableDocument> BuildAsync(ProvisionalBillDto bill, DocumentAssets assets, CancellationToken cancellationToken) =>
        Build(bill, await assets.LetterheadAsync(bill.FacilityId, PrintTemplateCatalog.ProvisionalBill, cancellationToken));

    public static PrintableDocument Build(ProvisionalBillDto bill, DocumentLetterhead letterhead) => new()
    {
        Title = bill.Number is { } number ? $"Provisional bill {number}" : $"Provisional bill of {bill.Stay.AdmissionNumber} (preview)",
        FileName = bill.Number is { } file ? $"provisional-bill-{file}" : $"provisional-bill-{bill.Stay.AdmissionNumber}-preview",
        Footer = $"Provisional bill {bill.Number ?? "(preview, not recorded)"} · IP no. {bill.Stay.AdmissionNumber} · as at {DocumentFormat.DateTime(bill.AsAt)} · not a tax invoice",
        Styles = Styles,
        Template = letterhead.Template,
        Body = Html.Of($"""
            <div class="pb">
              {(bill.Number is null ? Html.Of($"<div class=\"stamp\">PREVIEW — NOT RECORDED</div>") : Html.Empty)}
              {Header(bill, letterhead)}
              {PatientAndStay(bill)}
              {PayerAndApprovals(bill)}
              {SummaryByHead(bill)}
              {RoomsByDay(bill)}
              {Totals(bill)}
              {PatientShare(bill)}
              {NonPayable(bill)}
              {Declarations(bill)}
              {Enclosures(bill)}
              {BreakUp(bill)}
            </div>
            """),
    };

    /// <summary>The purpose as the print and the audit trail say it.</summary>
    public static string PurposeLabel(ProvisionalBillPurpose purpose) => purpose switch
    {
        ProvisionalBillPurpose.Enhancement => "enhancement",
        ProvisionalBillPurpose.FinalAuthorisation => "final authorisation",
        ProvisionalBillPurpose.QueryReply => "reply to a query",
        _ => purpose.ToString(),
    };

    // 1: the bill's header, its number (a preview's the number it would take), time and purpose, and the earlier ones sent.
    private static Html Header(ProvisionalBillDto bill, DocumentLetterhead letterhead)
    {
        var earlier = bill.Earlier.Count == 0
            ? "none"
            : string.Join("; ", bill.Earlier.Select(e => $"{e.Number}, {DocumentFormat.DateTime(e.AsAt)}, {PurposeLabel(e.Purpose)}"));
        (string, string)[] meta =
        [
            ("Number", bill.Number ?? $"{ProvisionalBill.NumberFor(bill.Stay.AdmissionNumber, bill.Sequence)} (preview, not recorded)"),
            ("As at", DocumentFormat.DateTime(bill.AsAt)),
            ("Purpose", PurposeLabel(bill.Purpose)),
            ("Earlier", earlier),
        ];
        return Html.Of($"""
            {BillDocument.Header(letterhead, Title, meta)}
            <div class="ids small">NABH {Text(letterhead.NabhNumber)} · HFR ID {Text(bill.HfrId)} · ROHINI ID {Gap("not recorded", "G1")}</div>
            """);
    }

    // 2: who, which stay, which beds, and what is wrong: the verified coding, else the pre-auth's diagnosis.
    private static Html PatientAndStay(ProvisionalBillDto bill)
    {
        var (patient, stay) = (bill.Patient, bill.Stay);
        var sex = patient.Gender switch
        {
            Gender.Male => "M",
            Gender.Female => "F",
            null => null,
            _ => "O",
        };
        var admitted = stay.AdmissionKind is { } kind ? $"{DocumentFormat.DateTime(stay.AdmittedAt)} · {AdmissionKindLabel(kind)}" : DocumentFormat.DateTime(stay.AdmittedAt);
        var discharge = string.Join("; ", new[]
        {
            stay.DischargeAdvisedAt is { } advised ? $"advised {DocumentFormat.DateTime(advised)}" : "not yet advised",
            stay.ExpectedDischarge is { } expected ? $"expected {DocumentFormat.Date(expected)} (the pre-auth's expected stay)" : null,
        }.Where(part => part is not null));
        var days = stay.Days is { } d
            ? $"{d.LengthOfStay} {Plural(d.LengthOfStay, "day")} so far{(d.CriticalCareDays > 0 ? $", {d.CriticalCareDays} in critical care" : "")}"
            : null;
        var beds = stay.Beds.Count == 0
            ? NotRecorded()
            : Html.Join(stay.Beds.Select(b => Html.Of(
                $"<div>{b.Ward} · {b.Bed}{(b.RoomClass is { } room ? $" ({room})" : "")}: {DocumentFormat.DateTime(b.From)} to {(b.To is { } to ? DocumentFormat.DateTime(to) : "now")}</div>")));
        var coding = stay.CodingVerifiedAt is { } verified
            ? Html.Text($"verified by the medical records department {DocumentFormat.DateTime(verified)}")
            : Html.Of($"{Gap("not yet verified by the medical records department: the diagnosis and procedures are the pre-auth's", "")}");
        return Block("2", "Patient and stay", "admission · beds · diagnoses · coding", Html.Of($"""
            <div class="kv">
              {Fact("Name", Text(patient.Name))}{Fact("UHID", Text(patient.Uhid))}{Fact("IP no.", Text(stay.AdmissionNumber))}
              {Fact("Age / sex", Text(string.Join(" / ", new[] { patient.Age, sex }.Where(v => v is not null)) is { Length: > 0 } ageSex ? ageSex : null))}{Fact("Admitted", Text(admitted))}{Fact("Discharge", Text(discharge))}
              {Fact("Consultant", Text(stay.Consultant))}{Fact("Days", Text(days))}{Fact("Coding", coding)}
              {Wide("Beds", beds)}
              {Wide("Diagnosis", Codes(stay.Diagnoses, stay.PreAuthDiagnosis))}
              {Wide("Procedure", Codes(stay.Procedures, null))}
            </div>
            """));
    }

    // 3: the payer, the policy and every step of the approval, with what this bill asks.
    private static Html PayerAndApprovals(ProvisionalBillDto bill)
    {
        var cover = bill.Cover;
        var policy = string.Join(" · ", new[] { cover.PolicyNumber, cover.MemberId is { } member ? $"member {member}" : null }.Where(p => p is not null));
        return Block("3", "Payer and approvals", "policy · pre-auth · enhancements", Html.Of($"""
            <div class="kv">
              {Fact("Insurer", Text(cover.Payer))}{Fact("TPA", Text(cover.Tpa ?? "none"))}{Fact("Policy", Text(policy.Length > 0 ? policy : null))}
              {Fact("Sum insured", cover.SumInsured is { } sum ? Html.Text(DocumentFormat.Money(sum)) : NotRecorded())}{Fact("Co-pay", Text(CoPayLabel(cover.CoPayPercent)))}{Fact("Tariff plan", Text(cover.TariffPlan))}
              {Wide("Eligibility per day", Gap("the policy's room and ICU limits are not recorded", "G3"))}
            </div>
            <table class="t">
              <thead><tr><th>Step</th><th class="n">Requested</th><th class="n">Approved</th><th>Requested at</th><th>Answered at</th><th>Reference</th></tr></thead>
              <tbody>
                {Approvals(bill)}
              </tbody>
            </table>
            """));
    }

    private static Html Approvals(ProvisionalBillDto bill)
    {
        var thisBill = $"{(bill.Purpose == ProvisionalBillPurpose.Enhancement ? "Enhancement asked" : bill.Purpose == ProvisionalBillPurpose.FinalAuthorisation ? "Final authorisation asked" : "Reply to the query")} (this bill{(bill.Number is { } number ? $", {number}" : ", preview")})";
        var asked = Html.Of($"""
            <tr class="tot"><td>{thisBill}</td><td class="n">{DocumentFormat.Amount(bill.Totals.FurtherRequested)}</td><td class="n">—</td><td>{(bill.Number is null ? "not yet sent" : DocumentFormat.DateTime(bill.AsAt))}</td><td>—</td><td></td></tr>
            """);
        if (bill.Cover.PreAuth is not { } preAuth)
        {
            return Html.Of($"""
                <tr><td colspan="6" class="gap">No pre-auth with this payer is recorded for the stay.</td></tr>
                {asked}
                """);
        }

        var rows = new List<Html>
        {
            Html.Of($"""
                <tr><td>Pre-auth {preAuth.Number} · {PreAuthStatusLabel(preAuth.Status)}</td><td class="n">{DocumentFormat.Amount(preAuth.RequestedAmount)}</td><td class="n">{(preAuth.Status is PreAuthStatus.Approved or PreAuthStatus.PartiallyApproved ? DocumentFormat.Amount(preAuth.ApprovedAmount) : "—")}</td><td>{DocumentFormat.DateTime(preAuth.SubmittedAt)}</td><td>{DocumentFormat.DateTime(preAuth.ApprovedAt)}</td><td>{preAuth.ApprovalReference}</td></tr>
                """),
        };
        rows.AddRange(preAuth.Enhancements.Select((e, i) => Html.Of($"""
            <tr><td>Enhancement {i + 1} · {EnhancementStatusLabel(e.Status)}</td><td class="n">{DocumentFormat.Amount(e.RequestedAmount)}</td><td class="n">{(e.Status == EnhancementStatus.Approved ? DocumentFormat.Amount(e.ApprovedAmount) : "—")}</td><td>{DocumentFormat.DateTime(e.RequestedAt)}</td><td>{DocumentFormat.DateTime(e.RespondedAt)}</td><td>{e.Reference}</td></tr>
            """)));
        if (preAuth.FinalApprovedAmount is { } final)
        {
            rows.Add(Html.Of($"""
                <tr><td>Final authorisation</td><td class="n">—</td><td class="n">{DocumentFormat.Amount(final)}</td><td>—</td><td>{DocumentFormat.DateTime(preAuth.FinalApprovedAt)}</td><td></td></tr>
                """));
        }

        rows.Add(Html.Of($"""
            <tr class="tot"><td>Approved so far (D)</td><td class="n"></td><td class="n">{DocumentFormat.Amount(bill.Totals.ApprovedSoFar)}</td><td></td><td></td><td></td></tr>
            """));
        rows.Add(asked);
        return Html.Join(rows);
    }

    // 4: the cashless form's heads, each line under one, with what the payer's rules exclude and what is presented.
    private static Html SummaryByHead(ProvisionalBillDto bill)
    {
        var total = bill.Heads.Aggregate(
            (Charges: 0m, Discount: 0m, Tax: 0m, Net: 0m, NonPayable: 0m, Presented: 0m),
            (sum, h) => (sum.Charges + h.Charges, sum.Discount + h.Discount, sum.Tax + h.Tax, sum.Net + h.Net, sum.NonPayable + h.NonPayable, sum.Presented + h.Presented));
        var package = bill.Package is { } p
            ? Html.Of($"<div class=\"note small\">Package {p.Code} · {p.Name}: price {DocumentFormat.Money(p.Price)}; the services' charges {DocumentFormat.Money(p.Actuals)}, of which the package covers {DocumentFormat.Money(p.Covered)} and {DocumentFormat.Money(p.BeyondPackage)} is beyond it.</div>")
            : Html.Empty;
        var asked = bill.Cover.PreAuth is { } preAuth ? $" (the pre-auth asked {DocumentFormat.Money(preAuth.RequestedAmount)} in all)" : "";
        return Block("4", "Summary by head", "the heads of the cashless request form · mapped by service code", Html.Of($"""
            <table class="t">
              <thead><tr><th>Head</th><th class="n">Charges</th><th class="n">Discount</th><th class="n">GST</th><th class="n">Net</th><th class="n">Non-payable</th><th class="n">Presented to insurer</th><th>Priced by room</th></tr></thead>
              <tbody>
                {Html.Join(bill.Heads.Select(h => Html.Of($"""
                    <tr><td>{h.Name}</td><td class="n">{Amount(h.Charges)}</td><td class="n">{Amount(h.Discount)}</td><td class="n">{Amount(h.Tax)}</td><td class="n">{Amount(h.Net)}</td><td class="n">{Amount(h.NonPayable)}</td><td class="n">{Amount(h.Presented)}</td><td>{h.RoomPricing}</td></tr>
                    """)))}
                <tr class="tot"><td>Total</td><td class="n">{Amount(total.Charges)}</td><td class="n">{Amount(total.Discount)}</td><td class="n">{Amount(total.Tax)}</td><td class="n">{Amount(total.Net)}</td><td class="n">{Amount(total.NonPayable)}</td><td class="n">{Amount(total.Presented)}</td><td></td></tr>
              </tbody>
            </table>
            {package}
            <div class="note small">Discount is the package's cover, the tariff's discount and any discount given on the bill. The pre-auth's estimate by head: {Gap($"not recorded{asked}", "G2")}</div>
            """));
    }

    // 5: each day's bed with its ward, its rent and GST: what the insurer compares with the policy's room and ICU limits.
    private static Html RoomsByDay(ProvisionalBillDto bill)
    {
        var beds = bill.Lines.Where(l => l.Line.Category == ServiceCategory.BedCharge || l.Line.ServiceCode.StartsWith("BED-", StringComparison.Ordinal)).ToList();
        var policy = bill.Stay.Days switch
        {
            { CalendarDays: true } => "bed days are calendar days (facility setting)",
            { CalendarDays: false } => "a bed day at each midnight census (facility setting)",
            null => "the bed-day policy is not known",
        };
        var rows = beds.Count == 0
            ? Html.Of($"<tr><td colspan=\"7\">No bed is charged yet.</td></tr>")
            : Html.Join(beds.Select(b => Html.Of($"""
                <tr><td>{DocumentFormat.Date(b.Line.ServiceDate)}</td><td>{Ward(bill.Stay.Beds, b.Line)}</td><td class="n">{DocumentFormat.Amount(b.Line.UnitPrice)}</td><td>{Gap("", "G3")}</td><td>{Gap("", "G3")}</td><td class="n">{Amount(Tax(b.Line))}</td><td class="n">{DocumentFormat.Amount(b.Line.NetAmount)}</td></tr>
                """)));
        return Block("5", "Room and ICU by day", policy, Html.Of($"""
            <table class="t">
              <thead><tr><th>Day</th><th>Ward · bed class</th><th class="n">Tariff</th><th>Eligibility</th><th>Excess</th><th class="n">GST</th><th class="n">Day total</th></tr></thead>
              <tbody>{rows}</tbody>
            </table>
            <div class="note small">Eligibility and excess: {Gap("the policy's room and ICU limits are not recorded, so neither is worked out here", "G3")}</div>
            """));
    }

    // 8: A to E, and the final bill they come from.
    private static Html Totals(ProvisionalBillDto bill)
    {
        var t = bill.Totals;
        return Block("8", "Totals", null, Html.Of($"""
            <table class="totals">
              <tr><td>A · Net charges</td><td class="n">{DocumentFormat.Money(t.NetCharges)}</td></tr>
              <tr><td>B · Non-payable (block 7)</td><td class="n">{DocumentFormat.Money(t.NonPayable)}</td></tr>
              <tr><td>C · Presented to the insurer (A − B)</td><td class="n">{DocumentFormat.Money(t.Presented)}</td></tr>
              <tr><td>D · Approved so far</td><td class="n">{DocumentFormat.Money(t.ApprovedSoFar)}</td></tr>
              <tr class="strong"><td>E · Further approval requested (C − D)</td><td class="n">{DocumentFormat.Money(t.FurtherRequested)}</td></tr>
            </table>
            <div class="note small">Finalized at this time, the final bill would be {DocumentFormat.Money(t.NetAmount)} (round-off {DocumentFormat.Money(t.RoundOffAmount)}): the payer {DocumentFormat.Money(t.PayerAmount)} and the patient {DocumentFormat.Money(t.PatientAmount)}{(t.FreeTreatmentAmount != 0 ? $", after free treatment of {DocumentFormat.Money(t.FreeTreatmentAmount)}" : "")}.</div>
            """));
    }

    // 9: what the family may pay, if the insurer approves what is presented.
    private static Html PatientShare(ProvisionalBillDto bill)
    {
        var share = bill.PatientShare;
        return Block("9", "Patient-share estimate", "for the family · the insurer decides", Html.Of($"""
            <table class="totals">
              <tr><td>Non-payable items (B)</td><td class="n">{DocumentFormat.Money(share.NonPayable)}</td></tr>
              <tr><td>Co-pay ({CoPayLabel(share.CoPayPercent)}{(share.CoPayPercent > 0 ? " of C" : "")})</td><td class="n">{DocumentFormat.Money(share.CoPay)}</td></tr>
              <tr><td>Room-rent proportionate deduction: {Gap("not estimated: the policy's room and ICU limits are not recorded", "G3")}</td><td class="n">—</td></tr>
              <tr class="strong"><td>Estimated patient share, before any room-rent deduction</td><td class="n">{DocumentFormat.Money(share.Estimated)}</td></tr>
              <tr><td>Deposit held</td><td class="n">{DocumentFormat.Money(-share.DepositHeld)}</td></tr>
              <tr class="strong"><td>{(share.Balance >= 0 ? "Estimated balance at discharge" : "Estimated refund of the deposit at discharge")}</td><td class="n">{DocumentFormat.Money(Math.Abs(share.Balance))}</td></tr>
            </table>
            """));
    }

    // 7: every line the payer's non-payable rules exclude, with the rule's reason.
    private static Html NonPayable(ProvisionalBillDto bill)
    {
        var lines = bill.Lines.Where(l => !l.Line.IsPayerPayable).OrderBy(l => l.Line.ServiceDate).ToList();
        var body = lines.Count == 0
            ? Html.Of($"<p>No line of this bill is on the payer's non-payable list.</p>")
            : Html.Of($"""
                <table class="t">
                  <thead><tr><th>Day</th><th>Item</th><th class="n">Amount</th><th>Reason</th></tr></thead>
                  <tbody>
                    {Html.Join(lines.Select(l => Html.Of($"<tr><td>{DocumentFormat.Date(l.Line.ServiceDate)}</td><td>{l.Line.Description}</td><td class=\"n\">{DocumentFormat.Amount(l.Line.NetAmount)}</td><td>{l.NonPayableReason}</td></tr>")))}
                    <tr class="tot"><td colspan="2">B · Total</td><td class="n">{DocumentFormat.Amount(bill.Totals.NonPayable)}</td><td></td></tr>
                  </tbody>
                </table>
                """);
        return Block("7", "Non-payable items", "the payer's non-payable rules, as on the final bill", Html.Of($"""
            {body}
            <div class="note small">A non-payable rule names a service or a whole category: {Gap("a store item, such as one pharmacy consumable, cannot be named on its own", "G13")}</div>
            """));
    }

    // 10: the tariff it is charged at, that it is no bill, and who prepared, checked and explained it.
    private static Html Declarations(ProvisionalBillDto bill)
    {
        var tariff = bill.Cover.TariffPlan is { } plan ? $"at the tariff agreed with {bill.Cover.Payer ?? "the payer"} (plan \"{plan}\")" : "at the hospital's tariff (no tariff plan is recorded for this payer)";
        return Block("10", "Declarations and signatures", null, Html.Of($"""
            <p>Charges are {tariff}. This is not a tax invoice; the final bill will be issued as one and may differ for services after the time above.</p>
            <div class="signs">
              <div>Prepared by {Text(bill.PreparedBy)}<br>{DocumentFormat.DateTime(bill.AsAt)}</div>
              <div>Checked by (TPA desk)<br>name, signature, time</div>
              <div>Estimate explained to: patient / attendant<br>name, relationship, signature</div>
            </div>
            """));
    }

    // 11: what goes with it, by what it is sent for.
    private static Html Enclosures(ProvisionalBillDto bill)
    {
        var approvals = bill.Cover.PreAuth is { } preAuth
            ? $"Approvals so far: pre-auth {preAuth.Number}{(preAuth.Enhancements.Count > 0 ? $" and {preAuth.Enhancements.Count} {Plural(preAuth.Enhancements.Count, "enhancement")}" : "")}"
            : "Approvals so far";
        var earlier = bill.Earlier.Count > 0 ? $"; provisional {(bill.Earlier.Count == 1 ? "bill" : "bills")} {string.Join(", ", bill.Earlier.Select(e => e.Number))}" : "";
        Html[] items = bill.Purpose switch
        {
            ProvisionalBillPurpose.Enhancement =>
            [
                Html.Text("The treating doctor's note of why the treatment or stay changed"),
                Html.Text("Investigation reports since the pre-auth"),
                Html.Text(approvals + earlier),
            ],
            ProvisionalBillPurpose.FinalAuthorisation =>
            [
                Html.Text("Discharge summary, signed"),
                Html.Text("Investigation reports and the operation note"),
                Html.Of($"Implant stickers, and the supplier invoices {Gap("not linked to the implant in HC360", "G8")}"),
                Html.Text(approvals + earlier),
            ],
            _ =>
            [
                Html.Text("The insurer's query and the hospital's reply"),
                Html.Text("The documents the query asks for"),
                Html.Text(approvals + earlier),
            ],
        };
        return Block("11", "Enclosures", PurposeLabel(bill.Purpose), Html.Of($"<ul class=\"checks\">{Html.Join(items.Select(i => Html.Of($"<li>{i}</li>")))}</ul>"));
    }

    // 6, as an annex: every line by head and day, with its doctor and particulars; NP marks a non-payable line.
    private static Html BreakUp(ProvisionalBillDto bill)
    {
        var heads = bill.Lines.GroupBy(l => l.Head).Select(g => (Info: ClaimHeads.Info(g.Key), Lines: g.ToList()));
        return Html.Of($"""
            <div class="annex">
              {Block("6", "Break-up by head and day", $"the bill's lines at {DocumentFormat.DateTime(bill.AsAt)} · NP = non-payable", Html.Of($"""
                <table class="t">
                  <thead><tr><th>Day</th><th>Code</th><th>Item · doctor · particulars</th><th class="n">Qty</th><th class="n">Rate</th><th class="n">Amount</th><th class="n">Less</th><th class="n">GST</th><th class="n">Net</th><th></th></tr></thead>
                  <tbody>
                    {Html.Join(heads.Select(head => Html.Of($"""
                        <tr class="head"><td colspan="10">{head.Info.Name}</td></tr>
                        {(head.Info.Head == ClaimHead.Medicines ? Html.Of($"<tr><td colspan=\"10\" class=\"small\">Batch as dispensed; {Gap("the expiry and MRP of a medicine are not on its bill line", "G14")}</td></tr>") : Html.Empty)}
                        {Html.Join(head.Lines.Select(Row))}
                        <tr class="tot"><td colspan="8">{head.Info.Name}: total</td><td class="n">{DocumentFormat.Amount(head.Lines.Sum(l => l.Line.NetAmount))}</td><td></td></tr>
                        """)))}
                  </tbody>
                </table>
                """))}
            </div>
            """);
    }

    private static Html Row(ProvisionalLine line)
    {
        var l = line.Line;
        var less = l.PackageCoveredAmount + l.TariffDiscountAmount + l.LineDiscountAmount + l.BillDiscountShare;
        var doctor = l.PractitionerName is { } name ? $" · {name}" : "";
        var device = l.Device is { } d ? Html.Of($"<div class=\"muted\">{BillDocument.DeviceText(d, DocumentText.English)}</div>") : Html.Empty;
        return Html.Of($"""
            <tr><td>{DocumentFormat.Date(l.ServiceDate)}</td><td>{l.ServiceCode}</td><td>{l.Description}{doctor}{(l.IsReturn ? " (return)" : "")}{device}</td><td class="n">{l.Quantity.ToString("0.###", CultureInfo.InvariantCulture)}</td><td class="n">{DocumentFormat.Amount(l.UnitPrice)}</td><td class="n">{DocumentFormat.Amount(l.GrossAmount)}</td><td class="n">{Amount(less)}</td><td class="n">{Amount(Tax(l))}</td><td class="n">{DocumentFormat.Amount(l.NetAmount)}</td><td class="np">{(l.IsPayerPayable ? "" : "NP")}</td></tr>
            """);
    }

    // The ward the patient was in on the bed line's day: the last bed period that day.
    private static string Ward(IReadOnlyList<StayBedPeriod> beds, BillLineDto line)
    {
        var day = line.ServiceDate;
        return beds.LastOrDefault(b => b.From < day.AddDays(1) && (b.To ?? DateTimeOffset.MaxValue) > day) is { } bed
            ? $"{bed.Ward} · {bed.RoomClass ?? bed.Bed}"
            : line.Description;
    }

    private static Html Block(string number, string title, string? subtitle, Html body) => Html.Of($"""
        <div class="block">
          <h3><span class="no">{number}</span>{title}{(subtitle is null ? Html.Empty : Html.Of($"<span class=\"sub\">{subtitle}</span>"))}</h3>
          {body}
        </div>
        """);

    private static Html Fact(string label, Html value) => Html.Of($"<div class=\"k\">{label}</div><div>{value}</div>");

    private static Html Wide(string label, Html value) => Html.Of($"<div class=\"k\">{label}</div><div class=\"wide\">{value}</div>");

    private static Html Codes(IReadOnlyList<CodedEntry> codes, string? otherwise) => codes.Count > 0
        ? Html.Join(codes.OrderByDescending(c => c.IsPrimary).Select(c => Html.Of($"<div>{c.Code} {c.Title}{(c.IsPrimary ? " (primary)" : "")}</div>")))
        : otherwise is { } text ? Html.Text(text) : NotRecorded();

    // What HC360 does not record yet, said so, with the id of its gap in the design, for the desk to complete by hand.
    private static Html Gap(string text, string id) => id.Length == 0
        ? Html.Of($"<span class=\"gap\">{text}</span>")
        : Html.Of($"<span class=\"gap\">{text}<b>{id}</b></span>");

    private static Html NotRecorded() => Html.Of($"<span class=\"gap\">not recorded</span>");

    private static Html Text(string? value) => string.IsNullOrWhiteSpace(value) ? Html.Text(DocumentFormat.Missing) : Html.Text(value);

    private static string Amount(decimal amount) => amount == 0 ? DocumentFormat.Missing : DocumentFormat.Amount(amount);

    private static decimal Tax(BillLineDto line) => line.CgstAmount + line.SgstAmount + line.IgstAmount;

    private static string CoPayLabel(decimal percent) => percent <= 0 ? "nil" : $"{percent.ToString("0.##", CultureInfo.InvariantCulture)}%";

    private static string Plural(int count, string word) => count == 1 ? word : word + "s";

    private static string AdmissionKindLabel(StayAdmissionKind kind) => kind switch
    {
        StayAdmissionKind.Elective => "Elective",
        StayAdmissionKind.Emergency => "Emergency",
        StayAdmissionKind.DayCare => "Day care",
        StayAdmissionKind.Maternity => "Maternity",
        StayAdmissionKind.TransferIn => "Transferred in",
        _ => kind.ToString(),
    };

    private static string PreAuthStatusLabel(PreAuthStatus status) => status switch
    {
        PreAuthStatus.Draft => "not sent",
        PreAuthStatus.Submitted => "awaiting the answer",
        PreAuthStatus.Query => "query raised",
        PreAuthStatus.Approved => "approved",
        PreAuthStatus.PartiallyApproved => "partly approved",
        PreAuthStatus.Rejected => "rejected",
        _ => status.ToString(),
    };

    private static string EnhancementStatusLabel(EnhancementStatus status) => status switch
    {
        EnhancementStatus.Pending => "awaiting the answer",
        EnhancementStatus.Approved => "approved",
        EnhancementStatus.Rejected => "rejected",
        _ => status.ToString(),
    };
}
