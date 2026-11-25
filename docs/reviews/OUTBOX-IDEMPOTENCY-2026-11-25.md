# Outbox handler idempotency: 25 November 2026

This answers the gap review's P2 item "outbox delivery is at least once, and handler idempotency is unverified"
(`GAP-REVIEW-2026-11-21.md`). Every outbox handler was read for what a second run of the same message does.

## How the dispatcher delivers

The code is in `Platform/Messaging/Outbox.cs` and `Platform/Messaging/OutboxStore.cs`.

- **Claiming a message.** A message is taken under `SELECT … FOR UPDATE SKIP LOCKED` in a transaction of its own, with a
  savepoint before its handler runs. Two servers never handle the same message at once while that transaction lives.
- **Marking it delivered.** The message is marked delivered after the handler returns, in the same transaction. What a
  handler writes on the shared `HospitalDbContext` commits with that mark. What it writes in a scope or context of its own
  (e-invoice, Tally, ABDM linking, every in-app notification) commits at once, outside it.
- **When a message runs again:**
  - the process dies before the commit;
  - the commit fails, which turns a success into a retry;
  - the handler throws;
  - the 30-second handler timeout passes (it is cooperative);
  - the server stops with the stop token mid-handler.

  An external call made before any of these is made again on the retry.

## The handlers

| Handler | Message type | Second run | What prevents a duplicate |
|---|---|---|---|
| `LabOrderOutboxHandler` | `lab.analyser.order` | No duplicate | Unique (SourceMessageId, InstrumentCode); same transaction |
| `EInvoiceGenerateHandler` | `billing.einvoice.generate` | No duplicate IRN | "Has an IRN" check; IRP duplicate 2150 fetched and recorded; unique (Source, SourceId) |
| `AppointmentPrepaymentOutboxHandler` | `billing.appointment.prepayment` | No money moved twice | Advance found by gateway payment id (unique index); refund is balance less refunds staged |
| `LatePurchaseOutboxHandler`, `LateEntryOutboxHandler` | `billing.tally.late-*` | No duplicate | Day already queued is skipped |
| `TallyDayBookHandler` | `billing.tally.post` | No duplicate voucher | Per-voucher tracking; Tally `REMOTEID` alters rather than adds |
| `TallyCheckHandler` | `billing.tally.check` | No duplicate | Reads and re-computes only |
| `AbdmAutoLinkHandler` | `abdm.link_record` | No duplicate link | Linked or pending records left out under the patient's lock |
| `StrandedNoticeHandler` | `scheduling.stranded-notice` | No duplicate | `UPDATE … WHERE notification_log_ids IS NULL`; child messages atomic |
| `DiagnosticsRealtimeOutboxHandler`, `PharmacyQueueChangedHandler` | realtime refetch signals | No harm | A signal only |
| `AbdmTransferOutboxHandler` | `abdm.transfer` | **Fixed** (was a re-push of the patient's records to the HIU, and a second notice to the gateway) | The transfer is taken for sending, and its outcome recorded, each committed on a connection of its own. One found taken but not ended is reported failed and never sent again (`AbdmDataFlowService.TransferAsync`) |
| `SmsDeliveryHandler`, `WhatsAppDeliveryHandler`, `EmailDeliveryHandler`, `WhatsAppReplyConfirmationHandler`, `ScheduledReportEmailHandler` | `notify.*`, `whatsapp.reply_confirmation`, `analytics.report.email` | The same SMS, WhatsApp message or e-mail may arrive twice (low harm) | None at the provider. E-mails carry a stable Message-ID |
| In-app alerts: `IdspAlertOutboxHandler`, `StewardshipAlertOutboxHandler`, `DiagnosticsStaffAlertOutboxHandler`, `DiagnosticsUserAlertOutboxHandler`, `NdpsAlertOutboxHandler`, `ColdChainAlertOutboxHandler`, `CssdAlertOutboxHandler`, `SupportAlertOutboxHandler`, `EInvoiceReminderHandler` | the module alerts | The same in-app alert may appear twice (low harm) | None: `UserNotification` rows commit on a context of their own |

## Still open (low harm, not fixed in PR 8)

- **Patient messages.** Before calling the provider, commit a "sending" mark on `NotificationLog` (or
  `ReportDeliveryRecipient`) in its own committed update, and skip a run that finds one. That chooses at most once for an
  SMS. Also do not pass the cancellable token to the save after a successful send (`Notifications.cs`), so a timeout right
  after the send does not send it again.
- **In-app alerts.** Add a nullable `SourceMessageId` to `UserNotification` with a unique (UserId, SourceMessageId), and
  pass the message's id, so a second run inserts nothing.
- **Lost lock while sending.** If the database drops the outbox transaction's connection while a handler is still
  sending, another server could take the message. Whether this can happen depends on the database's
  `idle_in_transaction_session_timeout`; it is not set in code.
