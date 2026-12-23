using System.Globalization;
using HyFib.HealthCare360.Modules.Billing.Documents;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Documents;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.Modules.Billing.Tests.Documents;

public sealed class BillDocumentTests
{
    private const string Hostile = "<script>alert(1)</script></style>";

    /// <summary>25 Sep 2026, 12:00 IST.</summary>
    private static readonly DateTimeOffset Created = new(2026, 9, 25, 6, 30, 0, TimeSpan.Zero);

    private static readonly DocumentLetterhead Letterhead = new(
        "Nana Hospitals", "Nana Hospitals Pvt Ltd", "12 MG Road, Pune, Maharashtra, 411001", "+912012345678", "billing@nana.in", "https://nana.in",
        "MH/PUN/2019/0042", "H-2021-0456", "27AAACN1234F1Z5", "AAACN1234F", "Subject to Pune jurisdiction.", ImageData.FromBytes([1, 2, 3], "image/png"));

    [Fact]
    public void An_exempt_bill_is_a_bill_of_supply_and_a_taxed_one_a_tax_invoice()
    {
        BillDocument.Title(Bill()).ShouldBe("Bill of supply");
        BillDocument.Title(Taxed()).ShouldBe("Tax invoice");
        BillDocument.Title(Bill() with { Type = BillType.InPatient, IsFinalBill = true }).ShouldBe("Bill of supply · IP final bill");
        BillDocument.Title(Taxed() with { Type = BillType.InPatient }).ShouldBe("Tax invoice · IP bill");
        BillDocument.Title(Bill() with { Status = BillStatus.Draft }).ShouldBe("Estimate (draft bill)");

        var exempt = Render(Bill());
        exempt.ShouldContain("<div class=\"h-title\">Bill of supply</div>");
        exempt.ShouldContain("This is a computer-generated bill of supply. Subject to Pune jurisdiction.");
        exempt.ShouldNotContain("CGST");
        exempt.ShouldNotContain("GST summary");

        var taxed = Render(Taxed() with { Type = BillType.InPatient, IsFinalBill = true });
        taxed.ShouldContain("<div class=\"h-title\">Tax invoice · IP final bill</div>");
        taxed.ShouldContain("This is a computer-generated tax invoice · IP final bill.");
        taxed.ShouldContain("<th class=\"num\">CGST</th>");
        taxed.ShouldContain("<td class=\"num\">18%</td>");
        taxed.ShouldContain("<td>Taxable value</td><td class=\"num\">₹1,000.00</td>");
        taxed.ShouldContain("<h3>GST summary</h3>");
        taxed.ShouldContain("<tr><td>999312</td><td class=\"num\">₹1,000.00</td><td class=\"num\">9%</td><td class=\"num\">₹90.00</td><td class=\"num\">9%</td><td class=\"num\">₹90.00</td></tr>");
    }

    [Fact]
    public void The_two_bills_of_a_visit_say_which_one_they_are_on_the_page_and_on_the_reception_copy()
    {
        var consultation = Bill() with { OpKind = OpBillKind.Consultation };
        var tests = Bill() with { OpKind = OpBillKind.Investigation, Lines = [Line() with { Category = ServiceCategory.Laboratory, Description = "Complete blood count" }] };
        var dressing = consultation with { Lines = [Line() with { Category = ServiceCategory.Procedure, Description = "Dressing" }] };

        BillDocument.Title(consultation).ShouldBe("Bill of supply · Consultation bill");
        BillDocument.Title(tests).ShouldBe("Bill of supply · Investigation bill");
        BillDocument.Title(dressing).ShouldBe("Bill of supply · OP bill", "nothing on it is a consultation");
        BillDocument.Title(tests with { Status = BillStatus.Draft }).ShouldBe("Estimate (draft bill)");
        BillDocument.Title(tests, DocumentText.Tamil).ShouldContain("பரிசோதனை பில்");

        BillDocument.Build(tests, Letterhead, atTheCounter: true).ToHtml().ShouldContain("Reception copy · Investigation bill");
    }

    [Fact]
    public void A_draft_says_draft_and_a_cancelled_bill_says_cancelled_across_the_page()
    {
        var draft = Render(Bill() with { Status = BillStatus.Draft, BillNumber = null, FinalizedAt = null, PaidAmount = 0m, DueAmount = 500m, Receipts = [] });
        draft.ShouldContain("<div class=\"stamp\">DRAFT</div>");
        draft.ShouldContain("<div class=\"h-title\">Estimate (draft bill)</div>");
        draft.ShouldContain("<div>Bill no.: <b>Draft</b></div>");
        draft.ShouldContain("<div>Date: <b>25 Sep 2026, 12:00 pm</b></div>");
        draft.ShouldNotContain("<td>Paid</td>");
        draft.ShouldNotContain("Balance due");

        var cancelled = Render(Bill() with { Status = BillStatus.Cancelled, CancelledAt = Created.AddMinutes(30), CancelReason = "Wrong patient" });
        cancelled.ShouldContain("<div class=\"stamp\">CANCELLED</div>");
        cancelled.ShouldContain("<div class=\"box\"><b>Cancelled</b> on 25 Sep 2026, 12:30 pm: Wrong patient</div>");
        cancelled.ShouldContain("Status: Cancelled");

        var refunded = Render(Bill() with { Status = BillStatus.Refunded, CancelledAt = Created.AddMinutes(30) });
        refunded.ShouldContain("<div class=\"stamp\">CANCELLED</div>");
        refunded.ShouldContain("Status: Cancelled, refunded");

        Render(Bill()).ShouldNotContain("class=\"stamp\"");
    }

    [Fact]
    public void Totals_split_the_bill_between_payer_and_patient_in_indian_money_format()
    {
        var bill = Bill() with
        {
            Status = BillStatus.PartiallyPaid,
            GrossAmount = 123456.50m,
            PackageCoveredAmount = 1000m,
            Package = new BillPackageSummary(Guid.NewGuid(), "PKG-CATARACT", "Cataract surgery (one eye)", 25000m, 1000m, 1000m, 0m),
            TariffDiscountAmount = 456.50m,
            LineDiscountAmount = 1000m,
            BillDiscountAmount = 500m,
            DiscountReason = "Senior citizen",
            NetAmount = 120500m,
            PayerType = PayerType.Insurance,
            PayerName = "Star Health",
            CoPayPercent = 10m,
            PayerAmount = 100000m,
            PatientAmount = 20500m,
            PaidAmount = 20000m,
            DueAmount = 500m,
        };

        BillDocument.Totals(bill).Select(r => (r.Label, r.Amount, r.Strong)).ShouldBe(
        [
            ("Gross amount", 123456.50m, false),
            ("Less: covered by package", -1000m, false),
            ("Less: tariff concession", -456.50m, false),
            ("Less: discount (Senior citizen)", -1500m, false),
            ("Net amount", 120500m, true),
            ("Payable by Star Health", 100000m, false),
            ("Payable by patient", 20500m, true),
            ("Paid", 20000m, false),
            ("Balance due", 500m, true),
        ]);

        var html = Render(bill);
        html.ShouldContain("<tr><td>Gross amount</td><td class=\"num\">₹1,23,456.50</td></tr>");
        html.ShouldContain("<tr><td>Less: covered by package</td><td class=\"num\">-₹1,000.00</td></tr>");
        html.ShouldContain("<tr class=\"strong\"><td>Payable by patient</td><td class=\"num\">₹20,500.00</td></tr>");
        html.ShouldContain("<tr class=\"strong\"><td>Balance due</td><td class=\"num\">₹500.00</td></tr>");
        html.ShouldContain("Balance due: Rupees Five Hundred Only");
        html.ShouldContain("<div>Payer: Star Health</div>");
        html.ShouldContain("<div>Co-pay: 10%</div>");
        html.ShouldContain("<div>Package: Cataract surgery (one eye)</div>");
        html.ShouldContain("<div>Status: Partly paid</div>");
    }

    [Fact]
    public void A_tax_invoice_adds_its_gst_and_a_refund_due_replaces_the_balance()
    {
        var bill = Taxed() with { RoundOffAmount = -0.40m, CreditAmount = 100m, RefundedAmount = 200m, RefundableAmount = 50m };

        BillDocument.Totals(bill).Select(r => r.Label).ShouldBe(
            ["Gross amount", "Taxable value", "CGST", "SGST", "Round off", "Net amount", "Credit notes / write-off", "Paid", "Refunded", "Refundable to patient"]);
        Render(bill).ShouldContain("<tr><td>Round off</td><td class=\"num\">-₹0.40</td></tr>");
    }

