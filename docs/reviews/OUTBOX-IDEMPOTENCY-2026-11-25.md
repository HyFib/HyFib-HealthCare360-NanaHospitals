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
| `SmsDeliveryHandler`, `WhatsAppDeliveryHandler`, `EmailDeliveryHandler` | `notify.sms`, `notify.whatsapp`, `notify.email` | **Fixed** (was the same message sent twice) | The log is marked "sending" before the provider is called, and the mark and the outcome each commit at once on a connection of their own, whatever the token says. A log found already sent is skipped; one found marked but not ended is reported failed and never sent again (`8b8f2d1f`, `NotificationDeliveryHandler`) |
| `WhatsAppReplyConfirmationHandler`, `ScheduledReportEmailHandler` | `whatsapp.reply_confirmation`, `analytics.report.email` | **Fixed** (was a second STOP confirmation, and a second copy of the report) | The send is recorded in `platform.outbox_sends` before the provider is called, and its outcome after, each committed at once. One that went is skipped; one begun and never ended is not sent again (`00cd01dc`, `OutboxSendOnce`) |
| In-app alerts: `IdspAlertOutboxHandler`, `StewardshipAlertOutboxHandler`, `DiagnosticsStaffAlertOutboxHandler`, `DiagnosticsUserAlertOutboxHandler`, `NdpsAlertOutboxHandler`, `ColdChainAlertOutboxHandler`, `CssdAlertOutboxHandler`, `SupportAlertOutboxHandler`, `EInvoiceReminderHandler`, `DischargeApprovalWithdrawnNoticeHandler` | the module alerts | **Fixed** (was the same alert twice) | Each alert row carries the outbox message's id and the number of the write in its handler. Unique (UserId, SourceMessageId, SourceSequence), and a run skips the users it already alerted (`1a464d47`, `NotificationService.NotifyUsersAsync`) |
| `DischargeApprovalRecheckHandler` | `billing.discharge_approval_recheck` | No duplicate | Re-reads the stay's dues and withdraws the approval only if it still stands. (Not in the first version of this table.) |
| `TaskChangedHandler` | task refetch signal | No harm | A signal only. (Not in the first version of this table.) |

Every `IOutboxHandler` in the code is now in this table. The fixes are tested against a real database (`NotificationSendOnceTests`, `OutboxSendOnceTests`, `InAppAlertOnceTests`, `OutboxIdleBoundTests`), and all of those tests passed on 9 December 2026.

## Still open (low harm)

Pull request 450 fixed what this section listed in PR 8: patient messages, in-app alerts and the idle transaction.

- **Fixed: patient messages** (`8b8f2d1f`, `00cd01dc`). An SMS, WhatsApp message or e-mail is sent at most once. The cost
  is the other way round: a send that stopped half way (the server died while the provider was being called) is not
  tried again, because it may have gone. It is marked failed with a message saying so, and staff send it again by hand
  if it did not arrive. A send the provider refused, or that failed before the call, is still retried.
- **Fixed: in-app alerts** (`1a464d47`). A message delivered again alerts no one twice. This holds for a handler that
  writes the same alerts in the same order on each run, which the alert handlers do. An alert made outside the outbox
  (a request's own) is made each time, as before.
- **Fixed: lost lock while sending** (`33b88624`). The outbox sets `idle_in_transaction_session_timeout` to 2 minutes
  (four times the 30-second handler limit) on each message's transaction, whatever the database's own setting. The
  database can no longer end it while a handler is still within its limit, and a hung server cannot hold the message's
  lock for ever.
- **Still open: a handler that ignores its cancellation.** The handler limit is cooperative. A handler stuck for more
  than 2 minutes in a call that does not stop when asked loses its transaction, and the message can then be taken by
  another server. The patient messages, the STOP confirmations and the report e-mails are still sent once, because their
  "sending" record is committed outside that transaction, and the in-app alerts by their unique key. The e-invoice, Tally
  and ABDM handlers rely on the checks named in the table.
- **Still open: `outbox_sends` is never cleaned.** One small row is kept for each WhatsApp STOP confirmation and scheduled
  report e-mail, for ever. It cannot cause a duplicate. Delete old rows when the table's size starts to matter.
