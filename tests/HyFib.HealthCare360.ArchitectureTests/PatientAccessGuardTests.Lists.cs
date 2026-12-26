namespace HyFib.HealthCare360.ArchitectureTests;

public sealed partial class PatientAccessGuardTests
{
    private const string ResolvesReport =
        "Resolves a report's id to its study's id and the report's status (ReportStudyLookup), for a link to the report: nothing of "
        + "the patient or of the report. The study then opens with the check.";

    private const string RoomOrderStep =
        "Moves on an order placed from a bed's QR code and answers with it, naming a restricted patient by initials to a user who may not open the record (RoomOrderService.ToDtosAsync, HiddenNamesAsync). The canteen manager, who may not open a restricted record, takes the food to the bed it was ordered from, from the orders board, which shows the patient by initials with the bed and the diet.";

    private const string Undecided =
        " Serving a restricted patient here may be by design: whether it should check is left to the hospital (SECURITY.md, restricted records).";

    /// <summary>Endpoints that address a patient's record and need not check that the user may open it, each with why.</summary>
    private static readonly Dictionary<string, string> NeedsNoCheck = new(StringComparer.Ordinal)
    {
        ["POST /api/v1/patients/{id:guid}/break-glass"] =
            "Asks for emergency access to the record: how a user who may not open it opens it, with a written reason; the access expires and is flagged for review (PatientAccessGuard.BreakGlassAsync, SECURITY.md).",
        ["POST /api/v1/radiology/studies/{id:guid}/ai-findings"] =
            "The AI engine posts its finding for every study it reads, a restricted record's too, so a VIP's study keeps its triage and urgent alert; its account holds no restricted-read (RadiologyEndpoints.Map).",
        ["GET /api/v1/radiology/reports/{reportId:guid}"] = ResolvesReport,
        ["GET /api/v1/cardiology/reports/{reportId:guid}"] = ResolvesReport,

        // ABDM
        ["POST /api/v1/abdm/shares/{id:guid}/dismiss"] =
            "Takes a waiting ABHA share off the desk's queue (AbdmProfileShareService.DismissAsync): it changes only the share and unlinks the patient it matched. The answer names that patient by the initials for a restricted one the user may not open (AbdmProfileShareService.PatientsAsync, PatientAccessGuard.HiddenNamesAsync).",
        ["POST /api/v1/abdm/shares/{id:guid}/registered"] =
            "Marks a waiting ABHA share done as the patient the desk chose or registered (AbdmProfileShareService.RegisteredAsync): it checks only that the patient is active and puts their id on the share. The answer names the patient by the initials for a restricted one the user may not open (PatientsAsync, HiddenNamesAsync). The front office, which holds patients.register and may not break the glass, does it from the queue, which shows a restricted patient by the initials." + Undecided,

        // AI
        ["GET /api/v1/ai/usage"] =
            "The AI usage log, for the administrator (ai.settings.manage): each call's purpose, provider, tokens, time and outcome, with the user's and the patient's ids only, never a name or what was sent (AiStatusEndpoints.Usage, AiUsageDto). The userId it is filtered by is a member of staff.",

        // Ambulance
        ["POST /api/v1/ambulance/vehicles"] =
            "Adds or changes a vehicle and answers with the fleet (AmbulanceService.VehiclesAsync): each vehicle's papers, and the id of the trip it is on. The trip's patient is never shown.",

        // Beds
        ["POST /api/v1/beds/{id:guid}/reserve"] =
            "Reserves a bed for a patient (BedService.ReserveAsync): it checks only that the patient is active and puts their id on the bed (BedDto.ReservedForPatientId). Nothing of the record is shown or changed. The admission desk reserves beds for every patient and cannot break the glass." + Undecided,
        ["GET /api/v1/beds/available"] =
            "Lists the vacant beds, and for a patient whether each ward may take them (BedBoardService.AvailableAsync, WardEligibility.Check): it reads the patient's gender and date of birth for that alone, and answers with beds and wards, never the patient (AvailableBedDto). Reserving the bed and admitting the patient are endpoints of their own.",

        // Billing
        ["GET /api/v1/billing/disputes/{id:guid}"] =
            "Shows a chargeback case (PaymentDisputeService.GetAsync): its number, the bank's reason and deadline, the receipt's number, mode and amount, and the staff who worked it, never the patient (PaymentDisputeDto).",
        ["GET /api/v1/billing/gateway/exceptions/{id:guid}"] =
            "Shows a reconciliation exception (GatewayDiscrepancyService.GetAsync): the gateway's ids and amounts, and the bill, receipt, refund or booking it concerns by number only, never a patient's name (GatewayDiscrepancyDto).",
        ["GET /api/v1/billing/gateway/settlements/{id:guid}"] =
            "Shows a gateway settlement and its transactions (GatewaySettlementService.GetAsync): gateway ids, amounts and fees, and the receipt or refund each matched by number only, never a patient (SettlementLineDto).",
        ["GET /api/v1/billing/pos/sales/{id:guid}"] =
            "The counter's poll of a card/UPI sale (PosService.RefreshAsync), answered with the sale's terminal, amount, status and receipt id, no patient (PosSaleDto). It meets the patient's bill or stay only on the way to recording an approved sale's receipt where the sale was started, which checks.",
        ["GET /api/v1/billing/shifts/{id:guid}"] =
            "Shows a cashier's shift (ShiftService.GetAsync): its counter, float, totals by payment mode and receipt count (ShiftDto). It reads the shift's receipts and refunds only to add them up, never a patient.",
        ["POST /api/v1/billing/disputes/"] =
            "Opens a chargeback case from the bank's notice, by receipt number (PaymentDisputeService.OpenFromNoticeAsync), and answers with the case, never the patient (PaymentDisputeDto). It meets the receipt only to tie the case to it.",
        ["POST /api/v1/billing/disputes/{id:guid}/accept-loss"] =
            "Asks a second person to reverse the receipt payment a chargeback took back (PaymentDisputeService.AcceptLossAsync, ReversalService.RequestReceiptReversalAsync): once approved, the patient's bill owes the money again, or their advance holds less. It answers with the request, by receipt, bill or admission numbers and amounts, no name. The accountant, who works every patient's chargebacks from a list that names no patient (PaymentDisputeService.ListAsync) and may not break the glass, accepts the loss; asking from the receipt itself checks (PaymentEndpoints.ReverseReceipt)." + Undecided,
        ["POST /api/v1/billing/disputes/{id:guid}/details"] =
            "Corrects a chargeback case's details (PaymentDisputeService.DescribeAsync): it changes only the case and answers with it, never the patient (PaymentDisputeDto).",
        ["POST /api/v1/billing/disputes/{id:guid}/evidence"] =
            "Records the evidence sent to the bank for a chargeback (PaymentDisputeService.RecordEvidenceAsync): it changes only the case and answers with it, never the patient (PaymentDisputeDto).",
        ["POST /api/v1/billing/disputes/{id:guid}/won"] =
            "Closes a chargeback case as won (PaymentDisputeService.WinAsync): it changes only the case and answers with it, never the patient (PaymentDisputeDto).",
        ["POST /api/v1/billing/gateway/exceptions/{id:guid}/record-receipt"] =
            "Records the receipt for money the gateway took that no receipt records, on the bill, admission or booking it was paid for, or else as an advance in the patient's name (GatewayDiscrepancyActions.RecordReceiptAsync), and answers with the exception by document numbers only (GatewayDiscrepancyDto). The accountant, who works every patient's reconciliation exceptions from a list that names no patient (GatewayDiscrepancyService.ListAsync) and may not break the glass, records it. Running the check again (retry) records a receipt through the same code, but only where the order was for, as the gateway's webhook would." + Undecided,
        ["POST /api/v1/billing/gateway/exceptions/{id:guid}/resolve"] =
            "Marks a reconciliation exception resolved with the accountant's note (GatewayDiscrepancyService.ResolveAsync): it changes only the exception and answers with it by document numbers, never a name (GatewayDiscrepancyDto).",
        ["POST /api/v1/billing/gateway/exceptions/{id:guid}/retry"] =
            "Runs a reconciliation exception's check again (GatewayDiscrepancyActions.RetryAsync) and answers with a message and the exception by document numbers, never a name. It meets the patient's bill or stay only on the way to recording a payment the gateway took where its order was for, as the gateway's webhook would.",
        ["POST /api/v1/billing/packages/"] =
            "Adds a package to the tariff, with its price and covers (PackageEndpoints.Create), and answers with the package (PackageDetail). It meets admissions only to count the stays on the package for the approver (PackageApprovals.AskAsync), never a patient.",
        ["POST /api/v1/billing/payment-links/"] =
            "Sends a payment link for a bill's balance or an admission's advance (PaymentGatewayService.CreateLinkAsync): the patient's name, phone and e-mail go to the payment gateway with the order, and the link to the patient's own phone by SMS or WhatsApp; it answers with the order by ids and amount, no name (GatewayOrderDto). Cashiers, billing and the front office, who may not break the glass, pick the bill or admission on the payment-links page from the bill and admission lists, which show a restricted patient by initials (BillEndpoints.List, IpEndpoints.List, HiddenNamesAsync)." + Undecided,
        ["POST /api/v1/billing/payment-links/{id:guid}/refresh"] =
            "Asks the gateway whether a payment link was paid (PaymentGatewayService.RefreshAsync) and answers with the order by ids and amount, no name (GatewayOrderDto). It meets the patient's bill or stay only on the way to recording a captured payment where the link was for, as the gateway's webhook would.",
        ["POST /api/v1/billing/pos/sales/{id:guid}/cancel"] =
            "Cancels a card/UPI sale on the terminal, with the cashier's note (PosService.CancelAsync), and answers with the sale, no patient (PosSaleDto).",
        ["POST /api/v1/billing/pos/settlements/lines/{id:guid}/review"] =
            "Records an accountant's review of an acquirer's settled transaction (PosSettlementService.ReviewAsync) and answers with the line: amounts, terminal and card details, and the receipt or refund by number, never a patient (PosSettlementService.ToDtosAsync).",
        ["POST /api/v1/billing/shifts/{id:guid}/close"] =
            "Closes a cashier's shift with the cash declared (ShiftService.CloseAsync) and answers with the shift (ShiftDto). It reads the shift's receipts and refunds only to add them up, never a patient.",
        ["PUT /api/v1/billing/packages/{id:guid}"] =
            "Changes a package's price or covers (PackageEndpoints.Update) and answers with the package (PackageDetail) or the request for a second person. It meets admissions only to count the stays on the package for the approver (PackageApprovals.AskAsync), never a patient.",
        ["GET /api/v1/billing/payment-links/"] =
            "Lists the payment links of a bill or a stay (GatewayEndpoints.ListLinks, PaymentGatewayService.ToDto): the gateway's order, amount, status and link, with the bill, stay and receipt by id, never the patient's name or contact (GatewayOrderDto).",
        ["GET /api/v1/billing/tariffs/quote"] =
            "Prices a service under the tariff plan of a visit or a stay (TariffEndpoints.Quote, TariffService.QuoteAsync): the price, the plan's name, the bed's multiplier and the tax, nothing of the patient (PriceQuoteDto). The charge is then posted with the check (ChargeEndpoints).",

        // Blood bank
        ["GET /api/v1/blood-bank/requests/{id:guid}/compatible-units"] =
            "Lists the units that suit a request (TransfusionEndpoints.CompatibleUnits): each unit's number, group, volume and expiry (CompatibleUnitDto). It reads the request only for its component and the group of the patient's sample, which it uses to choose the units and never shows.",
        ["POST /api/v1/blood-bank/donors/{id:guid}/donations"] =
            "Records a donor's donation (DonorService.CollectAsync), and a donor is not a patient. It names a patient only when the blood replaces blood given to one (ReplacementForPatientId), which it checks exists and keeps as an id; it answers with the donation's id.",
        ["POST /api/v1/blood-bank/issues/{id:guid}/reactions"] =
            "Reports a reaction to an issued unit (TransfusionService.ReportReactionAsync), a restricted patient's too, and answers with the reaction's id only. The doctor or the blood bank officer reports it without opening the record (SpecialtyCareListPrivacyTests)." + Undecided,
        ["POST /api/v1/blood-bank/issues/{id:guid}/return"] =
            "Takes an issued unit back (TransfusionService.ReturnAsync), a restricted patient's too: it restocks the unit, or discards it when it cannot be restocked, and answers with the issue (the unit, the times, the charge status), never the patient's name. The blood bank officer, who cannot break the glass, must do it, in particular the recall of a unit after a reaction to another unit of its donation (BloodCrossMatchWindowAndReactionHoldTests)." + Undecided,
        ["POST /api/v1/blood-bank/reactions/{id:guid}/close"] =
            "Closes the investigation of a reaction with its classification and findings (TransfusionService.CloseReactionAsync) and answers 204. The blood bank officer, who cannot break the glass, does it from the reactions list (reactions.tsx), where a restricted patient is shown as 'Restricted patient' and the reaction in words is withheld (TransfusionEndpoints.ListReactions)." + Undecided,
        ["POST /api/v1/blood-bank/reactions/{id:guid}/investigate"] =
            "Starts the investigation of a reaction (TransfusionService.InvestigateReactionAsync): it changes the reaction's state and answers 204. Nothing of the patient is shown.",
        ["POST /api/v1/blood-bank/requests"] =
            "Asks for blood for a patient (TransfusionService.CreateRequestAsync), a restricted one too, and answers with the request's id and number only. The doctor or nurse asks from the patient search (PatientPicker, which lists a restricted patient by initials and UHID), and the blood bank officer, who holds bloodbank.requests.create and cannot break the glass, may too." + Undecided,
        ["POST /api/v1/blood-bank/requests/{id:guid}/emergency-release"] =
            "The treating doctor authorises uncross-matched release of blood for a request (TransfusionService.AuthoriseEmergencyReleaseAsync), a restricted patient's too: it records the doctor's reason on the request and answers 204. The doctor releases it without opening the record (SpecialtyCareListPrivacyTests)." + Undecided,
        ["POST /api/v1/blood-bank/requests/{id:guid}/issues"] =
            "Issues a unit for a request (TransfusionService.IssueAsync), a restricted patient's too, and answers with the issue: the unit, its group and the time, never the patient's name (BloodIssueDto). The blood bank officer, who cannot break the glass, issues it: the request list keeps the UHID, the component and the group so that the blood is still issued (TransfusionEndpoints.ListRequests)." + Undecided,
        ["POST /api/v1/blood-bank/units/{id:guid}/discard"] =
            "Discards a unit of blood by its id with a reason (InventoryEndpoints.Discard), and frees the request it was reserved for. It answers 204 and never reads a patient's record.",
        ["POST /api/v1/blood-bank/units/{id:guid}/release-hold"] =
            "Lifts the hold on a unit after a reaction to another unit of its donation, with a reason (TransfusionService.ReleaseHoldAsync), and answers 204. It meets the reaction's patient only on the way to what it changes. Nothing of the patient is shown.",
        ["PUT /api/v1/blood-bank/reactions/{id:guid}/classification"] =
            "Classifies a reaction, its severity and imputability (ReactionClassificationService.ClassifyAsync), and answers 204, or 202 with the approval a lowering waits for, which shows the unit, who reported the reaction, its severity and type and the officer's reason, never the patient. The blood bank officer, who alone holds bloodbank.reactions.investigate and cannot break the glass, classifies from the reactions list (reactions.tsx, ClassifyReactionDialog), where a restricted patient is shown as 'Restricted patient' and the reaction in words is withheld (TransfusionEndpoints.ListReactions)." + Undecided,

        // Canteen
        ["POST /api/v1/canteen/sales"] =
            "Rings up a canteen bill (CanteenService.CreateSaleAsync). A patient it names is only checked to exist and kept as an id. The bill carries the name the counter typed (CustomerName), never the registration's.",
        // Food ordered from a bed's QR code (CAN-05): the order came from the patient's own bed, and the canteen takes it there.
        ["POST /api/v1/canteen/room-orders/{id:guid}/accept"] =
            RoomOrderStep + " Taking the order on (RoomOrderService.AcceptAsync)." + Undecided,
        ["POST /api/v1/canteen/room-orders/{id:guid}/cancel"] =
            RoomOrderStep + " Cancelling it, or recording it not accepted at the bed, at no charge (RoomOrderService.CancelAsync)." + Undecided,
        ["POST /api/v1/canteen/room-orders/{id:guid}/deliver"] =
            RoomOrderStep + " Handing it over, which charges the stay through billing (RoomOrderService.DeliverAsync)." + Undecided,
        ["POST /api/v1/canteen/room-orders/{id:guid}/dispatch"] =
            RoomOrderStep + " Sending it to the bed (RoomOrderService.DispatchAsync)." + Undecided,
        ["GET /api/v1/canteen/sales/{id:guid}"] =
            "Shows a canteen bill (CanteenEndpoints.GetSale): its items, totals, payment and the name the counter typed (CanteenSaleDto). The patient id it may carry is neither followed nor shown.",
        ["POST /api/v1/canteen/sales/{id:guid}/cancel"] =
            "Asks a second person to cancel a canteen bill (CanteenService.AskCancelAsync). The bill's patient id goes with the request only as its subject (ApprovalSubject). Nothing of the patient is read or shown.",

        // CRM
        ["GET /api/v1/crm/campaigns/{id:guid}/delivery"] =
            "Counts a campaign's messages by state: queued, sent, failed, skipped, opted out (CampaignService.DeliveryAsync). It reads each recipient's status, never who they are.",
        ["GET /api/v1/crm/referring-doctors/{id:guid}/stats"] =
            "Counts a referring doctor's referred visits by month, department and type (ReferralService.StatsAsync). Only the counts are shown, never the referred patients.",
        ["POST /api/v1/crm/campaigns/audience-preview"] =
            "Counts the patients a segment reaches and shows five of them by UHID, first name with the last initial, age and city (CampaignService.PreviewAsync); a restricted patient the user may not open shows as initials (PatientAccessGuard.HiddenNamesAsync).",
        ["POST /api/v1/crm/campaigns/{id:guid}/schedule"] =
            "Asks for a campaign to be scheduled and answers with the approval (CampaignService.ScheduleAsync): the campaign's name, message and channel, and how many patients agreed to messages. It reads the audience only to count it; no patient is named.",
        ["POST /api/v1/crm/follow-ups/"] =
            "Adds a call task for the patient picked and answers with its id (FollowUpService.CreateAsync); the patient is read only to check they are active. The CRM executive, who may not break the glass, picks them in patient search, which shows a restricted patient by initials and UHID; the worklist shows them by initials too (FollowUpEndpoints.List) and opening the task is refused (FollowUpEndpoints.Get)." + Undecided,
        ["POST /api/v1/crm/leads/"] =
            "Records an enquiry and answers with its number and the id of a registered patient with the same phone number (LeadService.CreateAsync, LeadCreated.ExistingPatientId); nothing of that patient is shown.",
        ["POST /api/v1/crm/leads/{id:guid}/convert"] =
            "Links a lead to the patient picked, or registers a new one, and answers with the patient's id and UHID (LeadService.ConvertAsync, LeadConversion); nothing else of the record is read or shown. The CRM executive and the front office, who may not break the glass, pick the patient in patient search, which shows a restricted patient by initials and UHID." + Undecided,
        ["POST /api/v1/crm/patients/{patientId:guid}/marketing-opt-out"] =
            "Records that the patient withdrew their marketing consent, with the reason, and answers 204 (CommunicationConsentService.OptOutAsync); the patient is read only to check they exist. Open to any staff who work with patients, the front office and the CRM executive included, who may not break the glass: a withdrawal must not wait (Patient360Endpoints)." + Undecided,

        // CSSD
        ["POST /api/v1/cssd/issues"] =
            "Issues scanned sterile packs to a department (CssdService.IssueAsync). It takes no patient: the issue's patient id stays empty until the pack's use is recorded.",
        ["POST /api/v1/cssd/issues/{id:guid}/acknowledge-recall"] =
            "Acknowledges a recall on a pack issue with the action taken (CssdService.AcknowledgeRecallAsync): it reads and changes only the issue and answers 204. The patient the pack was used on is neither read nor shown.",
        ["POST /api/v1/cssd/issues/{id:guid}/use"] =
            "Records the patient a pack was used on, for recall tracing (CssdService.RecordUseAsync): it checks only that the patient exists and puts their id on the issue, answering 204. The OT coordinator and the CSSD technician, who hold cssd.requests or cssd.process and may not break the glass, pick the patient from the patient search, which shows a restricted patient by the initials and UHID." + Undecided,
        ["POST /api/v1/cssd/loads/{id:guid}/biological-indicator"] =
            "Records a load's biological indicator and, on a failure, recalls its packs (SterilizationService.RecordBiologicalIndicatorAsync). It changes loads, packs and issues, and the recall alert names a restricted patient by the initials whoever asks (SterilizationService.PatientNamesAsync, PatientAccessGuard.RestrictedPatientsAsync). The answer is the load.",
        ["POST /api/v1/cssd/receipts"] =
            "Receives soiled trays from a department and marks the returned pack issues returned (CssdService.ReceiveSoiledAsync). It counts instruments against the set's count sheet and never reads or shows the patient an issue was used on.",
        ["GET /api/v1/cssd/issues"] =
            "Lists a department's or a load's pack issues (CssdEndpoints.ListIssues, CssdService.IssueDtosAsync): the pack, set, load and department, and the patient a pack was used on by id only, never a name (SetIssueDto).",

        // Dialysis
        ["POST /api/v1/dialysis/dialyzers/{id:guid}/discard"] =
            "Discards a dialyzer by its id with a reason (DialysisService.DiscardDialyzerAsync) and answers 204. No patient is read or shown.",
        ["POST /api/v1/dialysis/sessions"] =
            "Books a dialysis session for a patient (DialysisService.ScheduleAsync), a restricted one too, and answers with the session's id. The nurse, doctor or technician books it from the board's list of patients due (DialysisSessionEndpoints.Board), which keeps a restricted patient's UHID, or from the patient search (PatientPicker); the technician cannot break the glass, and the booking dialog goes on when the profile read is refused." + Undecided,
        ["POST /api/v1/dialysis/sessions/{id:guid}/charges/retry"] =
            "Posts again the charges of a completed session (DialysisService.RetryChargesAsync) and answers with the outcome only: whether it was posted, and the billing error if not (ChargeOutcome). Nothing of the patient is shown.",
        ["PUT /api/v1/dialysis/sessions/{id:guid}/machine"] =
            "Assigns a machine to a session (DialysisService.AssignMachineAsync) and answers 204. It reads the patient's infection status only to choose a machine of the right category (DialysisService.AssignCoreAsync), and shows nothing. The board offers it on a restricted patient's masked row (DialysisSessionEndpoints.Board).",

        // Dietary
        ["POST /api/v1/dietary/meal-plans/deliveries"] =
            "Marks the planned meals of one ward and round delivered (MealPlanService.DeliverWardRoundAsync) and answers with the number marked: no patient is named, chosen or shown.",
        ["POST /api/v1/dietary/meals/{id:guid}/delivery"] =
            "Records a planned meal delivered, not taken or returned (MealPlanService.RecordDeliveryAsync) and answers with the meal, naming a restricted patient by initials to a user who may not open the record (MealPlanService.MealDtosAsync, HiddenNamesAsync). The canteen manager and the dietitian, who may not open a restricted record, serve and mark meals from the ward's meal plan, which shows the patient by initials with the bed, diet and allergies." + Undecided,
        ["POST /api/v1/dietary/orders"] =
            "Writes a diet order for an admission (DietOrderService.CreateAsync) and answers with it, naming a restricted patient by initials to a user who may not open the record (DietOrderService.DtosAsync, HiddenNamesAsync). The dietitian, who may not open a restricted record, orders and changes diets from the orders worklist and the admission picker, which show the patient by initials, bed and diet." + Undecided,
        ["POST /api/v1/dietary/orders/{id:guid}/review"] =
            "Marks a diet order reviewed (DietOrderService.ReviewAsync) and answers with it, naming a restricted patient by initials to a user who may not open the record (DietOrderService.DtosAsync, HiddenNamesAsync). The dietitian, who may not open a restricted record, reviews orders from the worklist of orders that need review, which shows the patient by initials." + Undecided,
        ["POST /api/v1/dietary/orders/{id:guid}/stop"] =
            "Stops or withdraws a diet order and cancels the meals not yet served (DietOrderService.StopAsync), and answers with the order, naming a restricted patient by initials to a user who may not open the record (DietOrderService.DtosAsync, HiddenNamesAsync). The dietitian, who may not open a restricted record, stops orders from the orders worklist, which shows the patient by initials." + Undecided,

        // Doctor fees
        ["POST /api/v1/doctor-fees/rules/"] =
            "Saves a doctor's share rule (DoctorFeeService.SaveRuleAsync). It meets bills only in ShareRuleApprovals.ImpactAsync, which totals recent bill lines by doctor, service and payer for the approver, never by patient.",
        ["PUT /api/v1/doctor-fees/rules/{id:guid}"] =
            "Changes a doctor's share rule (DoctorFeeService.SaveRuleAsync). It meets bills only in ShareRuleApprovals.ImpactAsync, which totals recent bill lines by doctor, service and payer for the approver, never by patient.",
        ["GET /api/v1/doctor-fees/payouts/{id:guid}"] =
            "Shows a doctor's payout (DoctorFeeEndpoints.GetPayout): the doctor, the period, the amounts and how many fee accruals it pays, counted by PayoutId. It never shows whose bills they were.",
        ["POST /api/v1/doctor-fees/payouts"] =
            "Makes a doctor's payout for a period from their fee accruals, chosen by practitioner and date (DoctorFeeService.CreatePayoutAsync), and answers with its id. Each accrual carries its bill's patient id, which is neither shown nor changed.",
        ["POST /api/v1/doctor-fees/payouts/{id:guid}/pay"] =
            "Marks a doctor's payout paid, with the accruals it pays, found by PayoutId (DoctorFeeService.PayPayoutAsync). The accruals' patient ids are neither shown nor changed.",
        ["DELETE /api/v1/doctor-fees/payouts/{id:guid}"] =
            "Discards a doctor's payout and frees its accruals, found by PayoutId (DoctorFeeService.DiscardPayoutAsync). The accruals' patient ids are neither shown nor changed.",
        ["GET /api/v1/doctor-fees/accruals"] =
            "Lists doctors' fee accruals for the accounts (DoctorFeeEndpoints.ListAccruals): the bill's number, the service, the payer type and the doctor's share, never the patient (AccrualDto). The practitionerId it is filtered by is the doctor.",
        ["GET /api/v1/doctor-fees/payouts"] =
            "Lists doctors' payouts (DoctorFeeEndpoints.ListPayouts): the doctor, the period, the amounts and the deductions, never a patient (PayoutDto). The practitionerId it is filtered by is the doctor.",
        ["GET /api/v1/doctor-fees/statements"] =
            "A doctor's statement for a period (DoctorFeeEndpoints.Statement): the totals, and the accruals and payouts as their lists show them, never a patient (DoctorStatement, AccrualDto, PayoutDto).",

        // Downtime
        ["POST /api/v1/downtime/number-blocks/{id:guid}/void"] =
            "Voids an unused number of a downtime block and answers 204 (DowntimeNumberService.VoidAsync). It changes the block, not a patient's record: a number already entered is refused, naming only the number.",
        ["POST /api/v1/downtime/number-blocks/{id:guid}/return"] =
            "Returns a downtime block from its counter, voiding the numbers not entered (DowntimeNumberService.ReturnAsync), and answers with the block's register, which shows a restricted patient as initials to a user who may not open the record (DowntimeNumberService.GetAsync, HiddenNamesAsync). Nothing of a patient's record is changed.",

        // EMR
        ["POST /api/v1/emr/handovers/"] =
            "A doctor hands their patients, or one patient, to another doctor until a time (DoctorHandovers.RecordAsync). The handover names the patient only by id (DoctorHandoverDto.PatientId) and opens nothing of the record.",
        ["POST /api/v1/emr/handovers/{id:guid}/end"] =
            "Ends a handover between two doctors, and only one of them may end it (DoctorHandovers.EndAsync). It names the patient only by id (DoctorHandoverDto.PatientId) and opens nothing of the record.",
        ["POST /api/v1/emr/patients/{patientId:guid}/vitals/preview"] =
            "Scores the readings the nurse is typing, before they are saved (VitalSignsAssessor.Assess). It uses only the patient's date of birth, for the age-based ranges (VitalEndpoints.DateOfBirthAsync). Nothing is saved or shown of the record. Saving the readings checks (VitalEndpoints.Record, EnsureCanRecordAsync).",

        // Feedback
        ["GET /api/v1/feedback/complaints/{id:guid}"] =
            "Shows a complaint (ComplaintEndpoints.Get): its text, status, owner and the contact name and number left with it, with the patient's id only; the patient's own record is not read (the page reads their name with the patient's record, which refuses). The quality manager and the CRM executive, who may not break the glass, work every complaint." + Undecided,
        ["POST /api/v1/feedback/complaints/"] =
            "Registers a complaint, for a patient picked in patient search if one is named, and answers with its id (ComplaintService.CreateAsync); the patient is read only to check they exist. The quality manager and the CRM executive, who may not break the glass, pick them there, which shows a restricted patient by initials and UHID." + Undecided,
        ["POST /api/v1/feedback/complaints/{id:guid}/status"] =
            "Moves a complaint through its workflow with a note, answering 204 (ComplaintService.ChangeStatusAsync). It reads and shows nothing of a patient; its notices carry only the complaint's number and area.",
        ["POST /api/v1/feedback/responses"] =
            "Records the feedback a patient gave by phone, for the patient picked, and answers with the response id, the sentiment and a complaint number (FeedbackResponseEndpoints.CaptureByStaff, FeedbackService.SubmitAsync); the patient is read only to check they are active. The quality manager and the CRM executive, who may not break the glass, pick them in patient search, which shows a restricted patient by initials and UHID; opening the response is refused (FeedbackResponseEndpoints.Get)." + Undecided,
        ["PUT /api/v1/feedback/complaints/{id:guid}"] =
            "Reassigns a complaint and changes its priority, department and category, answering 204 (ComplaintService.UpdateAsync). It reads and shows nothing of a patient; the complaint is the quality team's work item.",
        ["GET /api/v1/feedback/analytics"] =
            "Counts and averages of a period's feedback and complaints, by aspect, month and department (FeedbackResponseEndpoints.Analytics, FeedbackAnalytics): no response, comment or patient is shown. The formId and departmentId it is filtered by are a form and a department.",
        ["GET /api/v1/feedback/complaints/"] =
            "Lists complaints by status, priority, source, department or owner (ComplaintEndpoints.List): the number, category, priority, status and dates, with the patient by id only, never the text, a name or the contact left with it (ComplaintListItem). Opening a complaint is left to the hospital (GET /api/v1/feedback/complaints/{id:guid}).",
        ["GET /api/v1/feedback/responses"] =
            "Lists feedback responses, a patient's among the filters (FeedbackResponseEndpoints.List): the form, the ratings, the NPS and sentiment, and whether a comment was left, never the comment or the patient (FeedbackResponseListItem). A response opens with the check (FeedbackResponseEndpoints.Get).",

        // Front office
        ["POST /api/v1/front-office/enquiries"] =
            "Saves an enquiry the desk took (FrontOfficeEndpoints.SaveEnquiry): the name, phone and details it typed, and a patient id it neither reads nor checks. It answers with the enquiry's id; nothing of a record is read or shown.",
        ["PUT /api/v1/front-office/enquiries/{id:guid}"] =
            "Changes an enquiry the desk took (FrontOfficeEndpoints.SaveEnquiry): the name, phone and details it typed, and a patient id it neither reads nor checks. It answers with no content; nothing of a record is read or shown.",
        ["POST /api/v1/front-office/hospital-visits/{id:guid}/repair-done"] =
            "Records what a repair person did and checks them out, by the pass's id (FrontOfficeEndpoints.FinishRepair). A repair pass names no patient, and any other kind of pass is refused. Nothing of a patient is read, shown or changed.",
        ["POST /api/v1/front-office/visitor-passes/{id:guid}/checkout"] =
            "Checks a visitor out by the pass's id (FrontOfficeEndpoints.CloseVisitorPass). Nothing of the patient is read, shown or changed.",
        ["POST /api/v1/front-office/visitor-passes/{id:guid}/revoke"] =
            "Revokes a visitor's pass by its id (FrontOfficeEndpoints.CloseVisitorPass). Nothing of the patient is read, shown or changed.",
        ["POST /api/v1/front-office/visitor-passes"] =
            "Issues a visitor's or attendant's pass to see a patient, a restricted one too (FrontOfficeEndpoints.IssueVisitorPass). It checks only that the patient has no other active attendant pass and answers with the pass's number and validity; the visitor register shows a restricted patient's initials. The front office issues passes and cannot break the glass." + Undecided,

        // Health checkups
        ["GET /api/v1/health-checkups/packages/{id:guid}/eligibility"] =
            "Answers whether a package suits a patient, and which of its tests do not apply, from their gender and age alone (HealthCheckupService.EligibilityAsync). No name and nothing of their record is shown. Booking the package checks (BookAsync, EnsureCanRecordAsync).",

        // IDSP
        ["POST /api/v1/idsp/cases/{id:guid}/discard"] =
            "Takes a case off the IDSP line list with a reason (IdspService.DiscardAsync), as the weekly report to IHIP needs for every patient. The answer withholds a restricted patient's name, UHID, contact details and test result (IdspService.RowsAsync, OpenableAsync).",
        ["POST /api/v1/idsp/cases/{id:guid}/nikshay"] =
            "Records the Ni-kshay ID a tuberculosis case was notified under (IdspService.RecordNikshayAsync): notifying tuberculosis is the law for every patient. The answer withholds a restricted patient's name, UHID, contact details and test result (IdspService.RowsAsync, OpenableAsync).",

        // Inpatient
        ["POST /api/v1/inpatient/admissions/"] =
            "Admits a patient the admission desk picks in the patient search, which shows a restricted patient by initials and UHID (the admit page's PatientPicker; AdmissionService.AdmitAsync), and answers with the new stay. The front office admits and cannot break the glass, so a check would stop it admitting a restricted patient." + Undecided,
        ["POST /api/v1/inpatient/transfer-requests/{id:guid}/accept"] =
            "The receiving ward accepts a transfer from the transfer list, which masks a restricted patient's name and leaves out the reason and the summary (TransferService.ListAsync, WardPrivacy.Name); it moves the patient to the held bed and answers with the same masked row (TransferService.AcceptAsync). Only a decider may accept (CheckDeciderAsync: nursing.in_charge, or the transfer permission with a linked practitioner), and each default decider has a way in, so a check would make the ward break the glass to accept a restricted patient from a list built to mask them." + Undecided,
        ["POST /api/v1/inpatient/transfer-requests/{id:guid}/decline"] =
            "The receiving ward declines a transfer from the transfer list, which masks a restricted patient's name and leaves out the reason and the summary (TransferService.ListAsync, WardPrivacy.Name); it releases the held bed and answers with the same masked row (TransferService.CloseAsync). Only a decider may decline (CheckDeciderAsync), and each default decider has a way in, so a check would make the ward break the glass to turn the patient away." + Undecided,
        ["POST /api/v1/inpatient/transfer-requests/{id:guid}/cancel"] =
            "The sending ward cancels its transfer request from the transfer list, which masks a restricted patient's name and leaves out the reason and the summary (TransferService.ListAsync, WardPrivacy.Name); it releases the held bed and answers with the same masked row (TransferService.CloseAsync, no decider check). Any holder of the transfer permission may cancel, the front office among them, which cannot break the glass." + Undecided,
        ["GET /api/v1/inpatient/census"] =
            "Census and occupancy for a period, the hospital's and each ward's (CensusService.ReportAsync): admissions, discharges, deaths, inpatient days, length of stay and occupancy, counts only (CensusReport). The wardId it is filtered by is a ward.",
        ["GET /api/v1/inpatient/downtime-print"] =
            "A ward's downtime sheet, or every ward's (DowntimePrintService.BuildAsync): a restricted (VIP) patient is named Restricted patient, without the diagnosis, unless the one printing may open restricted records, by its own check (DowntimePatient), as on the bed board; the bed, allergies, medicines and tasks stay, so the patient is still seen to on paper.",

        // Insurance
        ["GET /api/v1/insurance/policies/{id:guid}/policy-number"] =
            "Reveals a policy's full number, audited as a view of the patient's record (PolicyService.RevealAsync) from the policies page (PolicyNumberReveal on each policy row), which opens a patient picked in the patient search (a restricted patient shows there by initials and UHID) and lists their policies without a check (PayerEndpoints.ListPolicies); insurance.policies.manage belongs to Billing, HospitalAdmin and InsuranceDesk, and only the administrator may open a restricted record." + Undecided,
        ["POST /api/v1/insurance/non-payable-items/"] =
            "Asks for a service or category to be added to a payer's non-payable list and answers with the approval waiting (PayerEndpoints.AddNonPayable, NonPayableApprovals.AskAsync). A rule has a payer and a service, never a patient.",
        ["POST /api/v1/insurance/non-payable-items/{id:guid}/remove"] =
            "Asks for an item to be taken off a payer's non-payable list and answers with the approval waiting (PayerEndpoints.RemoveNonPayable, NonPayableApprovals.AskAsync). A rule has a payer and a service, never a patient.",
        ["POST /api/v1/insurance/policies/"] =
            "Records a policy for a patient and answers with it, its number masked (PolicyService.CreateAsync, PayerEndpoints.ToDtosAsync) on the policies page, which opens a patient picked in the patient search (a restricted patient shows there by initials and UHID) and lists their policies without a check (PayerEndpoints.ListPolicies); insurance.policies.manage belongs to Billing, HospitalAdmin and InsuranceDesk, and only the administrator may open a restricted record." + Undecided,
        ["POST /api/v1/insurance/policies/{id:guid}/verify"] =
            "Records that a second person verified the policy with the payer, answering 204 (PolicyService.VerifyAsync) from a row of the policies page, which opens a patient picked in the patient search (a restricted patient shows there by initials and UHID) and lists their policies without a check (PayerEndpoints.ListPolicies); insurance.policies.manage belongs to Billing, HospitalAdmin and InsuranceDesk, and only the administrator may open a restricted record." + Undecided,
        ["PUT /api/v1/insurance/policies/{id:guid}"] =
            "Changes a policy's terms, answering 204 (PolicyService.UpdateAsync) from a row of the policies page, which opens a patient picked in the patient search (a restricted patient shows there by initials and UHID) and lists their policies without a check (PayerEndpoints.ListPolicies); insurance.policies.manage belongs to Billing, HospitalAdmin and InsuranceDesk, and only the administrator may open a restricted record." + Undecided,
        ["GET /api/v1/insurance/policies/"] =
            "Lists a patient's policies, the number masked, with the payer, TPA, member id, holder's name, validity, sum insured and verification notes (PayerEndpoints.ListPolicies, ToDtosAsync), for the policies page, which opens a patient picked in the patient search (a restricted patient shows there by initials and UHID) or found by the number on their card (PayerEndpoints.SearchPolicies), and for the pre-authorisation dialog and the stay's payer panel, whose own endpoints check. The policy readers (PayerDirectory.PolicyReaders) are the front office, the cashiers, billing, the insurance desk and the accountant, and of the roles that hold them only the administrator may open a restricted record: a check would stop the others seeing such a patient's policies at all, and so recording, changing and verifying them from the page, which are left to the hospital too." + Undecided,

        // Lab
        ["POST /api/v1/lab/orders/"] =
            "Registers a walk-in or outside-referral order at the lab counter, for a patient found by the patient search, which shows a restricted patient by initials and UHID (PatientEndpoints.Search), and answers with the order's ids, tube barcodes and tests only (LabOrderService.CreateManualAsync). Front office and the lab technician, who register every walk-in, cannot break the glass; the tubes are then drawn and received from masked lists (SampleEndpoints.PendingCollection)." + Undecided,
        ["POST /api/v1/lab/orders/{id:guid}/collect"] =
            "Records the draw of a patient's tubes, and an HIV test's consent, and answers with their labels: full name, UHID, age and sex, and tests, a restricted patient's too (SampleService.CollectAsync). The phlebotomist (lab technician), who finds a restricted patient on the masked collection list to draw their tubes (SampleEndpoints.PendingCollection), cannot break the glass." + Undecided,
        ["GET /api/v1/lab/orders/{id:guid}/labels"] =
            "Reprints a patient's tube labels as first printed: full name, UHID, age and sex, and tests, a restricted patient's too (SampleService.LabelsAsync), as collecting answers with them. The lab technician who replaces a torn or smudged label cannot break the glass." + Undecided,
        ["POST /api/v1/lab/samples/{id:guid}/reject"] =
            "Rejects a tube on receipt, discarding its values not yet verified and optionally ordering a new tube, and answers with ids and the new barcode only (SampleService.RejectAsync). The receiving desk (lab technician, pathologist) handles every patient's tubes and cannot break the glass; receiving a tube (SampleService.ReceiveAsync) does not check either." + Undecided,
        ["POST /api/v1/lab/samples/{id:guid}/recollect"] =
            "Orders a new tube for a rejected one and answers with ids and the new barcode only (SampleService.RecollectAsync). The receiving desk (lab technician, pathologist) handles every patient's tubes and cannot break the glass; receiving a tube (SampleService.ReceiveAsync) does not check either." + Undecided,
        ["POST /api/v1/lab/unmatched-results/{id:guid}/discard"] =
            "Sets aside an analyser result that went on no test, with a reason (UnmatchedResultService.DiscardAsync). It changes only the lab's unmatched-result entry, never the patient's tube, results or report, and answers with no content.",

        // Mortuary
        ["PUT /api/v1/mortuary/slots"] =
            "Saves the cold-storage slots and answers with each slot and the body in it, by number and the deceased's name, a restricted patient's too (MortuaryService.SaveSlotsAsync, SlotsAsync), as the slot board shows the mortuary; opening, receiving or releasing the body checks (MortuaryEndpoints.OpenAsync). Only the hospital administrator, who may open restricted records, holds mortuary.configure by default." + Undecided,

        // MRD
        ["POST /api/v1/mrd/record-requests"] =
            "Records a request for a patient's paper chart (MedicalRecordService.CreateRequestAsync) and answers with it, naming a restricted patient by initials and leaving out its details (MedicalRecordService.ToDtoAsync, WithheldChartsAsync). The medical records officer, who may not open a restricted record, picks the patient in the patient search, which shows them by initials and UHID." + Undecided,
        ["POST /api/v1/mrd/record-requests/{id:guid}/cancel"] =
            "Cancels a request for a patient's paper chart (MedicalRecordService.CancelRequestAsync) and answers with it as the request list shows it, a restricted patient by initials and without details (MedicalRecordService.ToDtoAsync, WithheldChartsAsync). The medical records officer, who may not open a restricted record, cancels from the request list, which shows the patient so." + Undecided,
        ["POST /api/v1/mrd/record-requests/{id:guid}/return"] =
            "Records the paper chart back in the record room (MedicalRecordService.ReturnAsync) and answers with the request as the request list shows it, a restricted patient by initials and without details (MedicalRecordService.ToDtoAsync, WithheldChartsAsync). The medical records officer, who may not open a restricted record, records the return from the request list, which shows the patient so." + Undecided,

        // OT
        ["POST /api/v1/ot/bookings/"] =
            "Books an operation for a patient found by the patient search, which shows a restricted patient by initials and UHID (PatientEndpoints.Search), with the diagnosis and procedure the booker enters, and answers with the booking's id, number and status only (SurgeryService.CreateAsync): the OT coordinator, who books operations and may not break the glass, picks the patient on the booking form; the surgeon may break it" + Undecided,
        ["POST /api/v1/ot/bookings/{id:guid}/schedule"] =
            "Puts the booking on a theatre's list at a slot, or moves it (SurgeryService.ScheduleAsync), answering 204 or the clash with the clashing bookings' ids and times: the OT coordinator's logistics, a role that may not break the glass; the UI offers it only on the booking's page, whose GET already refuses the coordinator a restricted patient's booking (SurgeryEndpoints.Get)" + Undecided,
        ["POST /api/v1/ot/bookings/{id:guid}/postpone"] =
            "Postpones the booking with a reason and gives back the implants and consumables recorded for it in pre-op (SurgeryService.WithMaterialsGivenBackAsync), answering 204: the OT coordinator's logistics, a role that may not break the glass; the UI offers it only on the booking's page, whose GET already refuses the coordinator a restricted patient's booking (SurgeryEndpoints.Get)" + Undecided,
        ["POST /api/v1/ot/bookings/{id:guid}/cancel"] =
            "Cancels the booking with a reason and gives back the implants and consumables recorded for it in pre-op (SurgeryService.WithMaterialsGivenBackAsync), answering 204: the OT coordinator's logistics, a role that may not break the glass; the UI offers it only on the booking's page, whose GET already refuses the coordinator a restricted patient's booking (SurgeryEndpoints.Get)" + Undecided,
        ["POST /api/v1/ot/bookings/{id:guid}/receive"] =
            "Marks the patient's arrival in pre-op (SurgeryService.ReceiveInPreOpAsync), answering 204: the OT coordinator's logistics at the pre-op desk, a role that may not break the glass; the UI offers it only on the booking's page, whose GET already refuses the coordinator a restricted patient's booking (SurgeryEndpoints.Get)" + Undecided,
        ["GET /api/v1/ot/utilisation"] =
            "Each theatre's use over a period (OtReportingService.UtilisationAsync): cases done, cancelled and postponed, minutes booked and used, first cases on time and turnover, counts only (OtUtilisationReport). The theatreId it is filtered by is a theatre.",

        // Patients
        ["POST /api/v1/patients/"] =
            "Registers a new patient and answers with its id and UHID only (PatientRegistrationService.RegisterAsync, PatientCreated). The records it names are the possible duplicates the desk confirmed against (NotDuplicateOf), which the duplicate check shows with a restricted patient's name as initials (FindDuplicatesAsync, OpenableAsync); an ABHA or Aadhaar number already linked is refused with the holder's UHID only (CheckIdentifierConflictsAsync).",
        ["POST /api/v1/patients/downtime-blocks/{id:guid}/void"] =
            "Voids an unused UHID of a downtime kit and answers 204 (DowntimeUhidService.VoidAsync). It changes the kit, not a patient's record: a UHID already entered for a patient is refused, naming only the UHID.",

        // Pharmacy
        ["POST /api/v1/pharmacy/ndps/counts"] =
            "Counts a store's controlled drugs against the register: reads each drug's last balance in the store (NdpsService.BalancesAsync), never whose entry it was, and answers with drug names and counts.",
        ["GET /api/v1/pharmacy/dashboard"] =
            "The pharmacist's home page (DashboardEndpoints.Dashboard): counts of pending prescriptions, indents and refills, today's sales by payment mode and the stock near expiry, never a patient (PharmacyDashboard). The storeId it is filtered by is a store.",
        ["GET /api/v1/pharmacy/ndps/counts/sheet"] =
            "The narcotic and psychotropic drugs a store holds, which a shift count must cover (NdpsService.SheetAsync): the store and the drugs, never a patient or a balance (NarcoticCountSheet). The storeId is a store.",
        ["GET /api/v1/pharmacy/ndps/daily/export"] =
            "Exports a store's day of narcotic and psychotropic drugs (Form 3H) as the drug inspector is given it, each dispense with the patient's name and UHID in full (NdpsEndpoints.DailyExport), audited as a warning (pharmacy.ndps.daily.exported); on screen the day's account names a restricted patient by the initials (NdpsEndpoints.Daily). pharmacy.registers belongs to the pharmacists and the administrator, and only the administrator may open a restricted record: a check would stop the pharmacists exporting the register at all." + Undecided,
        ["GET /api/v1/pharmacy/registers/controlled/export"] =
            "Exports the controlled-drug register (Schedule H1/X and NDPS) as the drug inspector is given it, every patient's name, UHID and address in full, by design (RegisterEndpoints.ExportControlled; PharmacyRestrictedNameTests), audited as a warning (pharmacy.register.exported); on screen the register names a restricted patient by the initials (PharmacyPrivacy). pharmacy.registers belongs to the pharmacists and the administrator, and only the administrator may open a restricted record: a check would stop the pharmacists exporting the register at all." + Undecided,
        ["GET /api/v1/pharmacy/registers/schedule-h/export"] =
            "Exports the Schedule H register (Rule 65) as the drug inspector is given it, every patient's name and address in full, by design (RegisterEndpoints.ExportScheduleH), audited as a warning (pharmacy.register.exported); on screen the register names a restricted patient by the initials (PharmacyPrivacy). pharmacy.registers belongs to the pharmacists and the administrator, and only the administrator may open a restricted record: a check would stop the pharmacists exporting the register at all." + Undecided,

        // Physiotherapy
        ["POST /api/v1/physio/referrals"] =
            "Refers a patient found by the patient search, which shows a restricted patient by initials and UHID (PatientEndpoints.Search), to physiotherapy with the reason the referrer enters, and answers with the referral's id only (PhysioService.CreateReferralAsync): the physiotherapist, who registers walk-ins and outside referrals and may not break the glass, picks the patient in the new-referral dialog; a doctor may break it" + Undecided,
        ["PUT /api/v1/physio/sessions/{id:guid}"] =
            "Moves a booked session to another time (PhysioService.RescheduleAsync), answering 204: the physiotherapist's worklist offers it on a row that shows a restricted patient as Restricted patient (PhysioEndpoints.Worklist, WithheldChartsAsync), and physio.treatment.manage belongs to physiotherapists alone, who may not break the glass" + Undecided,
        ["POST /api/v1/physio/sessions/{id:guid}/attend"] =
            "Records the session as given, with its modalities, note, pain scores and minutes (PhysioService.AttendAsync), answering 204: the physiotherapist's worklist offers it on a row that shows a restricted patient as Restricted patient (PhysioEndpoints.Worklist, WithheldChartsAsync), and physio.treatment.manage belongs to physiotherapists alone, who may not break the glass; the worklist's dialog opens even when the plan it reads is refused" + Undecided,
        ["POST /api/v1/physio/sessions/{id:guid}/close"] =
            "Closes a session as missed or cancelled, with a reason (PhysioService.CloseSessionAsync), answering 204: the physiotherapist's worklist offers it on a row that shows a restricted patient as Restricted patient (PhysioEndpoints.Worklist, WithheldChartsAsync), and physio.treatment.manage belongs to physiotherapists alone, who may not break the glass" + Undecided,
        ["POST /api/v1/physio/sessions/{id:guid}/charges/retry"] =
            "Posts the session's charges to billing again (PhysioService.RetryChargesAsync) and answers only with the charge's status and billing's message, nothing of the record. It meets the patient's record only on the way to the charges it posts.",

        // Privacy
        ["GET /api/v1/privacy/breaches/{id:guid}"] =
            "Shows a breach and how many patients it lists, how many were sent the notice and how many cannot be reached (BreachService.ToDetailAsync counts BreachAffectedPatient rows). No patient is named.",
        ["GET /api/v1/privacy/breaches/{id:guid}/report"] =
            "The breach's report to the Data Protection Board (BreachService.ReportAsync): the hospital's details, the breach's, and the counts of BreachService.ToDetailAsync. No patient is named.",
        ["POST /api/v1/privacy/breaches/{id:guid}/affected"] =
            "Puts patients on the breach's notification list by UHID or id (BreachService.AddAffectedAsync), as the DPDP Act requires for everyone affected. It answers with how many were added or already listed, and which typed UHIDs or ids matched no one; nothing of a record is shown.",
        ["POST /api/v1/privacy/breaches/{id:guid}/affected/remove"] =
            "Asks the Data Protection Officer to take patients off the notification list (BreachService.RemoveAffectedAsync). A restricted patient is named by initials only (RestrictedPatientsAsync, PatientNames.Restricted), and nothing changes until the officer approves.",
        ["POST /api/v1/privacy/breaches/{id:guid}/close"] =
            "Asks for the breach to be closed (BreachService.CloseAsync), with how many patients are listed and how many were not sent the notice. No patient is named.",
        ["POST /api/v1/privacy/breaches/{id:guid}/notify"] =
            "Sends each listed patient the breach notice on their own phone or e-mail, as the DPDP Act requires for every one (BreachService.NotifyAsync). It answers with counts only; the user sees nothing of the record.",
        ["POST /api/v1/privacy/consent-managers/{id:guid}/simulate"] =
            "On a training or demonstration server only, makes the event the built-in consent-manager simulator would send for the UHID typed and hands it to the real webhook path (ConsentManagerService.SimulateAsync; refused elsewhere with privacy.cm_simulator). It answers with the outcome and the artefact's id.",
        ["POST /api/v1/privacy/requests"] =
            "Logs a patient's request under the DPDP Act at the desk (DataRequestService.CreateAsync) and answers with its id, number and due date. The request is read and worked only by those who may open the record (RequestEndpoints.Get, ForThoseWhoMayOpen); its register shows a restricted patient's initials (DataRequestService.ListAsync).",

        // Quality
        ["GET /api/v1/quality/incidents/{id:guid}"] =
            "Answers with the incident as its reporter wrote it, naming the patient by id only (IncidentService, IncidentDetail.PatientId): IncidentService reads nothing of the patient's record, and the quality team reviews every patient's incidents.",
        ["POST /api/v1/quality/incidents/"] =
            "Any staff member reports an incident, naming the patient by id when one was involved, and gets back the incident's number only (IncidentService, IncidentReceipt): nothing of the patient's record is read or shown.",
        ["PUT /api/v1/quality/incidents/{id:guid}"] =
            "Re-grades an incident after review, the patient's id among its fields (IncidentService): the incident names its patient by id only, and IncidentService reads nothing of the patient's record.",
        ["POST /api/v1/quality/incidents/{id:guid}/assign"] =
            "Names who investigates an incident (IncidentService): the incident names its patient by id only, and IncidentService reads nothing of the patient's record.",
        ["POST /api/v1/quality/incidents/{id:guid}/transition"] =
            "Moves an incident through its review (IncidentService): the incident names its patient by id only, and IncidentService reads nothing of the patient's record.",
        ["PUT /api/v1/quality/incidents/{id:guid}/investigation/"] =
            "Saves an incident's root-cause analysis (IncidentService): the incident names its patient by id only, and IncidentService reads nothing of the patient's record.",
        ["POST /api/v1/quality/incidents/{id:guid}/investigation/complete"] =
            "Completes an incident's root-cause analysis (IncidentService): the incident names its patient by id only, and IncidentService reads nothing of the patient's record.",
        ["POST /api/v1/quality/incidents/{id:guid}/investigation/reopen"] =
            "Reopens an incident's root-cause analysis (IncidentService): the incident names its patient by id only, and IncidentService reads nothing of the patient's record.",
        ["POST /api/v1/quality/capas/"] =
            "Plans a corrective action and answers with it (CapaService.CreateAsync): no corrective action carries a patient, and its incident is read only for whether it is open and whether the user was involved in it (IncidentService.InvolvedActor), never for its patient.",
        ["PUT /api/v1/quality/capas/{id:guid}"] =
            "Edits a corrective action (CapaService): no corrective action carries a patient, and its incident is met only to tell whether the user was involved in it (IncidentService.InvolvedActor), never for its patient.",
        ["POST /api/v1/quality/capas/{id:guid}/cancel"] =
            "Cancels a corrective action (CapaService): no corrective action carries a patient, and its incident is met only to tell whether the user was involved in it (IncidentService.InvolvedActor), never for its patient.",
        ["POST /api/v1/quality/capas/{id:guid}/verify"] =
            "Records whether a corrective action worked (CapaService): no corrective action carries a patient, and its incident is met only to tell whether the user was involved in it (IncidentService.InvolvedActor), never for its patient.",
        ["POST /api/v1/quality/audits/{id:guid}/findings/{findingId:guid}/capa"] =
            "Raises a corrective action from an internal audit's finding and answers with the audit (AuditService.RaiseCapaAsync, CapaService.CreateAsync): neither carries a patient, and the action is on no incident.",
        ["POST /api/v1/quality/indicators/{id:guid}/compute"] =
            "Computes an indicator's value for a period and answers with the numerator, denominator and value only (IndicatorComputation.ComputeAsync, ComputedIndicator).",
        ["GET /api/v1/quality/indicators/{id:guid}/drilldown"] =
            "Lists the records behind a computed indicator by UHID, never by name, and shows a restricted (VIP) patient's UHID as Restricted record by its own check (ComputedIndicatorEndpoints.Drilldown, Patient.IsVip).",
        ["POST /api/v1/quality/hai/devices"] =
            "Records a central line, urinary catheter or ventilation put in for an in-patient, for device days, and answers with the register's row by UHID, never the name, a restricted (VIP) patient's UHID as Restricted record by its own check (HaiService.InsertDeviceAsync, UhidsAsync). HaiService keeps the nurses' device register apart from the case, the clinical record, which checks (HaiService.GetCaseAsync).",
        ["POST /api/v1/quality/hai/devices/{id:guid}/remove"] =
            "Records a device taken out and answers with the register's row as recording it does, a restricted (VIP) patient's UHID as Restricted record (HaiService.RemoveDeviceAsync, UhidsAsync); the case, the clinical record, checks (HaiService.GetCaseAsync).",
        ["GET /api/v1/quality/capas/"] =
            "Lists corrective actions, an incident's among the filters (CapaEndpoints.List): the number, the action, the owner, the due date and the status, with the incident's number, read for that alone (WithIncidentNumbersAsync, CapaListItem). No corrective action carries a patient.",
        ["GET /api/v1/quality/hai/devices"] =
            "Lists the device register for device days, an admission's among the filters (HaiService.ListDevicesAsync): each row by UHID, never the name, a restricted (VIP) patient's UHID as Restricted record by its own check (UhidsAsync), with the device and when it went in and came out (DeviceEpisodeDto). HaiService keeps the nurses' device register apart from the case, the clinical record, which checks (HaiService.GetCaseAsync).",
        ["GET /api/v1/quality/incidents/"] =
            "Lists incidents by status, type, severity, department or dates (IncidentEndpoints.List): the number, type, severity, status, place and department, never the patient (IncidentListItem). An incident names its patient by id only.",
        ["GET /api/v1/quality/mvpi/"] =
            "Lists the device adverse-event reports to the Materiovigilance Programme, an incident's among the filters (MvpiService.ListAsync): the patient by the initials the reporting form carries and the UHID, the device, whether it was serious and the outcome, never the name (MvpiReportListItem). A report opens with the check (MvpiAccess.OpenAsync).",

        // Queue
        ["POST /api/v1/queue/call-next"] =
            "Calls the department's next waiting token (VisitService.CallNextAsync) and answers with the token: ids, label, status and room, never a name. The waiting-area display shows initials only. The front office runs the queue for every patient and cannot break the glass." + Undecided,
        ["POST /api/v1/queue/{id:guid}/call"] =
            "Calls a patient's token to a room (VisitService.CallAsync) and answers with the token: ids, label, status and room, never a name. The waiting-area display shows initials only. The front office runs the queue for every patient and cannot break the glass." + Undecided,
        ["POST /api/v1/queue/{id:guid}/skip"] =
            "Skips a patient's token (VisitService.SkipAsync) and answers with the token: ids, label, status and room, never a name. The front office runs the queue for every patient and cannot break the glass." + Undecided,
        ["POST /api/v1/queue/{id:guid}/requeue"] =
            "Puts a skipped token back in the queue (VisitService.RequeueAsync) and answers with the token: ids, label, status and room, never a name. The front office runs the queue for every patient and cannot break the glass." + Undecided,
        ["POST /api/v1/queue/{id:guid}/start"] =
            "Starts a patient's token and with it the consultation: the visit moves to in progress, unless the out-patient steps hold it (VisitService.StartAsync). It answers with the token, never a name. The front office runs the queue for every patient and cannot break the glass." + Undecided,
        ["POST /api/v1/queue/{id:guid}/complete"] =
            "Finishes a patient's token and closes an out-patient visit once nothing is outstanding (VisitService.FinishAsync). It answers with the token, never a name. The front office runs the queue for every patient and cannot break the glass." + Undecided,

        // RPM
        ["POST /api/v1/rpm/alerts/{id:guid}/acknowledge"] =
            "Marks an alert seen, with an optional note, answering 204 (RpmAlertEndpoints.ChangeAsync): the care team works the alert queue, which shows a restricted patient as Restricted patient with the UHID, severity and status kept so the work is still done (RpmAlertEndpoints.List, WorkListPrivacy.Mask); rpm.alerts.manage belongs to Doctor and Nurse, who must break the glass to open the chart." + Undecided,
        ["POST /api/v1/rpm/alerts/{id:guid}/resolve"] =
            "Resolves an alert, with what was done, answering 204 (RpmAlertEndpoints.ChangeAsync): the care team works the alert queue, which shows a restricted patient as Restricted patient with the UHID, severity and status kept so the work is still done (RpmAlertEndpoints.List, WorkListPrivacy.Mask); rpm.alerts.manage belongs to Doctor and Nurse, who must break the glass to open the chart." + Undecided,
        ["POST /api/v1/rpm/devices/{id:guid}/deactivate"] =
            "Retires a device and answers 204 (RpmEnrollmentService.DeactivateDeviceAsync): it changes the device's own record (RpmDevice) and shows nothing of the patient it was given to. It meets the patient's record only on the way.",
        ["POST /api/v1/rpm/devices/{id:guid}/rotate-key"] =
            "Issues a device a new API key and answers with the key only (RpmEnrollmentService.RotateKeyAsync, DeviceKeyIssued): it changes the device's own record (RpmDevice) and shows nothing of the patient it was given to. It meets the patient's record only on the way.",
        ["POST /api/v1/rpm/enrollments"] =
            "Enrols a patient the clinician picks in the patient search (a restricted patient shows there by initials and UHID) and answers with the enrolment's id only (RpmEnrollmentService.EnrollAsync); a patient already enrolled is refused without the name ('whoever enrols may not open a restricted patient's record'), and the monitoring lists show a restricted patient as Restricted patient (WorkListPrivacy); rpm.manage belongs to Doctor, HospitalAdmin and Nurse. VirtualCareWorkListPrivacyTests has a doctor enrol a restricted patient without breaking the glass." + Undecided,
        ["POST /api/v1/rpm/enrollments/{id:guid}/readings"] =
            "Enters a reading by a person (a nurse on a follow-up call) and answers with the counts of readings accepted and alerts raised (RpmIngestionService.IngestAsync, IngestResult): the alert it raises reaches the care team by the patient's UHID only, with no reading (WorkListPrivacy, RpmAlertNotices); rpm.manage belongs to Doctor, HospitalAdmin and Nurse. A device's own upload (POST /api/v1/rpm/ingest) proves itself by its key and has no user. VirtualCareWorkListPrivacyTests has a nurse enter a restricted patient's reading without breaking the glass, and counts the alert it raises." + Undecided,
        ["GET /api/v1/rpm/devices/"] =
            "Lists the monitoring devices, an enrolment's among the filters (RpmDeviceEndpoints.List): the serial number, type, model, when it was last seen and whether its key was issued, with the enrolment and the patient by id only (RpmDeviceDto).",

        // Scheduling
        ["POST /api/v1/scheduling/appointments/"] =
            "Books an appointment for any patient (AppointmentEndpoints.Book). The front desk books and manages a restricted patient's bookings by the module's rule (FO-3, docs/modules/scheduling.md); the booking comes back masked as the lists show it, a restricted patient by initials and without its reason or notes (AppointmentEndpoints.ToDetailResultAsync, AppointmentPrivacy). Opening the booking checks (AppointmentEndpoints.Get).",
        ["POST /api/v1/scheduling/appointments/{id:guid}/reschedule"] =
            "Moves a booking (AppointmentBookingService.RescheduleAsync). The front desk books and manages a restricted patient's bookings by the module's rule (FO-3, docs/modules/scheduling.md); the booking comes back masked as the lists show it, a restricted patient by initials and without its reason or notes (AppointmentEndpoints.ToDetailResultAsync, AppointmentPrivacy). Opening the booking checks (AppointmentEndpoints.Get).",
        ["POST /api/v1/scheduling/appointments/{id:guid}/cancel"] =
            "Cancels a booking (AppointmentBookingService.CancelAsync). The front desk books and manages a restricted patient's bookings by the module's rule (FO-3, docs/modules/scheduling.md); the booking comes back masked as the lists show it, a restricted patient by initials and without its reason or notes (AppointmentEndpoints.ToDetailResultAsync, AppointmentPrivacy). Opening the booking checks (AppointmentEndpoints.Get).",
        ["POST /api/v1/scheduling/appointments/{id:guid}/confirm"] =
            "Confirms a booking (AppointmentBookingService.ConfirmAsync). The front desk books and manages a restricted patient's bookings by the module's rule (FO-3, docs/modules/scheduling.md); the booking comes back masked as the lists show it, a restricted patient by initials and without its reason or notes (AppointmentEndpoints.ToDetailResultAsync, AppointmentPrivacy). Opening the booking checks (AppointmentEndpoints.Get).",
        ["POST /api/v1/scheduling/appointments/{id:guid}/no-show"] =
            "Marks a booking a no-show (AppointmentBookingService.MarkNoShowAsync). The front desk books and manages a restricted patient's bookings by the module's rule (FO-3, docs/modules/scheduling.md); the booking comes back masked as the lists show it, a restricted patient by initials and without its reason or notes (AppointmentEndpoints.ToDetailResultAsync, AppointmentPrivacy). Opening the booking checks (AppointmentEndpoints.Get).",
        ["POST /api/v1/scheduling/appointments/{id:guid}/check-in"] =
            "Checks a booking in, which opens the visit and its token (AppointmentBookingService.CheckInAsync). The front desk books and manages a restricted patient's bookings by the module's rule (FO-3, docs/modules/scheduling.md); it answers with ids, the visit's number and the token's label, never a name.",
        ["POST /api/v1/scheduling/waitlist/"] =
            "Puts any patient on a doctor's waitlist (WaitlistEndpoints.Add). The front desk books and manages a restricted patient's bookings by the module's rule (FO-3, docs/modules/scheduling.md); the request comes back masked as the waitlist shows it, a restricted patient by initials and without its notes (AppointmentPrivacy.Mask).",
        ["POST /api/v1/scheduling/waitlist/{id:guid}/book"] =
            "Books a waitlist request's patient into a slot (WaitlistEndpoints.Book). The front desk books and manages a restricted patient's bookings by the module's rule (FO-3, docs/modules/scheduling.md); the booking comes back masked as the lists show it, a restricted patient by initials and without its reason or notes (AppointmentEndpoints.ToDetailResultAsync, AppointmentPrivacy).",
        ["POST /api/v1/scheduling/waitlist/{id:guid}/cancel"] =
            "Cancels a waitlist request by its id (WaitlistService.CancelAsync) and answers with no content: nothing of the record is shown.",
        ["POST /api/v1/scheduling/schedules"] =
            "Adds a doctor's weekly sessions (ScheduleService.CreateAsync) and answers with their ids. It meets patients only on the way to telling those whose bookings no session covers, by message on their own phones (StrandedPatientNotifier.RefreshAsync).",
        ["PUT /api/v1/scheduling/schedules/{id:guid}"] =
            "Changes a doctor's weekly session (ScheduleService.UpdateAsync) and answers with the bookings it leaves without a session, a restricted patient by initials (StrandedPatientNotifier.ForUserAsync, FO-3). Their patients are told by message on their own phones.",
        ["DELETE /api/v1/scheduling/schedules/{id:guid}"] =
            "Deletes a doctor's weekly session (ScheduleService.DeleteAsync) and answers with the bookings it leaves without a session, a restricted patient by initials (StrandedPatientNotifier.ForUserAsync, FO-3). Their patients are told by message on their own phones.",
        ["POST /api/v1/scheduling/exceptions"] =
            "Saves a doctor's leave or block (ScheduleService.SaveExceptionAsync) and answers with the bookings it strands, a restricted patient by initials (StrandedPatientNotifier.ForUserAsync, FO-3). Their patients are told by message on their own phones.",
        ["PUT /api/v1/scheduling/exceptions/{id:guid}"] =
            "Changes a doctor's leave or block (ScheduleService.SaveExceptionAsync) and answers with the bookings it strands, a restricted patient by initials (StrandedPatientNotifier.ForUserAsync, FO-3). Their patients are told by message on their own phones.",
        ["DELETE /api/v1/scheduling/exceptions/{id:guid}"] =
            "Withdraws a doctor's leave or block (ScheduleService.DeleteExceptionAsync) and answers with the bookings still left without the doctor, a restricted patient by initials (StrandedPatientNotifier.ForUserAsync, FO-3).",
        ["POST /api/v1/scheduling/exceptions/{id:guid}/notify-patients"] =
            "Tells by message, on their own phones, the patients a leave or block strands whom no message reached yet (StrandedPatientNotifier.NotifyAsync), and answers with the list, a restricted patient by initials (AppointmentPrivacy, FO-3).",
        ["POST /api/v1/scheduling/schedules/{id:guid}/notify-patients"] =
            "Tells by message, on their own phones, the patients of the bookings a change to the weekly session left without a session (StrandedPatientNotifier.NotifyForSessionAsync), and answers with the list, a restricted patient by initials (AppointmentPrivacy, FO-3).",
        ["POST /api/v1/scheduling/practitioners/{practitionerId:guid}/extra-sessions/notify-patients"] =
            "Tells by message, on their own phones, the patients of the bookings the doctor's extra sessions gave and no session covers now (StrandedPatientNotifier.NotifyForExtraSessionsAsync), and answers with the list, a restricted patient by initials (AppointmentPrivacy, FO-3).",
        ["GET /api/v1/scheduling/appointments/summary"] =
            "The front office's day board (AppointmentEndpoints.Summary): appointments counted by status and channel, and each doctor's load against capacity, never a patient (AppointmentDaySummary). The departmentId it is filtered by is a department.",
        ["GET /api/v1/scheduling/slots"] =
            "A doctor's or a department's slots between two dates (AvailabilityEndpoints.Slots, AvailabilityService.ComputeAsync): each slot's time, capacity and number booked, never a patient (SlotDto). The practitionerId and departmentId are a doctor and a department.",

        // SMART apps
        ["POST /api/v1/smart/clients/{id:guid}/suspend"] =
            "Suspends a SMART app and revokes every token it holds, by the app's id (SmartAuthorization.RevokeAllAsync). Among them are tokens launched for a patient. Nothing of a patient is read or shown.",

        // Telehealth
        ["POST /api/v1/telehealth/sessions"] =
            "Schedules a video consultation for a patient the front desk finds by the patient search (a restricted patient shows there by initials and UHID) and answers with the join link only (TelehealthSessionService.CreateAsync, TelehealthLinkIssued); telehealth.sessions.manage belongs to Doctor, FrontOffice and Nurse, and the front desk may not open a restricted record." + Undecided,
        ["POST /api/v1/telehealth/sessions/{id:guid}/cancel"] =
            "Calls off a booked consultation (TelehealthSessionService.CancelAsync) from the consultation list, which shows a restricted patient as Restricted patient (TelehealthEndpoints.List, WithheldChartsAsync); answers 204 without the details to one who may not open the chart (DetailResultAsync), as the front desk, which may not open a restricted record, does it. VirtualCareWorkListPrivacyTests has the front desk call off a restricted patient's consultation." + Undecided,
        ["POST /api/v1/telehealth/sessions/{id:guid}/end"] =
            "Ends a call in progress with the quality notes (TelehealthSessionService.EndAsync), answering 204 without the details to one who may not open the chart (DetailResultAsync): a doctor whose break-the-glass ran out mid-call ends it, as it stays possible while video consultations are off. VirtualCareWorkListPrivacyTests has it answered 204 after the grant ran out." + Undecided,
        ["POST /api/v1/telehealth/sessions/{id:guid}/resend-link"] =
            "Sends the patient a new join link and answers with the link only (TelehealthSessionService.ResendLinkAsync, TelehealthLinkIssued) from the consultation list, which shows a restricted patient as Restricted patient (TelehealthEndpoints.List, WithheldChartsAsync); the front desk, which may not open a restricted record, does it." + Undecided,

        // Visits
        ["POST /api/v1/visits/"] =
            "Checks a patient in, with a queue token, and answers with the visit (VisitService.CreateAsync, VisitDetail): its number, department, doctor and token, whether it is a free follow-up of the patient's last visit to that doctor, and what the desk entered; never the patient's name or chart. The front office, which checks in every patient and cannot break the glass, checks a restricted patient in right after registering them, from the registration screen; the patient's own page refuses it (PatientEndpoints.Get)." + Undecided,
        ["POST /api/v1/visits/{id:guid}/cancel"] =
            "Cancels a visit at once while the doctor has not started it, and otherwise asks a second person to approve, in a request that names a restricted patient by initials (VisitService.AskCancelAsync, RestrictedPatientsAsync); it answers 204 or the request. The front office, which cannot break the glass, cancels from the visit list, which shows a restricted patient by initials (VisitEndpoints.List, OpenableAsync)." + Undecided,
        ["POST /api/v1/visits/{id:guid}/complete"] =
            "Completes a visit (VisitService.CompleteAsync), answering 204, or refusing with each step of its journey still outstanding, such as the lab or the pharmacy, and what it waits for (OutpatientJourneyService.Refusal). The front office, which cannot break the glass, completes visits from the visit list, which shows a restricted patient by initials (VisitEndpoints.List, OpenableAsync)." + Undecided,
    };