    [Fact]
    public void The_header_carries_the_hospital_tax_ids_and_logo_beside_the_bill_number()
    {
        var html = Render(Bill());

        html.ShouldContain("<img class=\"h-logo\" src=\"data:image/png;base64,AQID\" alt=\"\">");
        html.ShouldContain("<div class=\"h-name\">Nana Hospitals Pvt Ltd</div>");
        html.ShouldContain("12 MG Road, Pune, Maharashtra, 411001");
        html.ShouldContain(Html.Encode("Phone +912012345678 · billing@nana.in"));
        html.ShouldContain("GSTIN 27AAACN1234F1Z5 · PAN AAACN1234F");
        html.ShouldContain("Registration MH/PUN/2019/0042");
        html.ShouldContain("<div>Bill no.: <b>NHOB260000001</b></div>");
        html.ShouldContain("<div>Date: <b>25 Sep 2026, 12:05 pm</b></div>");
        html.ShouldContain("<div>Patient: <b>Ravi Kumar</b></div>");
        html.ShouldContain("<div>Pay mode: <b>Full paid</b></div>");
        html.ShouldNotContain("Payer:");
        html.ShouldNotContain("Status:");
        html.ShouldContain("<div>Tariff: General</div>");
        html.ShouldNotContain("Package:");

        var plain = BillDocument.Build(Bill() with { PayerType = PayerType.GovernmentScheme }, Letterhead with { LegalName = null, Logo = null, Pan = null }).ToHtml();
        plain.ShouldContain("<div class=\"h-name\">Nana Hospitals</div>");
        plain.ShouldContain("<div class=\"muted\">GSTIN 27AAACN1234F1Z5</div>");
        plain.ShouldContain("<div>Payer: Government scheme</div>");
        plain.ShouldNotContain("<img");
    }

    [Fact]
    public void On_pre_printed_stationery_the_bill_keeps_its_tax_ids_and_number_and_leaves_the_rest_to_the_paper()
    {
        var template = new PrintTemplate
        {
            Letterhead = PrintLetterhead.Preprinted,
            TopSpaceMm = 40,
            ClosingNote = "Goods once sold are not taken back.",
        };

        var html = BillDocument.Build(Bill(), Letterhead with { Template = template }).ToHtml();

        html.ShouldNotContain("class=\"h-name\"");
        html.ShouldNotContain("12 MG Road");
        html.ShouldNotContain("<img");
        html.ShouldContain("GSTIN 27AAACN1234F1Z5 · PAN AAACN1234F", Case.Sensitive, "a tax invoice shows the tax ids whatever the paper has on it");
        html.ShouldContain("<div>Bill no.: <b>NHOB260000001</b></div>");
        html.ShouldContain("margin: 52mm 12mm 16mm;");
        html.ShouldContain("<div class=\"closing-note\">Goods once sold are not taken back.</div>");
    }

    [Fact]
    public void Text_from_records_is_encoded_everywhere()
    {
        var bill = Bill() with
        {
            Status = BillStatus.Cancelled,
            CancelledAt = Created,
            CancelReason = Hostile,
            PatientName = Hostile,
            Uhid = Hostile,
            PayerName = Hostile,
            PayerAmount = 100m,
            TariffPlanName = Hostile,
            DiscountReason = Hostile,
            BillDiscountAmount = 10m,
            Notes = $"First line\n{Hostile}",
            Lines = [Line() with { Description = Hostile, ServiceCode = Hostile, PractitionerName = Hostile, SacCode = Hostile }],
            Receipts = [Receipt() with { ReceiptNumber = Hostile, Modes = Hostile }],
        };
        var letterhead = Letterhead with { LegalName = Hostile, Address = Hostile, Email = Hostile, Gstin = Hostile, RegistrationNumber = Hostile, Note = Hostile };

        var document = BillDocument.Build(bill, letterhead);
        var html = document.ToHtml();

        html.ShouldNotContain("<script>");
        html.ShouldContain("&lt;script&gt;alert(1)&lt;/script&gt;");
        html.ShouldContain("First line<br>&lt;script&gt;");
        html.Split("</style>").Length.ShouldBe(2);
        document.FileName.ShouldBe("bill-NHOB260000001");
    }

    [Fact]
    public void Every_page_names_the_patient_and_the_bill_and_the_file_is_named_after_the_bill()
    {
        var document = BillDocument.Build(Bill(), Letterhead);

        document.Footer.ShouldBe("Ravi Kumar · UHID NH26000123 · Bill NHOB260000001");
        document.ToHtml().ShouldContain("@bottom-left { content: \"Ravi Kumar · UHID NH26000123 · Bill NHOB260000001\"");
        document.FileName.ShouldBe("bill-NHOB260000001");
        document.Title.ShouldBe("Bill of supply NHOB260000001");
        document.ToDto().PageSize.ShouldBe("A4");

        var draft = BillDocument.Build(Bill() with { Status = BillStatus.Draft, BillNumber = null, FinalizedAt = null }, Letterhead);
        draft.FileName.ShouldBe("bill-draft-NH26000123-2026-09-25");
        draft.Title.ShouldBe("Estimate (draft bill)");
        draft.Footer.ShouldBe("Ravi Kumar · UHID NH26000123 · Estimate (draft bill)");
    }

    [Fact]
    public void Lines_show_returns_packages_and_quantities_as_the_counter_keys_them()
    {
        var bill = Bill() with
        {
            Lines =
            [
                Line() with { Quantity = 1.500m, PackageCoveredAmount = 200m },
                Line() with
                {
                    ServiceCode = "PH-PCM500", Description = "Paracetamol 500 mg", Quantity = -2.000m, UnitPrice = 20m, GrossAmount = -40m, TaxableAmount = -40m,
                    NetAmount = -40m, PractitionerName = null, IsReturn = true,
                },
            ],
        };

        var html = Render(bill);

        html.ShouldContain("<th class=\"num\">Package</th>");
        html.ShouldContain("<td class=\"num\">1.5</td>");
        html.ShouldContain("<td class=\"num\">₹200.00</td>");
        html.ShouldContain("<td class=\"num\">-2</td>");
        html.ShouldContain("<td>Paracetamol 500 mg<span class=\"tag\">Return</span><div class=\"muted\">PH-PCM500 · 25 Sep 2026</div></td>");
        html.ShouldContain("<div class=\"muted\">CONS-NEW · Dr. Asha Rao · 25 Sep 2026</div>");
        html.ShouldContain("<td class=\"num\">-₹40.00</td>");
        Render(Bill()).ShouldNotContain("<th class=\"num\">Package</th>");
    }

    [Fact]
    public void Payments_received_list_every_receipt_with_its_modes_in_words()
    {
        var html = Render(Bill() with { Receipts = [Receipt(), Receipt() with { ReceiptNumber = "NHRC260000002", Modes = "Advance", Amount = 1000m }] });

        html.ShouldContain("<h3>Payments received</h3>");
        html.ShouldContain($"<tr><td>NHRC260000001</td><td>25 Sep 2026, 12:06 pm</td><td>{Html.Encode("Cash + UPI")}</td><td class=\"num\">₹500.00</td></tr>");
        html.ShouldContain("<td>Advance adjusted</td><td class=\"num\">₹1,000.00</td>");
        Render(Bill() with { Receipts = [] }).ShouldNotContain("Payments received");

        BillDocument.ModesLabel("NetBanking + Cheque + Unknown").ShouldBe("Bank transfer + Cheque + Unknown");
        BillDocument.ModesLabel(null).ShouldBe("—");
    }

    [Fact]
    public void Gst_is_summed_by_sac_code_and_rate()
    {
        var rows = BillDocument.GstSummary(
        [
            Line() with { TaxRate = 18m, TaxableAmount = 100m, CgstAmount = 9m, SgstAmount = 9m },
            Line() with { TaxRate = 18.00m, TaxableAmount = 50.5m, CgstAmount = 4.55m, SgstAmount = 4.54m },
            Line() with { SacCode = "999311", TaxRate = 0m },
            Line() with { SacCode = null, TaxRate = 5m, TaxableAmount = 200m, CgstAmount = 5m, SgstAmount = 5m },
        ]);

        rows.ShouldBe([new GstSummaryRow("999312", 18m, 150.5m, 13.55m, 13.54m), new GstSummaryRow("—", 5m, 200m, 5m, 5m)]);
    }

    [Theory]
    [InlineData("500", "Rupees Five Hundred Only")]
    [InlineData("1250.50", "Rupees One Thousand Two Hundred Fifty and Fifty Paise Only")]
    [InlineData("12345678.05", "Rupees One Crore Twenty Three Lakh Forty Five Thousand Six Hundred Seventy Eight and Five Paise Only")]
    [InlineData("1000000000", "Rupees One Hundred Crore Only")]
    [InlineData("0.004", "Rupees Zero Only")]
    [InlineData("-100", "Minus Rupees One Hundred Only")]
    public void Amounts_are_written_in_words_on_the_indian_system(string amount, string words) =>
        AmountInWords.Rupees(decimal.Parse(amount, CultureInfo.InvariantCulture)).ShouldBe(words);

    [Fact]
    public void A_bill_for_a_patient_who_reads_hindi_has_hindi_labels_and_keeps_amounts_and_codes_as_they_are()
    {
        var bill = Taxed() with { Type = BillType.InPatient, IsFinalBill = true, Receipts = [Receipt()] };

        var document = BillDocument.Build(bill, Letterhead, DocumentText.Hindi);
        var html = document.ToHtml();

        BillDocument.Title(bill, DocumentText.Hindi).ShouldBe("कर बीजक (Tax invoice) · आईपी अंतिम बिल");
        document.Language.ShouldBe("hi");
        document.Footer.ShouldEndWith(" · बिल NHOB260000001");
        html.ShouldContain("<html lang=\"hi\">");
        html.ShouldContain("<div class=\"h-title\">कर बीजक (Tax invoice) · आईपी अंतिम बिल</div>");
        html.ShouldContain("<div>बिल सं.: <b>NHOB260000001</b></div>");
        html.ShouldContain("<th>सेवा</th><th>SAC</th><th class=\"num\">मात्रा</th><th class=\"num\">दर</th><th class=\"num\">राशि</th>");
        html.ShouldContain("<tr><td>कर योग्य मूल्य</td><td class=\"num\">₹1,000.00</td></tr>");
        html.ShouldContain("<tr class=\"strong\"><td>शुद्ध राशि</td>");
        html.ShouldContain("<h3>GST सारांश</h3>");
        html.ShouldContain("<h3>प्राप्त भुगतान</h3>");
        html.ShouldContain("<div>भुगतानकर्ता: स्वयं भुगतान</div>");
        html.ShouldContain("रोगी द्वारा भुगतान किया गया (शब्दों में): Rupees");
        html.ShouldContain("<div>जाँचकर्ता</div>");
        html.ShouldContain("यह कंप्यूटर द्वारा बनाया गया कर बीजक (Tax invoice) · आईपी अंतिम बिल है। Subject to Pune jurisdiction.");
        html.ShouldContain("GSTIN 27AAACN1234F1Z5");
        html.ShouldContain("@font-face { font-family: \"HC360 Devanagari\"");
        html.ShouldNotContain("Gross amount");
    }

    [Fact]
    public void A_status_payer_or_mode_without_words_of_its_own_prints_its_name_in_any_language()
    {
        BillDocument.StatusLabel(BillStatus.Refunded, DocumentText.Hindi).ShouldBe("रद्द, राशि वापस");
        BillDocument.StatusLabel((BillStatus)99, DocumentText.Hindi).ShouldBe("99");
        BillDocument.PayerLabel(PayerType.Charity, DocumentText.Hindi).ShouldBe("धर्मार्थ");
        BillDocument.PayerLabel((PayerType)42).ShouldBe("42");
        BillDocument.ModesLabel("Cash + Advance + Barter", DocumentText.Hindi).ShouldBe("नकद + अग्रिम राशि से समायोजित + Barter");
    }

    [Fact]
    public void An_english_bill_carries_no_hindi_font()
    {
        var html = Render(Bill());

        html.ShouldContain("<html lang=\"en\">");
        html.ShouldNotContain("@font-face");
        html.ShouldContain("font-family: \"Segoe UI\", \"HC360 Devanagari\", \"HC360 Tamil\", \"Nirmala UI\"");
    }

    [Fact]
    public void A_bill_that_charged_igst_shows_it_and_the_place_of_supply()
    {
        // Bills are supplied in the hospital's state now; one finalized before as a supply to another state still prints so.
        var taxed = Taxed();
        var line = taxed.Lines[0] with { CgstAmount = 0m, SgstAmount = 0m, IgstAmount = 180m };
        var bill = taxed with { Lines = [line], CgstAmount = 0m, SgstAmount = 0m, IgstAmount = 180m, PlaceOfSupply = "32", IsInterState = true };

        BillDocument.Totals(bill).Select(r => r.Label).ShouldContain("IGST");
        BillDocument.Totals(bill).Select(r => r.Label).ShouldNotContain("CGST");
        var html = Render(bill);
        html.ShouldContain("<th class=\"num\">IGST</th>");
        html.ShouldNotContain("<th class=\"num\">CGST</th>");
        html.ShouldContain("Place of supply: Kerala (32)");
    }

    [Fact]
    public void A_credit_note_prints_what_cgst_rule_53_1a_asks_of_it_with_its_irn()
    {
        var bill = Taxed() with { PayerType = PayerType.Corporate, PayerName = "Malabar Traders Ltd", PlaceOfSupply = "27" };
        var html = CreditNoteDocument.Build(bill, Note(bill), new CreditNoteRecipient("Malabar Traders Ltd", "27AAACH7409R1ZB", "4/12 FC Road, Pune 411004"), Letterhead)
            .ToHtml();

        html.ShouldContain("<div class=\"h-title\">Credit note</div>");
        html.ShouldContain("Number: <b>NHCN26000007</b>");
        html.ShouldContain("GSTIN 27AAACN1234F1Z5");
        html.ShouldContain("Issued to: <b>Malabar Traders Ltd</b><div>GSTIN <b>27AAACH7409R1ZB</b></div><div>4/12 FC Road, Pune 411004</div>");
        html.ShouldContain("Against tax invoice: <b>NHOB260000001</b> of 25 Sep 2026");
        html.ShouldContain("Place of supply: Maharashtra (27)");
        html.ShouldContain("<td>Executive health check-up</td>");
        html.ShouldContain("<td class=\"num\">18%</td>");
        html.ShouldContain("<tr><td>CGST credited</td><td class=\"num\">₹9.00</td></tr>");
        html.ShouldContain("<tr class=\"strong\"><td>Total credited</td><td class=\"num\">₹118.00</td></tr>");
        html.ShouldContain("IRN: <span class=\"irn\">" + new string('c', 64) + "</span>");
        html.ShouldContain("einvoice-qr");
        html.ShouldContain("Asked for by Ravi (billing), approved by Meena (accounts).");
        html.ShouldNotContain("GST not reduced");
    }

    [Fact]
    public void A_late_credit_note_says_it_reduced_no_gst_and_a_write_off_that_it_is_no_tax_document()
    {
        var bill = Taxed();
        var late = CreditNoteDocument.Build(bill, Note(bill) with { GstTimeBarred = true, TaxableAmount = 118m, GstAmount = 0m, EInvoice = null },
            new CreditNoteRecipient("Ravi Kumar", null, null), Letterhead).ToHtml();
        late.ShouldContain("<b>GST not reduced.</b> The time to reduce the GST of this bill ended on 30 Nov 2027 (CGST Act 2017, s.34(2))");
        late.ShouldNotContain("IRN:");

        var writeOff = CreditNoteDocument.Build(Bill(), new CreditNoteDto(
                Guid.NewGuid(), "NHCN26000008", CreditNoteKind.WriteOff, 300m, Hostile, Created.AddDays(40), "Meena (accounts)", "Ravi (billing)"),
            new CreditNoteRecipient("Ravi Kumar", null, null), Letterhead).ToHtml();
        writeOff.ShouldContain("<div class=\"h-title\">Write-off note</div>");
        writeOff.ShouldContain("It is not a GST credit note: it reduces no tax.");
        writeOff.ShouldContain("Against bill: <b>NHOB260000001</b>");
        writeOff.ShouldNotContain(Hostile);
        writeOff.ShouldContain("&lt;script&gt;");
    }