    /// <summary>Approvals whose change addresses a patient's record and need not check that the approver may open it, each with why.</summary>
    private static readonly Dictionary<string, string> ApprovalsNeedNoCheck = new(StringComparer.Ordinal)
    {
        ["bloodbank.reaction_lower"] =
            "Lowers a transfusion reaction's severity or imputability (ReactionClassificationService.LowerApprovedAsync), as classifying it does without the check (PUT /api/v1/blood-bank/reactions/{id:guid}/classification, left to the hospital). The request shows the unit, who reported the reaction, its severity and type and the officer's reason, never the patient, and the blood bank medical officer approves from it." + Undecided,
        ["canteen.sale_cancel"] =
            "Cancels a canteen bill, puts its stock back and pays the money back (CanteenService.CancelApprovedAsync), as asking does (POST /api/v1/canteen/sales/{id:guid}/cancel): the bill carries the name the counter typed and the patient's id only as an id. Nothing of the patient's record is read or shown.",
        ["engagement.campaign_schedule"] =
            "Schedules a campaign (CampaignService.ScheduleApprovedAsync) and reads its audience only to count it (ReadyAsync), as asking does (POST /api/v1/crm/campaigns/{id:guid}/schedule). No patient is named or changed.",
        ["patients.visit_cancel"] =
            "Cancels a visit the doctor has started (VisitService.CancelApprovedAsync), asked from POST /api/v1/visits/{id:guid}/cancel, which is left to the hospital: the front office, which cannot break the glass, cancels from the visit list, which shows a restricted patient by initials, and the request names them by initials too (AskCancelAsync, RestrictedPatientsAsync). A front-office supervisor or the treating doctor approves." + Undecided,
        ["privacy.breach_affected_remove"] =
            "Takes patients off a breach's notification list (BreachService.RemoveAffectedApprovedAsync), as asking does (POST /api/v1/privacy/breaches/{id:guid}/affected/remove): the Data Protection Officer decides for every patient the breach reached, the request names a restricted one by initials, and nothing of a record is read but the UHID, for the audit.",
        ["quality.sentinel_close"] =
            "Closes a sentinel event's incident (IncidentService.CloseApprovedAsync), as moving it through its review does (POST /api/v1/quality/incidents/{id:guid}/transition): the incident names its patient by id only, and IncidentService reads nothing of the patient's record.",
        ["quality.sentinel_downgrade"] =
            "Lowers a sentinel event's incident (IncidentService.DowngradeApprovedAsync), as re-grading it does (PUT /api/v1/quality/incidents/{id:guid}): the incident names its patient by id only, and IncidentService reads nothing of the patient's record.",
    };
}