    [Fact]
    public void A_b2b_bill_due_an_irn_says_in_its_place_that_it_is_not_a_valid_tax_invoice_for_the_buyer()
    {
        var pending = Render(Taxed() with { MissingIrn = MissingIrn.Pending });
        pending.ShouldContain("<div class=\"einvoice-due keep\">E-invoice pending: this is not yet a valid tax invoice for the buyer (GST rule 48(5)).</div>");
        pending.ShouldNotContain("class=\"einvoice-qr\"");

        var cancelled = Render(Taxed() with { MissingIrn = MissingIrn.IrnCancelled });
        cancelled.ShouldContain("<div class=\"einvoice-due keep\">IRN cancelled: this is not a valid tax invoice for the buyer (GST rule 48(5)).</div>");
        cancelled.ShouldNotContain("not yet");

        // The IRN, once the bill has one, prints in the notice's place; a bill that is no e-invoice says neither.
        var registered = Render(Taxed() with { EInvoice = Stamp(), MissingIrn = MissingIrn.Pending });
        registered.ShouldContain("<div>IRN: <span class=\"irn\">" + new string('b', 64) + "</span></div>");
        registered.ShouldContain("class=\"einvoice-qr\"");
        registered.ShouldNotContain("class=\"einvoice-due");
        Render(Taxed()).ShouldNotContain("class=\"einvoice-due");
        Render(Taxed()).ShouldNotContain("class=\"einvoice-qr\"");
    }

    [Fact]
    public void The_notice_of_a_missing_irn_is_in_the_language_the_bill_is_made_in()
    {
        var bill = Taxed() with { MissingIrn = MissingIrn.Pending };

        BillDocument.Build(bill, Letterhead, DocumentText.Hindi).ToHtml()
            .ShouldContain("<div class=\"einvoice-due keep\">ई-इनवॉइस लंबित: यह अभी क्रेता के लिए वैध कर बीजक नहीं है (GST नियम 48(5))।</div>");
        BillDocument.Build(bill with { MissingIrn = MissingIrn.IrnCancelled }, Letterhead, DocumentText.Tamil).ToHtml()
            .ShouldContain("<div class=\"einvoice-due keep\">IRN ரத்து செய்யப்பட்டது: இது வாங்குபவருக்குச் செல்லுபடியாகும் வரி விலைப்பட்டியல் அல்ல (GST விதி 48(5)).</div>");
    }

    [Fact]
    public void A_credit_note_due_an_irn_says_in_its_place_that_it_has_none_as_rule_48_4_requires()
    {
        var bill = Taxed() with { PayerType = PayerType.Corporate, PayerName = "Malabar Traders Ltd", PlaceOfSupply = "27" };
        var recipient = new CreditNoteRecipient("Malabar Traders Ltd", "27AAACH7409R1ZB", "4/12 FC Road, Pune 411004");
        var waiting = Note(bill) with { EInvoice = null };

        var pending = CreditNoteDocument.Build(bill, waiting, recipient, Letterhead, MissingIrn.Pending).ToHtml();
        pending.ShouldContain("<div class=\"einvoice-due keep\">E-invoice pending: this credit note has no IRN yet, which GST rule 48(4) requires.</div>");
        pending.ShouldNotContain("IRN: <span");
        pending.ShouldNotContain("48(5)", Case.Sensitive, "rule 48(5) voids an invoice without an IRN; it does not speak of credit notes");

        CreditNoteDocument.Build(bill, waiting, recipient, Letterhead, MissingIrn.IrnCancelled).ToHtml()
            .ShouldContain("<div class=\"einvoice-due keep\">IRN cancelled: this credit note no longer has the IRN GST rule 48(4) requires.</div>");

        var registered = CreditNoteDocument.Build(bill, Note(bill), recipient, Letterhead, MissingIrn.Pending).ToHtml();
        registered.ShouldContain("IRN: <span class=\"irn\">" + new string('c', 64) + "</span>");
        registered.ShouldNotContain("class=\"einvoice-due");
        CreditNoteDocument.Build(bill, waiting, recipient, Letterhead).ToHtml().ShouldNotContain("class=\"einvoice-due");
    }

    [Fact]
    public void A_tax_invoice_names_its_recipient_the_place_of_supply_and_that_no_tax_is_payable_on_reverse_charge()
    {
        // To the patient: the state recorded as the place of supply; the patient is named above.
        var toPatient = Render(Taxed());
        toPatient.ShouldContain("<div class=\"box grid recipient\">");
        toPatient.ShouldContain("<div>State: Tamil Nadu (33)</div>", Case.Sensitive);
        toPatient.ShouldContain("<div>Place of supply: Tamil Nadu (33)</div>", Case.Sensitive);
        toPatient.ShouldContain("<div>Tax payable on reverse charge: No</div>", Case.Sensitive);
        toPatient.ShouldNotContain("Billed to");

        // To a payer registered for GST: its name, GSTIN and address, and the state of its GSTIN.
        var payer = new BillRecipient("Malabar Traders Ltd", "27AAACH7409R1ZB", "4/12 FC Road, Pune 411004");
        var bill = Taxed() with { PayerType = PayerType.Corporate, PayerName = "Malabar Traders Ltd", PlaceOfSupply = "27" };
        var toPayer = BillDocument.Build(bill, Letterhead, recipient: payer).ToHtml();
        toPayer.ShouldContain("<div>Billed to: <b>Malabar Traders Ltd</b></div>", Case.Sensitive);
        toPayer.ShouldContain("<div>GSTIN: <b>27AAACH7409R1ZB</b></div>", Case.Sensitive);
        toPayer.ShouldContain("<div>4/12 FC Road, Pune 411004</div>", Case.Sensitive);
        toPayer.ShouldContain("<div>State: Maharashtra (27)</div>", Case.Sensitive);
        toPayer.ShouldContain("<div>Place of supply: Maharashtra (27)</div>", Case.Sensitive);

        // A bill of supply names a registered recipient but carries no place of supply; to the patient, nothing more.
        var exemptToPayer = BillDocument.Build(Bill() with { PayerType = PayerType.Corporate }, Letterhead, recipient: payer).ToHtml();
        exemptToPayer.ShouldContain("<div>Billed to: <b>Malabar Traders Ltd</b></div>", Case.Sensitive);
        exemptToPayer.ShouldNotContain("reverse charge");
        exemptToPayer.ShouldNotContain("Place of supply");
        Render(Bill()).ShouldNotContain("class=\"box grid recipient\"");

        // An estimate is no invoice.
        Render(Taxed() with { Status = BillStatus.Draft, BillNumber = null }).ShouldNotContain("class=\"box grid recipient\"");

        var hindi = BillDocument.Build(Taxed(), Letterhead, DocumentText.Hindi).ToHtml();
        hindi.ShouldContain("<div>रिवर्स चार्ज पर देय कर: नहीं</div>", Case.Sensitive);
        hindi.ShouldContain("<div>आपूर्ति का स्थान: Tamil Nadu (33)</div>", Case.Sensitive);
    }

    [Fact]
    public void Taxed_and_exempt_lines_to_a_recipient_not_registered_for_gst_make_an_invoice_cum_bill_of_supply()
    {
        var taxed = Taxed();
        var mixed = taxed with { Lines = [taxed.Lines[0], Line()] };
        var payer = new BillRecipient("Malabar Traders Ltd", "27AAACH7409R1ZB", null);

        BillDocument.Title(mixed).ShouldBe("Invoice-cum-bill of supply");
        BillDocument.Title(mixed with { Type = BillType.InPatient, IsFinalBill = true }).ShouldBe("Invoice-cum-bill of supply · IP final bill");
        BillDocument.Title(mixed, DocumentText.Hindi).ShouldBe("बीजक-सह-आपूर्ति बिल (Invoice-cum-bill of supply)");
        BillDocument.Title(mixed, recipient: payer).ShouldBe("Tax invoice", "a registered recipient gets a tax invoice and the exempt lines on it");
        BillDocument.Title(taxed).ShouldBe("Tax invoice", "every line taxed");
        BillDocument.Title(Bill()).ShouldBe("Bill of supply", "every line exempt");

        var html = Render(mixed);
        html.ShouldContain("<div class=\"h-title\">Invoice-cum-bill of supply</div>", Case.Sensitive);
        html.ShouldContain("This is a computer-generated invoice-cum-bill of supply.", Case.Sensitive);
        html.ShouldContain("<h3>GST summary</h3>", Case.Sensitive);
    }

    [Fact]
    public void A_template_leaves_out_the_optional_sections_it_hides_but_never_what_the_law_asks_of_an_invoice()
    {
        var bill = Taxed() with { Notes = "Collect the reports on Monday", Package = null };
        var full = Render(bill);
        full.ShouldContain("<h3>Payments received</h3>", Case.Sensitive);
        full.ShouldContain("Paid by patient: Rupees", Case.Sensitive);
        full.ShouldContain("<div>Tariff: General</div>", Case.Sensitive);
        full.ShouldContain("Collect the reports on Monday", Case.Sensitive);
        full.ShouldContain("<div class=\"sign one\">", Case.Sensitive);

        // Every section hidden, the statutory ones too: a template saved through the API cannot hide those, and the bill
        // prints them whatever a template says.
        var everything = new[]
        {
            PrintTemplateCatalog.SectionPayments, PrintTemplateCatalog.SectionAmountInWords, PrintTemplateCatalog.SectionTariff,
            PrintTemplateCatalog.SectionNotes, PrintTemplateCatalog.SectionSignatureLines, PrintTemplateCatalog.SectionTaxIds,
            PrintTemplateCatalog.SectionRecipient, PrintTemplateCatalog.SectionHsnSac, PrintTemplateCatalog.SectionTaxBreakup,
            PrintTemplateCatalog.SectionDeviceDetails,
        };
        var letterhead = Letterhead with { Template = PrintTemplate.Default with { HiddenSections = everything } };
        var html = BillDocument.Build(bill, letterhead).ToHtml();

        html.ShouldNotContain("<h3>Payments received</h3>", Case.Sensitive);
        html.ShouldNotContain("class=\"words\"", Case.Sensitive);
        html.ShouldNotContain("<div>Tariff: General</div>", Case.Sensitive);
        html.ShouldNotContain("Collect the reports on Monday", Case.Sensitive);
        html.ShouldNotContain("<div class=\"sign", Case.Sensitive);
        html.ShouldContain("GSTIN 27AAACN1234F1Z5 · PAN AAACN1234F", Case.Sensitive);
        html.ShouldContain("<div>Place of supply: Tamil Nadu (33)</div>", Case.Sensitive);
        html.ShouldContain("<th>SAC</th>", Case.Sensitive);
        html.ShouldContain("<h3>GST summary</h3>", Case.Sensitive);
        html.ShouldContain("This is a computer-generated tax invoice.", Case.Sensitive);
    }

    [Fact]
    public void A_self_paying_patients_op_bill_is_full_paid_or_on_hold()
    {
        BillDocument.PayMode(Bill()).ShouldBe("Full paid");
        BillDocument.PayMode(Bill() with { Receipts = [], PaidAmount = 0m, PatientAmount = 0m }).ShouldBe("Full paid", "nothing is left to pay");

        // Any amount still due holds it, and the bill keeps saying what was paid and what is due.
        var part = Bill() with { Status = BillStatus.PartiallyPaid, PaidAmount = 200m, DueAmount = 300m };
        BillDocument.PayMode(part).ShouldBe("Hold");
        BillDocument.PayMode(Bill() with { Status = BillStatus.Finalized, Receipts = [], PaidAmount = 0m, DueAmount = 500m }).ShouldBe("Hold");
        var html = Render(part);
        html.ShouldContain("<div>Pay mode: <b>Hold</b></div>");
        html.ShouldContain("<tr><td>Paid</td><td class=\"num\">₹200.00</td></tr>");
        html.ShouldContain("<td>Balance due</td><td class=\"num\">₹300.00</td>");

        // Another payer's share depends on who it is, so that bill names it; so do a stay's bill, an estimate and a bill that no longer stands.
        BillDocument.PayMode(Bill() with { PayerType = PayerType.Insurance, PayerId = Guid.NewGuid(), PayerName = "Star Health" }).ShouldBeNull();
        BillDocument.PayMode(Bill() with { PayerType = PayerType.Staff }).ShouldBeNull();
        BillDocument.PayMode(Bill() with { Type = BillType.InPatient }).ShouldBeNull();
        BillDocument.PayMode(Bill() with { Status = BillStatus.Draft }).ShouldBeNull();
        BillDocument.PayMode(Bill() with { Status = BillStatus.Cancelled }).ShouldBeNull();
        BillDocument.PayMode(Bill() with { Status = BillStatus.Refunded }).ShouldBeNull();
        var insured = Render(Bill() with { PayerType = PayerType.Insurance, PayerName = "Star Health" });
        insured.ShouldContain("<div>Status: Paid</div><div>Payer: Star Health</div>");
        insured.ShouldNotContain("Pay mode");
    }

    [Fact]
    public void The_amount_in_words_says_what_the_totals_end_on()
    {
        var held = Bill() with { Status = BillStatus.PartiallyPaid, NetAmount = 800m, PatientAmount = 800m, PaidAmount = 500m, DueAmount = 300m };
        var html = Render(held);
        html.ShouldContain("<div class=\"words\">Balance due: Rupees Three Hundred Only</div>");
        html.ShouldNotContain("Rupees Eight Hundred Only");
        BillDocument.InWords(held, false, DocumentText.Hindi).ShouldBe("बकाया राशि (शब्दों में): Rupees Three Hundred Only");
        BillDocument.InWords(held, false, DocumentText.For("ta")).ShouldBe("செலுத்த வேண்டிய மீதித் தொகை (எழுத்தில்): Rupees Three Hundred Only");

        BillDocument.InWords(Bill(), false).ShouldBe("Paid by patient: Rupees Five Hundred Only");
        BillDocument.InWords(Bill() with { Status = BillStatus.Finalized, PaidAmount = 0m, DueAmount = 500m }, false).ShouldBe("Payable by patient: Rupees Five Hundred Only");
        BillDocument.InWords(Bill() with { Status = BillStatus.Finalized, PaidAmount = 0m, CreditAmount = 100m, DueAmount = 400m }, false)
            .ShouldBe("Balance due: Rupees Four Hundred Only", "a credit note leaves less to pay");

        // The stay's own balance follows a final bill's words, and an estimate or a cancelled bill has no balance.
        BillDocument.InWords(held, hasStayAccount: true).ShouldBe("Payable by patient: Rupees Eight Hundred Only");
        BillDocument.InWords(held with { Status = BillStatus.Cancelled }, false).ShouldBe("Payable by patient: Rupees Eight Hundred Only");
    }

    [Fact]
    public void The_discount_column_prints_only_when_a_line_has_a_discount()
    {
        const string discount = "<th class=\"num\">Discount</th>";
        const string net = "<th class=\"num\">Net</th>";

        var plain = Render(Bill());
        plain.ShouldNotContain(discount);
        plain.ShouldNotContain(net, Case.Sensitive, "with no discount, package or GST the net is the amount");
        Cells(plain).ShouldBe(6);

        foreach (var line in new[] { Line() with { TariffDiscountAmount = 50m }, Line() with { LineDiscountAmount = 50m }, Line() with { BillDiscountShare = 50m } })
        {
            var html = Render(Bill() with { Lines = [Line(), line with { NetAmount = 450m }] });
            html.ShouldContain(discount);
            html.ShouldContain(net);
            html.ShouldContain("<td class=\"num\">₹50.00</td>");
            Cells(html).ShouldBe(8);
        }

        Render(Taxed()).ShouldNotContain(discount);
        Render(Taxed()).ShouldContain(net);

        // Free of cost by law: the line's amount and its net differ, so both print.
        Render(Bill() with { Lines = [Line() with { NetAmount = 0m }] }).ShouldContain(net);

        static int Cells(string html)
        {
            var body = html[(html.IndexOf("<tbody>", StringComparison.Ordinal) + 7)..];
            return body[..body.IndexOf("</tr>", StringComparison.Ordinal)].Split("<td").Length - 1;
        }
    }

    [Fact]
    public void An_op_bill_names_the_visit_its_doctor_and_the_patients_age()
    {
        var html = Render(Bill(), new BillParticulars { Age = "34Y 2M", Gender = Gender.Female, OpNumber = "NHV260000903", Doctor = "Dr. Asha Rao", BilledBy = "Kavitha R" });

        html.ShouldContain("<div>Age / sex: 34Y 2M / F</div>");
        html.ShouldContain("<div>OPD no.: NHV260000903</div>");
        html.ShouldContain("<div>Doctor: Dr. Asha Rao</div>");
        html.ShouldContain("<div>Authorised signatory</div>");
        html.ShouldNotContain("Patient / attendant");
        html.ShouldNotContain("Kavitha R");
        html.ShouldNotContain("Stay summary");
        Render(Bill()).ShouldNotContain("Age / sex");
    }

    [Fact]
    public void A_stays_bill_prints_the_stay_and_who_billed_it()
    {
        var html = Render(Final(), Stay());

        html.ShouldContain("<div>Age / sex: 58Y / M</div>");
        html.ShouldContain("<div>Mobile: 90000 12345</div>");
        html.ShouldNotContain("OPD no.", customMessage: "a stay's bill goes by the UHID and the IPD number");
        html.ShouldContain("<div>IPD no.: NHIP26000052</div>");
        html.ShouldContain("<div>Admitted: 20 Sep 2026, 12:00 pm</div>");
        html.ShouldContain("<div>Discharge advised: 25 Sep 2026, 11:00 am</div>");
        html.ShouldNotContain("<div>Discharged:");
        html.ShouldContain(Html.Encode("Bed: General ward · GW-14 (earlier: ICU · ICU-2)"));
        html.ShouldContain("<div>Doctor: Dr. R. Arun</div>");
        html.ShouldContain("<div>Department: General Medicine</div>");
        html.ShouldContain("<div>Procedure done: Open heart surgery</div>");
        Render(Final(), Stay() with { Stay = Stay().Stay! with { Procedures = [] } }).ShouldNotContain("Procedure done");
        html.ShouldContain("<div>Payer: Self pay</div>", Case.Sensitive, "a stay's bill keeps its payer");
        html.ShouldContain("<div>Billed by<div class=\"who\">Kavitha R</div></div>");
        html.ShouldContain("<div>Checked by</div>");
        html.ShouldContain("<div>Cashier</div>");
        html.ShouldNotContain("Authorised signatory");

        var left = Stay() with { Stay = Stay().Stay! with { DischargedAt = Created.AddHours(2) } };
        Render(Final(), left).ShouldContain("<div>Discharged: 25 Sep 2026, 2:00 pm</div>");
        Render(Final(), left).ShouldNotContain("Discharge advised");

        var admitted = Stay() with { Stay = Stay().Stay! with { DischargeAdvisedAt = null } };
        Render(Final(), admitted).ShouldContain("<div>Discharged: not yet discharged</div>");
        Render(Final() with { IsFinalBill = false }, admitted with { Account = null }).ShouldNotContain("Discharged:");
    }

    [Fact]
    public void A_stays_bill_lists_its_services_under_the_provisional_bills_heads_with_an_abstract()
    {
        BillLineDto Service(BillHead head, string code, string description, decimal quantity, decimal price, int day, string? doctor = null) => Line() with
        {
            Id = Guid.NewGuid(),
            Head = head,
            ServiceCode = code,
            Description = description,
            Quantity = quantity,
            UnitPrice = price,
            GrossAmount = quantity * price,
            TaxableAmount = quantity * price,
            NetAmount = quantity * price,
            PractitionerName = doctor,
            ServiceDate = Created.AddDays(day),
        };
        var bill = Final() with
        {
            Lines =
            [
                Service(BillHead.Rooms, "BED-GEN", "General ward bed", 1m, 1500m, -2),
                Service(BillHead.General, "VISIT-DR", "Consultant visit", 1m, 600m, -2, "Dr. R. Arun"),
                Service(BillHead.Rooms, "BED-GEN", "General ward bed", 1m, 1500m, -1),
                Service(BillHead.Pharmacy, "PHARM-MED", "Paracetamol 650 mg", 10m, 2.10m, -1),
                Service(BillHead.General, "VISIT-DR", "Consultant visit", 1m, 600m, -1, "Dr. S. Meena"),
            ],
            GrossAmount = 4221m,
        };

        var html = Render(bill);

        // The heads in the hospital's order, each with its total; a head with nothing under it does not print.
        html.IndexOf(">General</td>", StringComparison.Ordinal).ShouldBeLessThan(html.IndexOf(">Pharmacy</td>", StringComparison.Ordinal));
        html.IndexOf(">Pharmacy</td>", StringComparison.Ordinal).ShouldBeLessThan(html.IndexOf(">Rooms</td>", StringComparison.Ordinal));
        html.ShouldNotContain("X-ray and scan");
        html.ShouldContain("<tr class=\"head\"><td colspan=\"6\">General</td></tr>");
        html.ShouldContain("<tr class=\"head-total\"><td colspan=\"5\">General total</td><td class=\"num\">₹1,200.00</td></tr>");
        html.ShouldContain("<tr class=\"head-total\"><td colspan=\"5\">Issued to the ward</td><td class=\"num\">₹21.00</td></tr>");

        // The bed's two days are one row; each doctor's visit keeps its own.
        html.Split("General ward bed").Length.ShouldBe(2);
        html.ShouldContain("<td>23 Sep 2026 – 24 Sep 2026</td>");
        html.ShouldContain("<td class=\"num\">2</td>");
        html.Split("Consultant visit").Length.ShouldBe(3);

        // The abstract adds up to the bill's gross amount.
        var totals = BillDocument.Totals(bill);
        totals.TakeWhile(r => r.Label != "Gross amount").Select(r => (r.Label, r.Amount)).ShouldBe(
            [("General", 1200m), ("Pharmacy: issued to the ward", 21m), ("Rooms", 3000m)]);
        totals.TakeWhile(r => r.Label != "Gross amount").Sum(r => r.Amount).ShouldBe(4221m);
        html.ShouldContain("<h3>Abstract</h3>");

        // An OP bill has no heads.
        Render(Bill()).ShouldNotContain("Abstract");
    }

    [Fact]
    public void A_stays_bill_with_gst_and_a_discount_totals_every_amount_of_a_head()
    {
        var room = Line() with
        {
            Head = BillHead.Rooms,
            ServiceCode = "BED-DLX",
            Description = "Deluxe room",
            Quantity = 1m,
            UnitPrice = 6000m,
            GrossAmount = 6000m,
            LineDiscountAmount = 1000m,
            TaxRate = 5m,
            TaxableAmount = 5000m,
            CgstAmount = 125m,
            SgstAmount = 125m,
            NetAmount = 5250m,
        };
        var html = Render(Final() with
        {
            IsTaxInvoice = true,
            Lines = [room, room with { Id = Guid.NewGuid(), ServiceDate = Created.AddDays(1) }],
            GrossAmount = 12000m,
            LineDiscountAmount = 2000m,
            TaxableAmount = 10000m,
            CgstAmount = 250m,
            SgstAmount = 250m,
            NetAmount = 10500m,
        });

        html.ShouldContain("<tr class=\"head\"><td colspan=\"12\">Rooms</td></tr>");
        html.ShouldContain("<td colspan=\"5\">Rooms total</td><td class=\"num\">₹12,000.00</td><td class=\"num\">₹2,000.00</td><td class=\"num\">₹10,000.00</td>"
            + "<td class=\"num\"></td><td class=\"num\">₹250.00</td><td class=\"num\">₹250.00</td><td class=\"num\">₹10,500.00</td>");
        html.ShouldContain("<td class=\"num\">5%</td>");
    }

    [Fact]
    public void The_final_bill_accounts_for_the_whole_stay()
    {
        var bill = Final();
        var html = Render(bill, Stay(bill));

        html.ShouldContain("<h3>Stay summary: the whole stay</h3>");
        html.ShouldContain("<tr><td>NHIB26000038 (interim bill)</td><td>23 Sep 2026</td><td>20 Sep 2026 – 22 Sep 2026</td><td class=\"num\">₹14,350.00</td></tr>");
        html.ShouldContain("<tr><td>NHIB26000045 (this bill)</td><td>25 Sep 2026</td><td>23 Sep 2026 – 25 Sep 2026</td><td class=\"num\">₹12,775.00</td></tr>");
        html.ShouldContain("<td colspan=\"3\">Overall hospital charges for the stay</td><td class=\"num\">₹27,125.00</td>");
        html.ShouldContain("<h3>Advances received</h3>");
        html.ShouldContain("<tr><td>NHRC260000101</td><td>20 Sep 2026, 12:25 pm</td><td>Cash</td><td class=\"num\">₹10,000.00</td></tr>");
        html.ShouldContain("<tr class=\"strong\"><td>Balance to pay for the stay</td><td class=\"num\">₹7,125.00</td></tr>");
        html.ShouldContain("Balance to pay for the stay: Rupees Seven Thousand One Hundred Twenty Five Only");

        // The bill's own amount stays, and only one balance prints.
        html.ShouldContain("<tr class=\"strong\"><td>Net amount (this bill)</td><td class=\"num\">₹12,775.00</td></tr>");
        html.ShouldNotContain("<td>Balance due</td>");
        Render(bill with { IsFinalBill = false }, Stay() with { Account = null }).ShouldContain("<td>Balance due</td>");
    }

    [Fact]
    public void A_stays_balance_is_what_its_bills_owe_less_the_advance_still_held()
    {
        var bill = Final();
        var account = Stay(bill).Account!;

        // Nothing is adjusted yet: the bills owe ₹27,125 and ₹20,000 is held.
        BillDocument.StayTotals(bill, account).Select(r => (r.Label, r.Amount, r.Strong)).ShouldBe(
        [
            ("Overall hospital charges for the stay", 27125m, false),
            ("Less: advances received", -20000m, false),
            ("Balance to pay for the stay", 7125m, true),
        ]);

        // ₹14,000 of the advance is adjusted against the interim bill and ₹350 paid on it in cash; ₹500 of the rest is refunded.
        var paid = account with
        {
            Bills = [account.Bills[0] with { Paid = 14350m }, account.Bills[1] with { Payer = 5000m, Patient = 7775m, Debits = 100m, Credits = 300m }],
            AdvanceAdjusted = 14000m,
            AdvanceRefunded = 500m,
        };
        var due = paid.Bills.Sum(b => b.Patient + b.Debits - b.Credits - b.Paid + b.Refunded);
        paid.Balance.ShouldBe(due - (paid.AdvanceReceived - paid.AdvanceAdjusted - paid.AdvanceRefunded));
        var totals = BillDocument.StayTotals(bill with { PayerName = "Star Health" }, paid);
        totals.Select(r => (r.Label, r.Amount)).ShouldBe(
        [
            ("Overall hospital charges for the stay", 27125m),
            ("Less: payable by Star Health", -5000m),
            ("Add: debit notes", 100m),
            ("Credit notes / write-off", -300m),
            ("Less: advances received", -20000m),
            ("Add: advance refunded", 500m),
            ("Less: other payments", -350m),
            ("Balance to pay for the stay", 2075m),
        ]);
        totals.SkipLast(1).Sum(r => r.Amount).ShouldBe(totals[^1].Amount, "the rows add up to the balance");

        // More was taken than the stay came to: the hospital owes the patient.
        BillDocument.StayTotals(bill, account with { AdvanceReceived = 30000m })[^1].ShouldBe(new BillTotalRow("Refundable to patient", 2875m, Strong: true));
        Render(bill, Stay(bill) with { Account = account with { AdvanceReceived = 30000m } }).ShouldNotContain("Balance to pay for the stay");
    }

    [Fact]
    public void A_final_bill_shows_the_pharmacys_two_kinds_apart_and_adds_what_its_counter_is_owed()
    {
        var bill = Final();
        var stay = Stay(bill);
        Render(bill, stay).ShouldNotContain("<h3>Pharmacy for the whole stay</h3>");

        var account = stay.Account! with
        {
            WardMedicines = 2140m,
            PharmacyBills = [new CounterCreditBill("NHPH260000077", Created.AddDays(-1), 300m, 60m, 240m), new CounterCreditBill("NHPH260000081", Created, 400m, 0m, 400m)],
        };
        var html = Render(bill, stay with { Account = account });
        html.ShouldContain("<h3>Pharmacy for the whole stay</h3>");
        html.ShouldContain("<tr><td>Medicines issued to the ward (in the charges above)</td><td></td><td class=\"num\">₹2,140.00</td></tr>");
        html.ShouldContain("<tr><td>Pharmacy counter credit bill NHPH260000077</td><td>24 Sep 2026</td><td class=\"num\">₹240.00</td></tr>");
        html.ShouldContain("Balance to pay for the stay: Rupees Seven Thousand Seven Hundred Sixty Five Only");

        // The ward's medicines are in the hospital's charges already; only the counter's dues are added.
        BillDocument.StayTotals(bill, account).Select(r => (r.Label, r.Amount)).ShouldBe(
        [
            ("Overall hospital charges for the stay", 27125m),
            ("Add: pharmacy counter credit bills", 640m),
            ("Overall total for the stay", 27765m),
            ("Less: advances received", -20000m),
            ("Balance to pay for the stay", 7765m),
            ("Pay at the billing counter", 7125m),
            ("Pay at the pharmacy counter", 640m),
        ]);
        account.Balance.ShouldBe(7125m, "what the hospital's own bills are owed does not change");

        // The counter's own copy says it too.
        var kept = Strip(bill, stay with { Account = account });
        kept.ShouldContain("Pay at the billing counter: <b>₹7,125.00</b>");
        kept.ShouldContain("Pay at the pharmacy counter: <b>₹640.00</b>");

        // With nothing owed at the pharmacy there is one counter, and one balance.
        Render(bill, stay).ShouldNotContain("counter</td>");
    }

    /// <summary>
    /// The advance pays the hospital's bills only and the rest of it is refunded, so it never pays the pharmacy's. Charges of
    /// ₹27,125 and ₹640 due at the pharmacy, with an advance below, at and above the charges.
    /// </summary>
    [Theory]
    [InlineData(20000, "Balance to pay for the stay", 7765, "Pay at the billing counter", 7125, true)]
    [InlineData(27125, "Balance to pay for the stay", 640, "Pay at the billing counter", 0, true)]
    [InlineData(27325, "Balance to pay for the stay", 440, "Refund at the billing counter", 200, false)]
    [InlineData(27765, "Balance to pay for the stay", 0, "Refund at the billing counter", 640, false)]
    [InlineData(30000, "Net refund for the stay, both counters together", 2235, "Refund at the billing counter", 2875, false)]
    public void What_is_paid_at_each_counter_comes_to_the_balance(
        int advance, string balanceLabel, int balance, string billingLabel, int billing, bool inWords)
    {
        var bill = Final();
        var stay = Stay(bill);
        var account = stay.Account! with
        {
            AdvanceReceived = advance,
            PharmacyBills = [new CounterCreditBill("NHPH260000077", Created.AddDays(-1), 300m, 60m, 240m), new CounterCreditBill("NHPH260000081", Created, 400m, 0m, 400m)],
        };

        var rows = BillDocument.StayTotals(bill, account);
        rows.TakeLast(3).Select(r => (r.Label, r.Amount)).ShouldBe([(balanceLabel, balance), (billingLabel, billing), ("Pay at the pharmacy counter", 640m)]);

        decimal Signed(BillTotalRow row) => row.Label.Contains("efund", StringComparison.Ordinal) ? -row.Amount : row.Amount;
        (Signed(rows[^2]) + Signed(rows[^1])).ShouldBe(Signed(rows[^3]), "the two counters come to the balance");

        // The words name one amount to pay, so they print only when nothing is handed back.
        Render(bill, stay with { Account = account }).Contains("Balance to pay for the stay: Rupees", StringComparison.Ordinal).ShouldBe(inWords);
    }

    [Fact]
    public void The_counters_bill_ends_with_the_reception_copy_which_nobody_signs()
    {
        Render(Final(), Stay()).ShouldNotContain(ReceptionStrip, Case.Sensitive, "only the counter keeps one");

        var stay = Strip(Final(), Stay());
        foreach (var text in new[] { "Reception copy", "NHIB26000045", "25 Sep 2026", "Kavitha R", "Ravi Kumar", "NH26000123", "IPD no.", "NHIP26000052", "₹27,125.00", "₹7,125.00" })
        {
            stay.ShouldContain(text);
        }

        stay.ShouldNotContain("attendant");
        stay.ShouldNotContain("signatory");

        var held = Strip(Bill() with { Status = BillStatus.PartiallyPaid, PaidAmount = 200m, DueAmount = 300m }, new BillParticulars { OpNumber = "NHV260000903" });
        foreach (var text in new[] { "OPD no.", "NHV260000903", "Hold", "₹500.00", "₹200.00", "₹300.00" })
        {
            held.ShouldContain(text);
        }

        // An estimate and a bill that no longer stands have nothing for the counter to keep.
        foreach (var status in new[] { BillStatus.Draft, BillStatus.Cancelled })
        {
            BillDocument.Build(Bill() with { Status = status }, Letterhead, atTheCounter: true).ToHtml().ShouldNotContain(ReceptionStrip);
        }
    }

    [Fact]
    public void The_stays_text_is_encoded()
    {
        var bill = Final();
        var stay = Stay(bill);
        var html = BillDocument.Build(bill, Letterhead, atTheCounter: true, particulars: stay with
        {
            Age = Hostile,
            Mobile = Hostile,
            OpNumber = Hostile,
            Doctor = Hostile,
            BilledBy = Hostile,
            Stay = stay.Stay! with { AdmissionNumber = Hostile, Department = Hostile, Beds = [Hostile], Procedures = [Hostile] },
            Account = stay.Account! with { Bills = [stay.Account.Bills[0] with { Number = Hostile }], Advances = [stay.Account.Advances[0] with { ReceiptNumber = Hostile, Modes = Hostile }] },
        }).ToHtml();

        html.ShouldNotContain("<script>");
        html.Split("</style>").Length.ShouldBe(2);
    }

    private const string ReceptionStrip = "<div class=\"reception keep\">";

    // What the counter keeps of the bill it prints.
    private static string Strip(BillDetail bill, BillParticulars particulars)
    {
        var parts = BillDocument.Build(bill, Letterhead, particulars: particulars, atTheCounter: true).ToHtml().Split(ReceptionStrip);
        parts.Length.ShouldBe(2, "one strip, on the bill's own page");
        return parts[1];
    }

    private static string Render(BillDetail bill, BillParticulars particulars) => BillDocument.Build(bill, Letterhead, particulars: particulars).ToHtml();

    // The final bill of a stay billed in parts, unpaid as yet.
    private static BillDetail Final()
    {
        var line = Line() with { UnitPrice = 12775m, GrossAmount = 12775m, TaxableAmount = 12775m, NetAmount = 12775m };
        return Bill() with
        {
            BillNumber = "NHIB26000045",
            Type = BillType.InPatient,
            IsFinalBill = true,
            Status = BillStatus.Finalized,
            Lines = [line],
            GrossAmount = 12775m,
            TaxableAmount = 12775m,
            NetAmount = 12775m,
            PatientAmount = 12775m,
            PaidAmount = 0m,
            DueAmount = 12775m,
            Receipts = [],
        };
    }

    private static BillParticulars Stay(BillDetail? bill = null) => new()
    {
        Age = "58Y",
        Gender = Gender.Male,
        Mobile = "90000 12345",
        OpNumber = "NHV260000871",
        Doctor = "Dr. R. Arun",
        BilledBy = "Kavitha R",
        Stay = new BillStay("NHIP26000052", Created.AddDays(-5), Created.AddHours(-1), null, "General Medicine", ["ICU · ICU-2", "General ward · GW-14"], ["Open heart surgery"]),
        Account = new StayAccount(
            [
                new StayBill(Guid.NewGuid(), "NHIB26000038", Created.AddDays(-2), false, new(2026, 9, 20), new(2026, 9, 22), 14350m, 0m, 14350m, 0m, 0m, 0m, 0m),
                new StayBill(bill?.Id ?? Guid.NewGuid(), "NHIB26000045", Created, true, new(2026, 9, 23), new(2026, 9, 25), 12775m, 0m, 12775m, 0m, 0m, 0m, 0m),
            ],
            [
                new StayAdvance("NHRC260000101", Created.AddDays(-5).AddMinutes(25), "Cash", 10000m),
                new StayAdvance("NHRC260000118", Created.AddDays(-2), "Upi", 10000m),
            ],
            20000m, 0m, 0m),
    };

    private static EInvoiceStamp Stamp() =>
        new(new string('b', 64), "112610087654321", Created.AddMinutes(10), "eyJ.e30.c2ln", "data:image/svg+xml;base64,PHN2Zy8+");

    private static CreditNoteDto Note(BillDetail bill) => new(
        Guid.NewGuid(), "NHCN26000007", CreditNoteKind.CreditNote, 118m, "Charged twice", Created.AddDays(1), "Meena (accounts)", "Ravi (billing)",
        TaxableAmount: 100m, GstAmount: 18m, GstTimeBarred: false,
        Lines: [new CreditNoteLineDto(bill.Lines[0].Id, "Executive health check-up", "999311", 18m, 118m, 100m, 9m, 9m, 0m)],
        EInvoice: new EInvoiceStamp(new string('c', 64), "112610012345678", Created.AddDays(1), "eyJ.e30.c2ln", "data:image/svg+xml;base64,PHN2Zy8+"));

    private static string Render(BillDetail bill) => BillDocument.Build(bill, Letterhead).ToHtml();

    private static BillDetail Taxed()
    {
        var line = Line() with { UnitPrice = 1000m, GrossAmount = 1000m, TaxRate = 18m, TaxableAmount = 1000m, CgstAmount = 90m, SgstAmount = 90m, NetAmount = 1180m };
        return Bill() with
        {
            IsTaxInvoice = true,
            Lines = [line],
            GrossAmount = 1000m,
            TaxableAmount = 1000m,
            CgstAmount = 90m,
            SgstAmount = 90m,
            TaxAmount = 180m,
            NetAmount = 1180m,
            PatientAmount = 1180m,
            PaidAmount = 1180m,
        };
    }

    // A paid OP consultation bill, as BillQueries.DetailAsync returns it.
    private static BillDetail Bill() => new(
        Id: Guid.NewGuid(), BillNumber: "NHOB260000001", Type: BillType.OutPatient, IsFinalBill: false, Status: BillStatus.Paid, FacilityId: Guid.NewGuid(),
        PatientId: Guid.NewGuid(), Uhid: "NH26000123", PatientName: "Ravi Kumar", VisitId: Guid.NewGuid(), AdmissionId: null, IpAccountId: null,
        PayerType: PayerType.Self, PayerId: null, PayerName: null, TariffPlanId: null, TariffPlanName: "General", PolicyId: null, PreAuthorizationId: null,
        CoPayPercent: 0m, PayerCoverageLimit: null, BillDiscountPercent: null, BillDiscountValue: null, DiscountReason: null, ApprovedDiscountAmount: 0m,
        GrossAmount: 500m, PackageCoveredAmount: 0m, TariffDiscountAmount: 0m, LineDiscountAmount: 0m, BillDiscountAmount: 0m, DiscountAmount: 0m,
        TaxableAmount: 500m, CgstAmount: 0m, SgstAmount: 0m, IgstAmount: 0m, PlaceOfSupply: "33", IsInterState: false, TaxAmount: 0m, RoundOffAmount: 0m, NetAmount: 500m, PayerAmount: 0m, PatientAmount: 500m,
        CoPayAmount: 0m, NonPayableAmount: 0m, PaidAmount: 500m, RefundedAmount: 0m, CreditAmount: 0m, DueAmount: 0m, RefundableAmount: 0m,
        PayerSettledAmount: 0m, PayerDisallowedAmount: 0m, IsTaxInvoice: false, CreatedAt: Created, FinalizedAt: Created.AddMinutes(5), CancelledAt: null,
        CancelReason: null, Notes: null, Lines: [Line()], Receipts: [Receipt()], Refunds: [], CreditNotes: [], PendingDiscount: null, Package: null,
        Version: 3);

    private static BillLineDto Line() => new(
        Id: Guid.NewGuid(), ChargeId: Guid.NewGuid(), ServiceItemId: Guid.NewGuid(), ServiceCode: "CONS-NEW", Description: "Consultation",
        Category: ServiceCategory.Consultation, SacCode: "999312", Quantity: 1.000m, UnitPrice: 500m, GrossAmount: 500m, PackageCoveredAmount: 0m,
        TariffDiscountAmount: 0m, LineDiscountAmount: 0m, BillDiscountShare: 0m, TaxRate: 0m, TaxableAmount: 500m, CgstAmount: 0m, SgstAmount: 0m,
        IgstAmount: 0m, NetAmount: 500m, IsDiscountAllowed: true, IsPayerPayable: true, PractitionerId: null, PractitionerName: "Dr. Asha Rao", DepartmentId: null,
        ServiceDate: Created, IsReturn: false);

    private static ReceiptSummary Receipt() => new(Guid.NewGuid(), "NHRC260000001", ReceiptPurpose.BillPayment, 500m, "Cash + Upi", Created.AddMinutes(6));
}
