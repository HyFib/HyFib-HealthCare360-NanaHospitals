# Integrations

Adapters between HC360 and external systems: SMS, WhatsApp, e-mail, payment gateway, card/UPI POS, Tally Prime,
PACS (DICOMweb), the DICOM modality worklist server, laboratory analysers (HL7 v2 / ASTM), barcode label printers and
the WHO ICD-API. It also holds the server's PDF renderer, which drives headless Microsoft Edge.

| | |
|---|---|
| Project | `src/server/HyFib.HealthCare360.Integrations` (module key `integrations`, registered by `IntegrationsModule`) |
| Schema | `integrations`: `simulator_messages`, `simulator_transactions`, `whatsapp_inbound_messages`, `whatsapp_web_sends`, `whatsapp_web_status`, `whatsapp_web_commands` and `whatsapp_web_acknowledgements` (the WhatsApp Web provider, [whatsapp-web.md](whatsapp-web.md)), `lab_order_downloads`, `lab_gateway_nodes` (each server's analyser and modality worklist server status, with several servers) (the integration log itself is the platform's `integration_logs`) |
| Requirements | SRS §5: INT-SMS, INT-WA, INT-PG, INT-POS, INT-TALLY, INT-PACS, INT-LAB, INT-BAR, INT-ICD; SEC-10 (PHI in logs) |
| Tests | `tests/HyFib.HealthCare360.Integrations.Tests`: about 800 tests covering signatures, templates, every provider against a fake HTTP handler, the routers other modules resolve (payment, POS, PACS, ICD), webhook parsers, WhatsApp STOP/START handling, Tally XML, DICOM JSON, QIDO-RS, WADO-RS and STOW-RS against a fake PACS (with the DICOM rewriting of objects sent), the modality worklist server answering fo-dicom's own client on a local port, worklist matching and settings, the HL7/MLLP and ASTM E1381/E1394 sessions over an in-memory socket (host queries, order download, contention, size limits), the lab agent relay over an in-memory WebSocket, PHI masking, labels, validators and DI wiring. `tests/HyFib.HealthCare360.LabAgent.Tests` runs the lab agent against the server's relay end to end (Windows). `tests/HyFib.HealthCare360.IntegrationTests` (`LabAnalyserTests`, `LabConnectionTests`, `ModalityWorklistStatusTests`) covers the connection rules, facility scoping, the relay endpoint, the order queue's claims and the status each server shares against PostgreSQL, and `CardiologyPacsTests` sends an echo's DICOM files through the whole server to the PACS simulator |

## How it fits together

* **Platform contracts, one router each.** Other modules depend only on the contracts in
  `Platform/Integrations/IntegrationAbstractions.cs` (`ISmsSender`, `IWhatsAppSender`, `IEmailSender`,
  `IPaymentGateway`, `IPosTerminal`, `IAttendanceTerminalClient`, `IAccountingExporter`, `IPacsClient`, `IIcdLookup`,
  `ILabelPrinterService`, `IAadhaarAuthenticator`).
  Integrations registers a **router** for each of them. On every call the router reads the facility's settings and
  delegates to the configured provider. Switching provider, or turning an integration off, takes effect within a
  minute (the settings cache) and needs no restart. In the other direction, the listeners here call contracts that
  Diagnostics implements: `IInstrumentResultSink` for analyser results and `IModalityWorklistSource` for the modality
  worklist.
* **Registration order.** The routers are registered with plain `Add*`. The platform adds its "not configured"
  fallbacks later with `TryAdd*`, so when this module is loaded the routers win. Without it, the fallbacks apply.
* **Simulator for every channel.** Setting `"provider": "simulator"` makes the integration work end to end with no
  credentials. SMS, WhatsApp, e-mail and Tally write to `integrations.simulator_messages`. Payment orders and links
  are captured immediately and POS sales are approved after a few seconds, all stored in
  `integrations.simulator_transactions`, with the punches HR makes on a training attendance terminal. Administrators browse these under
  `/api/v1/admin/integrations/simulator/*`. Payment links point to the reserved host `pay.simulator.invalid`. The
  others have their own: PACS answers searches and stores from a stateless training archive; ICD lookup answers from
  a short built-in list of common codes (`SimulatorIcdCatalogue`), with no internet; barcode labels
  (`integrations.labels`) are written as usual but kept in `simulator_messages` (channel `Labels`) instead of being
  printed, and the staff app shows each label in the print dialog; a laboratory analyser whose connection is
  `Simulator` is the training analyser, whose results are entered on screen (see *Training analyser* below).
* **Simulators only on a training or test server.** A simulator answers "sent", "paid", "approved" or "authenticated"
  with nothing sent, no money moving and nobody checked, and keeps what it was given (sign-in codes too) in an inbox
  administrators read. So only a server set up with demonstration data (`HealthCare360:SeedDemoData`,
  `PlatformOptions.AllowsSimulators`) uses them, and such a server starts only on a database made for training or
  testing (`TrainingDatabase`). On a hospital's live server, `PUT /api/v1/admin/settings/{key}` refuses
  an `integrations.*` value whose `provider` is `simulator` (400), and Lab setup refuses a `Simulator` connection (422
  `lab.training_server`). A simulator chosen before (on the server when it was a training server, or written to the
  database) is not used either: `IntegrationSettingsReader` reads the integration as not usable, with the reason, so
  every router refuses it as it does a disabled integration; labels go to the workstations' printers, and the
  training analyser takes no results. `TrainingSimulators` (Platform) holds the rule.
* **Integration log.** Every external call, inbound webhook and analyser message writes one row through the platform
  `IIntegrationLogger`, via the `IntegrationTrace` helper (Platform, so a module calling an outside service of its own
  logs it the same way: Interop's ABDM gateway client). Rows record integration, provider, operation,
  direction, success, duration, reference and summaries. Adapters build their own summaries: masked recipient,
  template name, counts and status codes. They never log message bodies, patient names or credentials, nor the
  provider's answer: SMS gateways echo the recipient and the text, so their row's response is the HTTP status and the
  provider's message id only (`HTTP 200 id=…`), and a generic gateway's unexpected answer is described, not quoted. The
  platform logger then masks phone numbers, e-mails and secrets (`"apiKey"`, `"authkey"`, `"token"`, `"access_token"`,
  `"password"`, `"authorization"`, `"…secret"` and the like in JSON) as a second line of defence. Raw analyser messages are logged
  only after `LabPhiMasking` has removed names, dates of birth, addresses and phones, and has cut identifiers to their
  last four characters.
* **Facility of a log row.** The dashboard's health and the log list count a row for the signed-in facility when it
  carries that facility or none, so a row without one counts for every facility. Each row therefore takes the facility
  the call was made for, in this order: `IntegrationLogEntry.FacilityId` (or `IntegrationTrace.LogAsync(…, facilityId)`),
  then the facility of the innermost `IntegrationLogScope.ForFacility` around the call, then the signed-in user's.
  Background work has no signed-in user, so the routers open a scope for the facility whose settings they use: SMS,
  WhatsApp and e-mail for the message's facility (outbox sends), payments for the facility named (webhooks, gateway
  reconciliation, re-checks), POS for the sale's facility (the background re-check), Tally for the facility posted for, PACS for the facility named (`PacsLinkJob`), and
  attendance terminals for the terminal's facility. The modality worklist uses the modality's facility, analyser
  messages the analyser's facility in Lab setup, and HR's push and pull rows the terminal's facility. Rows still
  without a facility count for every facility: refused worklist associations, inbound webhooks, the lab agent relay
  and analysers whose facility the LIS cannot give.
* **Transport.** Each HTTP provider is a typed `HttpClient` behind the standard resilience handler. Cloud APIs use a
  15 s attempt timeout and a 20 s total; Tally uses 20 s for both, because the day book posts from an outbox message
  that has 30 s in all (see [Tally Prime](#tally-prime-int-tally)). A connection that does not open within 5 s, TLS
  included, fails at once (`IntegrationHttp.ConnectTimeout`): on an internet link that drops packets an SMS fails in 5 s
  rather than after its whole attempt. Unsafe methods (POST) are **never retried** at the HTTP
  layer, because a lost response may mean the SMS was already sent or the order already created. The outbox retries
  whole messages instead. Responses are capped at 4 MB. Endpoints must be absolute http(s) URLs without embedded
  credentials, and https is required for every internet provider.
* **No answer, or a refusal.** A send that got no answer (a timeout, a connection that could not be made or broke, an
  open circuit) returns a failed `SendResult` with `ProviderUnreachable` set (`IntegrationErrors.Failed`); SMTP sets it for
  a connection failure or a timeout. A refusal, such as an unapproved template, is an answer and does not set it. The
  notification handlers then throw `ProviderUnreachableException`, and the outbox counts the failure towards the
  provider's cool-down: after 3 in a row its messages wait 30 s, doubling to 5 min, without being tried, while every other
  provider carries on. The outbox handlers name their provider (`IOutboxHandler.Provider`): `sms`, `whatsapp` (template
  messages and STOP/START confirmations), `email` (notifications and scheduled reports), `abdm` (linking and transfers).
* **Refused for good, or not now.** `SendResult.Rejected` (`Permanent`) is a refusal that trying again cannot change,
  such as a number not on WhatsApp: the message fails at once (`ProviderRejectedException`). `SendResult.Later`
  (`RetryAfter`) asks for the message to come back later (`ProviderRetryLaterException`). Waiting is not failing: the
  message comes back when asked with its tries as they were (so its back-off does not grow) and the reason noted, and
  a message that waited many times still has every try for a real failure. With `PausesProvider` the wait is the
  provider's own (WhatsApp Web's pace and daily cap): the outbox tries none of that provider's messages until then,
  without counting it towards a cool-down, and the message keeps its place in the queue. The hold is kept in memory on
  the server running the background jobs, so after a restart the first message asks again. Without `PausesProvider`
  only that message waits. A wait that would end after the message expires ends it at once (*Expired* if it was never
  tried, else *Failed*), and its notification log shows *Failed*; while it waits, the log stays *Queued*. See
  [WhatsApp Web](whatsapp-web.md#sending).
* **Outbox lanes.** Every handler here is on the internet lane, except `LabOrderOutboxHandler`, which only adds the
  order to the analysers' queue in the database: an analyser's order never waits behind SMS and WhatsApp, and is not held
  after a restore. See [ARCHITECTURE.md](../architecture/ARCHITECTURE.md) (Internet outage).

## What other modules resolve

Each abstraction below is **always registered** by `IntegrationsModule` and stays **inactive until an administrator
configures it**. "Not configured" behaves like the platform's own fallback: a failed result, a decline or an empty
answer, never a crash. Consumers that check `GetService<…>() is null` to detect "not configured" never take that
branch while this module is loaded. They get the behaviour in the last column instead.

| Abstraction (Platform) | Consumers | Implementation | Until configured / on failure |
|---|---|---|---|
| `IPaymentGateway` | Billing payment links and portal bill payment, Scheduling portal prepayment, Billing webhooks, Billing gateway reconciliation (settlements, refund status, disputes) | `PaymentGatewayRouter` → Razorpay / Cashfree / simulator; new payments to the facility's gateway, everything else to the gateway that holds it | `CreateOrderAsync` and `CreatePaymentLinkAsync` throw `IntegrationException` (an `InvalidOperationException`) with the reason. Billing turns it into `billing.gateway_unavailable`; Scheduling switches to pay-at-hospital. `GetStatusAsync` returns `Pending` with the reason. `VerifySignature` returns false. `GetSettlementsAsync` returns a report marked unavailable with the reason; `GetRefundStatusAsync` returns `Pending` with the reason. Settlements and refund status are read even while online payments are switched off, so earlier payments are still reconciled. The signature convention is HMAC-SHA256 over `"{orderId}\|{paymentId}"` with the key secret; see below. |
| `IPosTerminal` | Billing card/UPI sales | `PosTerminalRouter` → Pine Labs / simulator | A **declined** result with the reason ("Card/UPI POS is not configured…"). Each declined attempt gets a unique `declined-…` transaction id, and `Provider` reports the provider that handled the call (`none`, `pinelabs` or `simulator`), because Billing stores sales under a unique (provider, transaction id) index. |
| `IAccountingExporter` | Billing Tally day book (outbox), its read-back check and the day-book file download | `AccountingExporterRouter` → Tally Prime / simulator | `GetConnectionAsync` says Not configured (no settings, or posting switched off) or Invalid (settings that cannot be used). `PushVouchersAsync` then returns a result with `NotConfigured` set and every voucher not sent, and Billing marks the day Not configured instead of retrying; Invalid settings fail the day until corrected. `ReadBackAsync` returns an unsuccessful result with the reason. `PingAsync` returns false. `BuildImportFile` always works (Tally XML) and throws only for a voucher Tally would reject. |
| `IPacsClient` | Diagnostics radiology: linking studies with PACS (by hand and by `PacsLinkJob`), the study's series and images, and viewer links. Diagnostics cardiology: sending a study's DICOM device files (`StoreAsync`) and its viewer link | `PacsClientRouter` → DICOMweb / simulator | `FindStudiesAsync`, `FindSeriesAsync`, `FindInstancesAsync` and `RetrieveImageAsync` throw **`HttpRequestException`** with a staff-facing reason: not configured, disabled, unreachable, an HTTP error, a UID that is not a DICOM UID, or an answer that is not a JPEG or PNG image within the size limit. Diagnostics reports it as `pacs.unreachable`. `StoreAsync` throws only when PACS is not configured or disabled, or the study has no valid UID or patient ID (`pacs.unavailable`); a file the PACS refuses or cannot be reached for gets its own `PacsStoreOutcome`. `StoreDestinationAsync` names where objects go now (the provider and the STOW-RS root, or `simulator`), so a caller can tell an outcome from another PACS; it throws like `StoreAsync`. Every call names the facility whose settings apply (null: the signed-in facility), because background linking has none. `BuildViewerUrl` returns null without a viewer template (`pacs.viewer_not_configured`). |
| `IModalityWorklistSource` (implemented by Diagnostics, scoped) | Consumed by the modality worklist server here, and by Diagnostics' own `/api/v1/radiology/worklist/mwl` | `ModalityWorklistSource` in Diagnostics, resolved in a new scope for every C-FIND | The server is off until `integrations.mwl.enabled` is set and modalities are listed. Without a registered source, every query is answered "unable to process" and logged. |
| `IInstrumentResultSink` (implemented by Diagnostics, scoped) | Consumed by the lab analyser gateway here | `LabMessageProcessor` resolves it in a new scope per message, and `ReceiveAsync` for results in another scope per sample, so a sample that fails part way leaves nothing in the change tracker for the next sample's save (the sink also clears its context when a sample fails): `ReceiveAsync` for results, `GetOrderForSampleAsync` for ASTM host queries | The gateway is off until `integrations.lab.enabled` is set and instruments are listed. Without a registered sink, results are refused (HL7 `AE`, ASTM NAK) and logged. |
| `IIcdLookup` | Clinical online ICD search (`/api/v1/mrd/icd-codes/online`) | `IcdLookupRouter` → WHO ICD-API | Returns an empty list until configured. ICD-API failures throw `HttpRequestException`, which Clinical reports as `icd.online_failed`. |
| `ISmsSender`, `IWhatsAppSender`, `IEmailSender` | Platform `notify.sms`, `notify.whatsapp` and `notify.email` outbox handlers; the WhatsApp STOP/START confirmation (`IWhatsAppSender.SendTextAsync`) | `SmsRouter`, `WhatsAppRouter`, `EmailRouter` | `SendResult.Fail("… is not configured. Set it up in Administration → Integrations.")`, the same as the platform's `UnconfiguredChannelSender`. |
| `IPdfRenderer` | Document endpoints of Diagnostics, Clinical, Billing and Analytics (`…/pdf`, MIS export as PDF), and the notification document sources that attach reports to e-mails and WhatsApp messages | `EdgePdfRenderer` (singleton) → headless Microsoft Edge, else Google Chrome | Without a browser, `Status` says why and `RenderAsync` throws `PdfRenderException` with a message for staff. Document endpoints answer 503 `pdf.unavailable`, and the administrator dashboard shows the `pdf.unavailable` warning. Without this module, the platform's `UnavailablePdfRenderer` does the same. |
| `IIntegrationHealthSource` | Platform System health (SRS DED-17): the Integrations card and the `integrations.failing` warning | `IntegrationHealthSource` → the integrations dashboard's rows (`IntegrationStatusService`), without the last error, which stays on the dashboard behind `admin.integrations.manage` | Without this module, the platform's `NoIntegrationHealthSource` reports no integrations. System health warns, once for all, while an integration that is switched on is `failing` (its latest call failed); `degraded`, off and not set up raise nothing there. |
| `IAttendanceTerminalClient` | HR: reading attendance terminals that cannot push (`BiometricPullJob`, Read now, set the clock, the people enrolled, training punches) | `AttendanceTerminalRouter` → ZKTeco (TCP 4370) / simulator | `ReadAsync` and `UsersAsync` return an unsuccessful read with the reason ("Biometric attendance is not configured…", "…is disabled"); `SetClockAsync` and `PunchOnTrainingTerminalAsync` return the reason. `ReadingAsync` tells HR the provider, or why there is none. Terminals that push (ADMS on `/iclock/*`, the JSON punch API) do not use it: HR receives those itself. |

## Configuration

Configuration uses the generic settings API (`/api/v1/admin/settings/...`), facility first and then global:

* `integrations.<name>` holds the non-secret JSON.
* `integrations.<name>.secret` holds the credentials, stored encrypted by the settings service.

Every key ending in `.secret` (`integrations.*.secret`, `ai.*.secret`) is encrypted whatever the caller asks for:
`ISettingsService.SetAsync` and `PUT /api/v1/admin/settings/{key}` ignore a request to store one in clear text
(`"secret": false`). The settings list never shows the value of such a key, even a row saved in clear text before
this rule; saving it again encrypts it.

Secrets are read only from the `.secret` keys. They are never returned by any Integrations endpoint and never logged.
Settings that are malformed or cannot be decrypted produce a staff-facing problem message ("… settings are not valid",
"… credentials could not be read"). The failure affects only that call, never the host.

Background work (the notification outbox) has no signed-in facility, so it uses the **global** rows. Anonymous
webhooks accept `?facility=<id>` to select whose credentials verify them.

| Key | Non-secret settings (defaults) | Secret settings |
|---|---|---|
| `integrations.sms` | `enabled`, `provider` (`msg91` \| `twilio` \| `generic` \| `simulator`), `senderId`, `dltEntityId`, `msg91 { baseUrl, templateIds{dlt→msg91}, textVariable, shortUrl }`, `twilio { baseUrl, accountSid, from, messagingServiceSid, statusCallbackUrl }`, `generic { url, method, contentType, bodyTemplate, headers, apiKeyHeader, apiKeyPrefix, messageIdPath, successContains }`, `webhookAllowedIps[]` | `msg91AuthKey`, `twilioAuthToken`, `genericApiKey`, `webhookToken` |
| `integrations.whatsapp` | `enabled`, `provider` (`meta` \| `simulator`), `graphBaseUrl`, `apiVersion` (`v21.0`), `phoneNumberId`, `businessAccountId`, `languageCodes { "en": "en_US" }`, `parameters` (`text` \| `positional` \| `named`; `text`: how the templates are registered, see [Template parameters](#template-parameters)), `maxDocumentMegabytes` (20), `testTemplateName` (`hello_world`), `testTemplateLanguage` | `accessToken`, `appSecret`, `verifyToken` |
| `integrations.email` | `enabled`, `provider` (`smtp` \| `simulator`), `host`, `port` (587), `useStartTls` (true), `fromAddress`, `fromName`, `userName`, `timeoutSeconds` (20), `maxAttachmentMegabytes` (15) | `userName`, `password` |
| `integrations.payment` | `enabled`, `provider` (`razorpay` \| `cashfree` \| `simulator`: the gateway new payments go through), `baseUrl`, `keyId` (Razorpay), `cashfreeBaseUrl` (`https://api.cashfree.com/pg`; `https://sandbox.cashfree.com/pg` for its test mode), `cashfreeClientId`, `paymentLinkCallbackUrl` (`https://<portal address>/portal/payment-return`), `notifyByRazorpay` (false; Razorpay's and Cashfree's own SMS/e-mail), `paymentLinkExpiryHours` (72), `simulatorSettlementDays` (1; 0 to 7) | `keySecret`, `webhookSecret`, `simulatorSecret`; Cashfree's `clientSecret` in its own row, `integrations.payment.cashfree.secret`, so replacing one gateway's credentials never wipes the other's |
| `integrations.pos` | `enabled`, `provider` (`pinelabs` \| `simulator`), `baseUrl`, `uploadPath`, `statusPath`, `cancelPath`, `merchantId`, `userId`, `autoCancelMinutes` (5, at most 30), `terminals[] { id, name, imei, storePosCode }`, `paymentModes { all, card, upi }`, `pendingResponseCodes` ([1001]), `simulatorApproveAfterSeconds` (8), `simulatorLoseUploadAnswer` (false) | `securityToken` |
| `integrations.tally` | `enabled`, `provider` (`tally` \| `simulator`), `url` (`http://localhost:9000`), `companyName`, `ledgerMap { hc360 → tally }`, `costCategory`, `batchSize` (50) | none (Tally's XML port has no authentication) |
| `integrations.pacs` | `enabled`, `provider` (`dicomweb` \| `simulator`), `qidoUrl` (the DICOMweb root), `wadoUrl` (WADO-RS root when it differs; empty means `qidoUrl`), `stowUrl` (STOW-RS root when it differs; empty means `qidoUrl`), `authType` (`none` \| `basic` \| `bearer`), `userName`, `viewerUrlTemplate` (`{studyUid}`, `{accession}`), `limit` (50, at most 500 studies per search), `timeZone` (`Asia/Kolkata`, for study times sent without an offset) | `password`, `bearerToken` |
| `integrations.mwl` (global) | `enabled`, `bindAddress` (`0.0.0.0`), `port` (11112), `aeTitle` (`HC360MWL`), `characterSet` (`ISO_IR 100`; `ISO_IR 192` or empty), `maxAssociations` (10, 1–64), `idleTimeoutSeconds` (60, 10–3600), `daysBack` (3, 0–30), `daysAhead` (1, 0–30), `maxResults` (500, 1–1000), `modalities[] { aeTitle, name, allowedIps[], facility, modalities[], enabled }` | none |
| `integrations.biometric` | `enabled`, `provider` (`zkteco` \| `simulator`), `timeoutSeconds` (30; 5 to 300, for connecting and reading a terminal) | `commKey` (the terminals' COMM Key, 0 to 999999; empty when they have none) |
| `integrations.aadhaar` | `enabled`, `provider` (`uidai` \| `simulator`), `authUrl` (the ASA's https template with `{ac}`, `{uid0}`, `{uid1}`, `{asalk}`), `auaCode`, `subAuaCode` (the AUA code again when the hospital is the AUA), `environment` (`P` \| `PP` \| `S`), `fingerData` (`FMR,FIR` \| `FMR` \| `FIR`), `fingerCount` (1; 1 or 2), `captureTimeoutSeconds` (15; 5 to 60), `registeredDeviceTid` (`registered`), `timeoutSeconds` (20; 5 to 60), `uidaiCertificate` (PEM; when set, answers must carry UIDAI's signature) | `licenceKey` (AUA), `asaLicenceKey`, `signingCertificate` (the AUA's .pfx, base64), `signingCertificatePassword` |
| `integrations.labels` | `provider` (`printers`, the default: each workstation's printers \| `simulator`) | none |
| `integrations.icd` | `enabled`, `provider` (`who` \| `simulator` \| `disabled`), `tokenUrl`, `apiBaseUrl`, `icd11Release` (`2025-01`), `icd10Release` (`2019`), `language` (`en`), `cacheHours` (24) | `clientId`, `clientSecret` |
| `integrations.lab` (global) | `enabled`, `bindAddress` (`0.0.0.0`), `maxMessageKilobytes` (1024), `idleTimeoutSeconds` (300), `maxConnectionsPerInstrument` (4), `timeZone` | none |
| `integrations.lab.instruments` (global) | array of `{ code, name, protocol (Hl7v2 \| Astm), transport (Tcp \| Serial \| Simulator), port, enabled, allowedIps[], encoding (latin1 \| utf-8), sampleIdFields[], hostQuery, astmDialect (ASTM: none \| YumizenC150 \| YumizenH500) }` | none |

## Channels

### SMS (INT-SMS)

* **MSG91 (Flow API)**: `POST {baseUrl}/api/v5/flow` with the `authkey` header. The body is `template_id`, `short_url`
  and `recipients[{ mobiles, … variables }]`. DLT requires the approved template, so every message must carry its
  DLT template id. HC360 sends text it has already rendered, so the provider recovers the Flow variables by matching
  that text against the `NotificationTemplate` bodies registered under the same DLT id (`{{name}}` becomes MSG91
  `##name##`). If no template matches, `msg91.textVariable` can carry the whole text as one variable. When that is
  empty too, the send fails with a clear message instead of reaching the wrong template.
* **Twilio**: `POST /2010-04-01/Accounts/{sid}/Messages.json` with basic auth. `statusCallbackUrl` is attached when
  configured.
* **Generic HTTP**: any gateway, configured with `url` and `bodyTemplate` placeholders (`{{to}}`, `{{toDigits}}`,
  `{{to10}}`, `{{text}}`, `{{dltTemplateId}}`, `{{dltEntityId}}`, `{{senderId}}`, `{{reference}}`, `{{apiKey}}`).
  Values are URL- or JSON-encoded to match the target. Only the URL *template* is logged.
* **Delivery receipts** update the platform notification log by `ProviderMessageId` (indexed). Delivered sets
  `Delivered` and `DeliveredAt` and clears the error. Failed sets `Failed` with the provider's reason.
  * MSG91 and generic callbacks must present `?token=<webhookToken>`, compared in constant time, and pass the optional
    IP allow-list.
  * Twilio callbacks must carry a valid `X-Twilio-Signature` (HMAC-SHA1 over the called URL plus the sorted form
    fields).
  * Anything unverified gets 401 and changes nothing.

### WhatsApp (INT-WA)

* **Providers.** `meta` (the Meta WhatsApp Cloud API, the supported way), `simulator` (training), and `whatsapp-web`,
  which drives the hospital's own WhatsApp Business app linked as a device, with no API. Automating WhatsApp Web
  breaches WhatsApp's terms of service and the number can be banned for it: it is described, with its risks, limits
  and the administrator's acknowledgement it needs, in [whatsapp-web.md](whatsapp-web.md) (SRS 2.3.B, WAW-01 to
  WAW-10). The rest of this section is about the Cloud API.
* Meta Cloud API template messages go to `POST /{version}/{phoneNumberId}/messages`. Parameters are sanitised
  (newlines, tabs and long runs of spaces are rejected by Meta) and the language is mapped through `languageCodes`. The
  body parameters are the whole text, or the HC360 template's placeholders, as `parameters` says
  ([Template parameters](#template-parameters)).
* Documents (reports, bills) are uploaded to `/media` first, then sent by media id. Only PDF, JPEG, PNG, text,
  DOCX and XLSX are accepted, within `maxDocumentMegabytes`, and file names are sanitised.
* **Template document headers.** A free-form document reaches the person only within 24 hours of their last message,
  so a report goes out in a template instead. When a template carries a `HeaderDocument` (the notification names a
  document, and the HC360 template is marked `whatsAppDocumentHeader`), the file is uploaded first and sent as the
  template's `header` component (`type: "document"`, media id and file name), followed by the `body` parameters. The
  template must be approved in WhatsApp Manager with a document header, because Meta refuses a header the template
  does not have, and a template that has one without it. So a message that carries no document is not sent with a
  header template: its log is marked Skipped with the reason, and it is not retried. The log records the file's
  size, never its content.
* **Documents only to a verified number.** A report's PDF, a prescription, a bill and a discharge summary go to a
  patient's mobile number only once the number is verified on the record (`VerifiedNumbers`, ASVS V6.6.1: a code at the
  desk, a number change with a code, or the patient's date of birth or UHID in the portal). To any other number the
  message goes without its document: the report-ready and prescription messages as text, the discharge as
  `discharge_completed` instead of `discharge_summary`, and a paid bill not at all (`bill_shared` can't go without its
  PDF), the receipt going on WhatsApp instead. A hospital that ticked "Document header" on `lab_report_ready` or
  `prescription_shared` sees those messages Skipped for an unverified number, as when report PDFs are switched off. The
  e-mail is not affected: it is the patient's own address, and a report still goes to it with its PDF.
* Webhook `GET` answers `hub.challenge` only when `hub.verify_token` matches (constant time) and the challenge is a
  plain token.
* Webhook `POST` requires `X-Hub-Signature-256`, an HMAC-SHA256 of the **raw** body with the app secret. Statuses
  update the notification log. Patient messages are stored idempotently in `whatsapp_inbound_messages`, and exact
  `STOP` or `START` style keywords are classified as opt-out or opt-in. Bodies are capped at 256 KB.
* Free-form **text** messages (`IWhatsAppSender.SendTextAsync`, `type: "text"`, 1–4096 characters, no link preview)
  are accepted by Meta only within 24 hours of the person's last message, so they are used only for replies. The
  simulator records them like templates. Only the masked recipient and the text length are logged.

#### Template parameters

`integrations.whatsapp` `parameters` (Administration › Integrations › WhatsApp, "Template parameters") says how the
hospital registered its templates in WhatsApp Manager, and so what a template message's body carries
(`WhatsAppTemplateParameters`). It applies to every template message sent with those settings, so register every
template in use the new way before changing it.

| `parameters` | The body carries | Register each template as |
|---|---|---|
| `text` (the default, as before) | The whole rendered text, as the one parameter | The single variable `{{1}}`. Meta no longer approves a template that is only a variable, or that starts or ends with one, and may re-categorise such a generic template as Marketing (dearer, and only for numbers that opted in) |
| `positional` | The value of each placeholder of the HC360 template's body, in the order they occur, as `{{1}}`, `{{2}}`, …; a placeholder used twice is two parameters | HC360's text with each placeholder replaced by its number, counting from 1 |
| `named` (recommended for new registrations) | Each placeholder once, in the order it first occurs, as a named parameter (`parameter_name`): the placeholder in lower case with underscores between words, a dot as an underscore (`{{billNumber}}` is `{{bill_number}}`) | A template with named parameters: HC360's text with each placeholder renamed so |

The payment receipt's WhatsApp template (`bill_receipt`), whose HC360 text is `Dear {{name}}, we have received your
payment of Rs.{{amount}} for {{billNumber}} (receipt {{receiptNumber}}). Thank you.`, is registered:

* with `text`: `{{1}}`;
* with `positional`: `Dear {{1}}, we have received your payment of Rs.{{2}} for {{3}} (receipt {{4}}). Thank you.`;
* with `named`: `Dear {{name}}, we have received your payment of Rs.{{amount}} for {{bill_number}} (receipt
  {{receipt_number}}). Thank you.`

With `positional` or `named` the patient reads the text registered with Meta, filled with HC360's values: the wording
of the HC360 WhatsApp template is not sent. A registration may word it differently (Meta refuses a template that starts
or ends with a parameter, as `{{name}} has been admitted to …` does) as long as it has every placeholder: with `named`
by name, in any order; with `positional` each time it is used, in HC360's order. Register a template again when the
placeholders of its HC360 version change, and, with `positional`, when their order does. Each language's template
follows its own HC360 version, whose word order may differ; with `named` the order does not matter.

The delivery handler renders the message once (`NotificationTemplateRenderer.RenderMessageAsync`, which `RenderAsync`
also uses) and passes both the whole text (`BodyParameters`) and the template body's placeholders with the values it
filled them with (`WhatsAppTemplateMessage.Placeholders`): the hospital's and the recipient's names where the message
gives none, and an empty value for a placeholder the message has no value for, as in the text. The adapter sends one or
the other as the setting says, each value sanitised; with `positional` or `named` an empty value goes as `-`, because
WhatsApp refuses an empty parameter. A template without placeholders sends no body with `positional` or
`named`, and a message without them (the administrator's "Send test") goes with its own parameters whatever the
setting. The header document is the same in every mode.

Letter case and spaces in the setting don't matter. Any other value is a configuration problem: template messages fail
with "The WhatsApp template parameters must be text, positional or named." and nothing is sent; documents and text
replies are not affected. The integration log records how many parameters a message had, never their values. The
simulator records the parameters it would send, one per line, a named one as `name: value`.

#### STOP and START replies

A STOP stops every non-essential WhatsApp message to the sender's number, whichever module queued it; START resumes
them. SMS is a separate channel and is not affected.

* **Acted on once.** `WhatsAppInboundStore` acts on a keyword only when its message is stored for the first time, in
  the same transaction. A redelivered webhook finds the provider message id already stored and changes nothing. A
  concurrent redelivery hits the unique `provider_message_id` index, rolls back and gets 200, because the other
  delivery acted. Any other conflict fails the request, so that Meta delivers the webhook again.
* **Latest reply wins.** Meta can deliver late and out of order, so for each number only its most recent reply
  counts (WhatsApp's timestamp, else the time it arrived). A reply older than one already stored from the number, or
  than another in the same batch, is kept for the inbox as `Superseded` and changes nothing (`WhatsAppReplies`).
* **What a reply does.** The message raises the platform integration event `WhatsAppOptOutChanged(phone, optedOut,
  repliedAt, providerMessageId, facilityId)`:
  * the platform records the number's opt-out in `platform.whatsapp_opt_outs`, which the `notify.whatsapp` outbox
    handler checks before every send (see [ARCHITECTURE.md §10](../architecture/ARCHITECTURE.md#10-integration-architecture));
    a START is also recorded as the number's opt-in (`platform.whatsapp_opt_ins`, source `WhatsAppStart`, once per
    reply id; see [Opt-in tracking](#opt-in-tracking));
  * Engagement withdraws, or gives back, the marketing consent of the patients registered with the number (see
    [engagement.md](engagement.md#automation-domain-event-handlers-run-inside-the-raisers-transaction)).
* **Recorded on the message.** `keyword_action` is `OptedOut`, `OptedIn`, `Superseded` or `None` (no keyword, or a
  sender number that could not be read). It is empty for replies stored before HC360 acted on keywords: at start-up
  `WhatsAppReplyBacklog` (a seeder, order 500) acts on those once, by the same latest-reply rule and without a
  confirmation. A failure there is logged and retried at the next start; it never stops HC360.
* **Confirmation.** While WhatsApp still allows a free-form reply (23 hours after the patient's message, a margin
  inside Meta's 24-hour window), the store queues a `whatsapp.reply_confirmation` outbox message that expires with the
  window. `WhatsAppReplyConfirmationHandler` sends it with `SendTextAsync`, straight to the sender and not through the
  notification pipeline, so the opt-out does not stop it. The facility is the webhook's `?facility=`, else the first
  facility:
  * STOP: "You won't get WhatsApp messages or offers from {hospital} any more, except sign-in codes. Reply START to
    get them again."
  * START: "You'll get WhatsApp messages from {hospital} again. Reply STOP to stop them."
* **Group-wide.** The opt-out applies to the number across the hospital group, whichever facility's WhatsApp number
  received the reply.
* The administrator's "send a test" is not an opt-out-aware message: it goes to the number the administrator types.

#### Opt-in tracking

A number's agreement to get WhatsApp messages is recorded in `platform.whatsapp_opt_ins` (`WhatsAppOptIn`), one row
each time it is given and never changed afterwards: the number (E.164), the patient it was recorded for (when known),
the source, the time, who captured it and the facility. The sources are:

| Source | Where | Captured by |
|---|---|---|
| `RegistrationDesk` | The "Patient agrees to WhatsApp reminders and updates" switch when registering, or "Record WhatsApp opt-in" on the patient's consents (`POST /api/v1/patients/{id}/whatsapp/opt-in`) | The member of staff |
| `Portal` | "Messages on WhatsApp" under Profile → Messages from the hospital | The portal account (signed in with the number) |
| `WhatsAppStart` | A START reply to the hospital's number | Nobody (the reply's wamid is kept) |

`WhatsAppConsent` (Platform) records and reads them; the delivery handler applies three tiers
(`WhatsAppOptOutPolicy`):

1. **Essential** (`auth.otp`): always sent, even after STOP.
2. **Service messages about the patient's own care** (appointment booked or cancelled, token, report ready, bill,
   receipt, payment link, prescription, video-consultation link, admission and discharge, and any template not
   listed in tier 3): sent unless a STOP is in force. They need no WhatsApp opt-in, as in the consent model: the
   patient gave the number for them at registration (the `SmsWhatsAppUpdates` consent recorded then), and the
   portal's "Care updates" consent governs only reminders and feedback requests.
3. **Messages the hospital starts** (`WhatsAppOptOutPolicy.OptInTemplates`: `appointment.reminder`,
   `followup.reminder`, `feedback.request`, `campaign.message`, `pharmacy.refill_reminder`, `rpm.device_silent`):
   sent only to a number with a recorded opt-in and no STOP in force; otherwise the log is marked Suppressed with
   "has not opted in". The module that queues them still checks the patient's own consent too (updates or
   marketing). A WhatsApp campaign's audience, whatever its template key, includes only reachable numbers.

A STOP outranks every opt-in. Only the number's holder lifts it: a START reply, or switching WhatsApp on in the portal
while signed in with that number (which also records the opt-in). A desk opt-in is recorded but leaves the STOP in
force, because families share numbers and the person at the desk may not be the one who replied STOP. Switching
WhatsApp off in the portal is recorded as an opt-out exactly as a STOP is. A family member signed in with another
number sees the patient's WhatsApp choice but can't change it (422 `portal.whatsapp_not_holder`).

The opt-in is new with this table, so existing numbers have none: after upgrading, WhatsApp reminders, feedback
requests and campaigns stop until each number opts in (SMS is unaffected); bills, reports and the other service
messages carry on.

#### Templates in use, and WhatsApp templates waiting for Meta

Each message has a template per channel and language (Administration › Notification templates), and "In use" decides
what goes out (`TemplateSwitch`):

* A version not in use gives way to the next one that fits: this facility's to all facilities', the patient's language
  to English.
* When no version that fits the message is in use, the message is **not sent on that channel**. Its log is marked
  `Skipped` ("this message's WhatsApp template is set to "Not in use""), it is not tried again, and nothing it would
  carry is made (a report's PDF). Its other channels go as before. Sign-in codes (`auth.otp`) always go, with their
  stored version: patients would otherwise be locked out of the portal.
* WhatsApp templates that Meta must approve first are seeded **not in use** (`DefaultNotificationTemplates.SeededNotInUse`,
  and Engagement's own): the queue token (`visit_token`), the payment receipt (`bill_receipt`), the admission
  (`admission_admitted`), the discharge (`discharge_completed`), the discharge summary (`discharge_summary`), the feedback request (`feedback_request`), the follow-up
  reminder (`followup_reminder`), the complaint acknowledgement (`complaint_acknowledged`) and the code that verifies a
  patient's mobile number at the desk (`patients_verify_code`, an authentication template; its SMS goes from the start). Register each in WhatsApp
  Manager, then switch it on; until then those messages go by SMS alone. The WhatsApp templates seeded before them
  (appointments, reports, bills, payment links, prescriptions, video consultations, refills, portal links, alerts) are in
  use, as they were.
* The discharge has two WhatsApp templates. `discharge_completed` is text only and goes with the SMS for every discharge.
  `discharge_summary` is seeded with "Document header" ticked (`DefaultNotificationTemplates.SeededWithDocumentHeader`) and
  carries the stay's signed discharge summary (`clinical.discharge-summary`) as its document. A header can't be left
  empty, so `DischargeService` queues `discharge_summary` only for a stay with a signed summary, and only where that
  template is in use for the patient (`NotificationTemplateRenderer.InUseAsync`); every other discharge (LAMA or DAMA, or a
  planned discharge while the summary hold is off) gets `discharge_completed` on WhatsApp. The SMS is always
  `discharge_completed`.
* A receipt goes on WhatsApp only when the payment does not settle the bill: a payment that settles it sends the bill
  itself there (`bill.shared`), so the patient gets one WhatsApp message for it, not two. When the bill can't go there
  (its WhatsApp template not in use, `billing.bills.sendOnWhatsApp` off, or a protected record on a shared number), the
  receipt goes on WhatsApp instead (`NotificationTemplateRenderer.InUseAsync`).

Messages to a patient are written in the language their record prefers (Hindi or Tamil, read from the free-text
preferred language by `NotificationRecipient.Patient`), with the template of that language when the hospital has added
one and English otherwise. Portal sign-in codes, staff messages and answers to privacy requests are in English.

### E-mail

SMTP over STARTTLS, normally on port 587. Implicit TLS on 465 is rejected with an explanation, because
`System.Net.Mail` cannot do it. Credentials come only from the secret settings. The asynchronous send is bounded by
`timeoutSeconds`. Recipients are logged masked (`r***@example.com`). Attachments come from scheduled MIS reports, and
from notifications that name a document, such as the PDF of a released report. Together they must fit
`maxAttachmentMegabytes`.

### PDF renderer (server documents)

`EdgePdfRenderer` turns the documents the server lays out in HTML (reports, prescriptions, discharge summaries, bills,
MIS reports) into PDFs, as ADR-009 decided: no licensed PDF library, just the Microsoft Edge that every Windows 10/11
and Windows Server 2022 machine has.

* **One browser, started on demand.** The first PDF starts headless Edge (about a second). It then stays running and
  makes each PDF in a pooled tab in about a third of a second. It closes after `HealthCare360:Pdf:IdleMinutes` (10)
  without work, and is replaced after `RecycleAfter` (500) PDFs, which also applies Edge updates. A tab is reused for at
  most 50 PDFs. `MaxConcurrent` (2) PDFs are made at once. A PDF that takes longer than `TimeoutSeconds` (30) is
  abandoned, and that browser is replaced.
* **Private control channel.** The browser is driven over the DevTools protocol on a pair of anonymous pipes
  (`--remote-debugging-pipe` with `--remote-debugging-io-pipes`), never a TCP port, so no other program on the server can
  take control of it.
* **Locked-down rendering.** Each PDF is printed in a tab of its own browser context, with scripts switched off
  (`Emulation.setScriptExecutionDisabled`) and every http, https, ws, wss, ftp and file request blocked
  (`Network.setBlockedURLs`). The document's own content security policy forbids scripts and network access a second
  time. Images must be `data:` URIs: logos and signatures are embedded by the platform's `DocumentAssets`.
* **No leftovers.** The browser runs in a Windows job object that ends it and its child processes when the server
  stops, even after a crash. It starts inside the job, because Edge starts its crash handler at once; a browser put in
  the job after it started could leave that process outside. Its profile lives in
  `<data root>\temp\pdf\<server process id>-<random>`. Closing the browser waits, for up to about a minute, until every
  one of its processes has finished exiting, so the profile's files are free, then deletes it. On a busy machine an
  ended process can take minutes to finish exiting, holding its files until then: closing goes on without it, and the
  profile is deleted once it is free (tried for ten minutes). A later start deletes any profile whose server process is
  gone. Extensions, sync, background networking, crash uploads and pings are switched off. The sandbox stays on.
* **Finding the browser.** `HealthCare360:Pdf:BrowserPath` if set. Otherwise Edge from Program Files or its App Paths
  registry entry, then Google Chrome. Without one, `Status` explains what to install.

### Payment gateway (INT-PG) and the signature convention

* **Razorpay**: orders (`POST v1/orders`), payment links (`POST v1/payment_links`, not sent by Razorpay unless
  `notifyByRazorpay`), status (`GET v1/orders/{id}/payments` or `v1/payment_links/{id}`) and refunds
  (`POST v1/payments/{id}/refund`). Amounts travel in paise and must be between ₹1 and ₹1,00,00,000. Ids are
  validated (`order_…`, `plink_…`, `pay_…`, `rfnd_…`, `setl_…`) before they are put in a URL. When one order has
  several attempts, a captured attempt wins over earlier failures.
  * **Status** reports when the payment was taken (`PaidAt`, the captured attempt's `created_at`), which Billing uses
    as the receipt's time. A link Razorpay reports `expired` or `cancelled` is `GatewayPaymentStatus.Expired` or
    `Cancelled`, unless a payment was captured just before it closed, which is still reported as captured.
  * **Settlements** (`GetSettlementsAsync`): every page of `GET v1/settlements/recon/combined?year&month&day`
    (1,000 items a page, at most 100 pages), grouped by `settlement_id`, each completed with its header from
    `GET v1/settlements/{id}` (status, amount paid to the bank, settlement-level fees and tax, UTR, time). Items without
    a settlement id are not settled yet and are skipped. All or nothing: a failed call fails the day, so a half-read
    settlement is never stored. From each item only the id, type, the payment a refund came from, the order, amount,
    fee (GST included), GST, credit, debit, method and times are kept; the card network, issuer and type, the
    description and the notes are left behind.
  * **Refunds** carry the caller's idempotency key (`RefundAsync(…, idempotencyKey, …)`, at most 40 letters and
    digits) in the `X-Refund-Idempotency` header and the refund's `receipt`, so Razorpay answers a repeated request,
    such as a retry after a timeout or a second click, with the refund it already made.
  * **Refund status** (`GetRefundStatusAsync`): `GET v1/refunds/{id}` → `pending`, `processed` or `failed`, with the
    bank's reference (`acquirer_data.arn`, else `rrn` or `utr`). Normal-speed refunds take 5 to 7 working days.
* **Cashfree** (from its official SDKs, cashfree-pg Node 6.0.6 and Python 6.0.1, API version `2026-01-01`, sent as
  `x-api-version` with `x-client-id`, `x-client-secret` and a fresh `x-request-id`). Amounts travel in rupees.
  * **Every Cashfree payment is a payment link HC360 names** (`POST /links`, `link_id` `hcl_` and 28 hex digits): the
    links sent by SMS or WhatsApp and the portal's checkout alike, which opens Cashfree's hosted page (the SDKs document
    no in-page checkout, so no Cashfree script runs in HC360's pages). The patient's mobile is required (ten digits for
    an Indian number); the name is sent without special characters; HC360's reference goes in `link_notes`.
  * **Status**: `GET /links/{link_id}`, the link's orders (`GET /links/{link_id}/orders?status=ALL`, the newest ten) and
    their payments (`GET /orders/{order_id}/payments`). A `SUCCESS` payment is the link's, whatever the link says; then a
    cancelled or expired link (`link_status`, or `link_expiry_time` passed); then a payment the bank has not finished
    (`PENDING`); then the last failed attempt (`FAILED`, `USER_DROPPED`, …), with the link still open for another. The
    payment id is Cashfree's `cf_payment_id`, which comes as a number or a string.
  * **Refunds** are by order (`POST /orders/{order_id}/refunds` on the link's order that holds the payment). HC360's
    idempotency key is the refund's own `refund_id` and, as a UUID made from it, its `x-idempotency-key`; when Cashfree
    answers 409 (it holds that refund already), the refund is read back by its id and returned, so a retry never
    refunds twice. **Refund status**: `GET /orders/{order_id}/refunds/{refund_id}`: `SUCCESS` → processed (with
    `refund_arn`), `PENDING`/`ONHOLD` → pending, `CANCELLED`/`FAILED` → failed.
  * **Settlements**: every page of `POST /settlements` from the day before to the day after, the settlements processed
    (or, not yet processed, initiated) on the Indian day asked, each with every page of its events
    (`POST /settlement/recon` by `cf_settlement_ids`, else by UTR). Payments and refunds are kept by `cf_payment_id` and
    `refund_id`; chargebacks, disputes, their reversals and other adjustments as adjustments
    (`cfevt_<type>_<event_id>`), money in or out by their kind, then their sale type or sign. Node's and Python's shapes
    differ (`settlement_utr`/`utr`, `payment_group`/`payment_mode`, a refund as a list or an object); both are read.
  * **Disputes**: `GET /disputes/{dispute_id}` (a number). Status `<TYPE>_<STAGE>`: created → open; documents received
    or under review → under review; merchant won → won; merchant lost or accepted → lost; insufficient evidence or
    anything new → for a person. Cashfree lists no disputes by date, so the hourly read pages the account's events of
    the last three days (`POST /recon`) for disputes and chargebacks and reads each order's disputes
    (`GET /orders/{order_id}/disputes`); each open case is read again by its id, and a dispute's settlement opens or
    joins its case as with Razorpay.
  * **Webhooks** come to `/api/v1/billing/webhooks/cashfree` (add `?facility=<id>` for a facility with its own
    account). `x-webhook-signature` is the Base64 HMAC-SHA256, keyed with the client secret, of `x-webhook-timestamp`
    followed by the raw body; HC360 compares it in constant time and refuses a delivery signed more than three days ago
    or five minutes ahead (the SDKs check neither). A webhook is only a doorbell: its ids (strings or numbers, anywhere
    in the body) find HC360's links, refunds and cases, which are read again from Cashfree; one naming nothing HC360
    holds has the facility's open Cashfree links and bookings of the last week asked again (the newest 20 of each).
* **A facility that switches gateways keeps the old one's account.** New orders and links go to the gateway
  `provider` names; a call about something a gateway already holds names that gateway (`GatewayOrder.Provider`,
  `Appointment.PaymentProvider`, `PatientAdvance.Provider`, `Refund.GatewayProvider`, `PaymentDispute.GatewayProvider`;
  the `CashfreeGateway` migration gives earlier gateway refunds and cases theirs, Razorpay or the training gateway by
  their ids; a record still without one goes to the facility's gateway), and is answered with that gateway's account from
  the same settings. `ProvidersAsync` lists the facility's gateway first, then every other gateway whose account is
  still set up; settlements and disputes are read for each. A record of a gateway whose account was removed is refused
  with a message saying so, never sent to another gateway.
* **Every `IPaymentGateway` call names a facility.** A facility may have its own merchant account, and webhooks,
  patient checkouts and background re-checks have no signed-in facility, so callers pass the order's facility. Null
  means the signed-in facility, then the all-facility settings.
* **Channel messages carry the facility too.** `SmsMessage`, `WhatsAppTemplateMessage`, `WhatsAppDocumentMessage` and
  `EmailMessage` have a `FacilityId`, set by the platform's outbox handlers, so queued notifications use that
  facility's provider settings.
* **`IPaymentGateway.VerifyWebhook(provider, payload, signature, timestamp, facilityId)`** returns the gateway whose
  account signed a webhook, or null. Cashfree's route is checked with Cashfree's account only. The shared route
  (Razorpay's format, which the training gateway signs the same way) is checked with the facility's gateway, then each
  other gateway still set up, so a late delivery from the one used before a switch still verifies; the gateway that
  signed it is the one a dispute the webhook names is read from.
* **`IPaymentGateway.VerifySignature(payload, signature, provider, facilityId)`** is a hex HMAC-SHA256, compared in constant time (Cashfree has no checkout signature: it answers false, and its payments are confirmed server to server):
  * `"{orderId}|{paymentId}"` (Checkout) and `"{plinkId}|{referenceId}|{status}|{paymentId}"` (payment-link callback)
    are verified with the **key secret**. This is exactly the convention Scheduling's portal prepayment and Billing
    use.
  * A **JSON body** (starts with `{` or `[`) is verified only with the **webhook secret**. Billing's webhook passes
    the raw body with `X-Razorpay-Signature`. A signature a browser legitimately received at checkout therefore can
    never be replayed as a webhook, and the reverse also holds.
  * Verification reads the settings even while the gateway is disabled, so late callbacks still verify.
* `CreateOrderAsync` and `CreatePaymentLinkAsync` throw `IntegrationException`, an `InvalidOperationException` with
  a staff-safe message, when the gateway is off or failing. Scheduling and Billing catch it and fall back to pay at
  the hospital. `GetStatusAsync` and `RefundAsync` report problems in their results instead.
* **Simulator**: orders and links are created already **captured** (`pay_sim…` payment id, `CheckoutKey`
  `"simulator"`). There is no browser checkout, so a simulator order is confirmed through `GetStatusAsync`, which
  reports `Captured`. Simulator signatures use the same payloads, signed with `simulatorSecret`. Without that secret,
  a random per-process key is used, so nobody outside the server can forge a "paid" simulator payment. A portal
  flow that insists on a checkout signature cannot complete in simulator mode unless test tooling signs with a
  configured `simulatorSecret`.
  * Refunds are kept as their own simulator transactions (kind `PaymentRefund`, the refund id, the payment id in
    `reference`) and are processed at once. With an idempotency key the refund id is derived from the payment and the
    key, and a refund id already kept is not refunded again, as Razorpay does.
  * **Settlements** work like a real gateway's, so the reconciliation can be practised: with
    `simulatorSettlementDays` = 1 (the default), the payments and refunds of a day are paid to a pretend bank at 10:00
    IST the next day, less a 2 % fee and 18 % GST on it; 2 to 7 days settle later. With 0, everything captured so far
    settles when settlements are read. A run happens when a day's settlements are read and it is due; each
    transaction is settled once (`settlement_id`, `settled_at` on `simulator_transactions`). Simulated UTRs start with
    `SIMUTR`.

### Card/UPI POS (INT-POS)

Pine Labs Plutus Cloud-style push-to-terminal:

* **Upload**: the billed transaction goes to the terminal. The body carries the security token and is never logged.
  A readable refusal (a non-zero response code, or an HTTP 4xx) is a **decline**. A lost answer is not: a timeout, a
  dropped connection, an HTTP 5xx or a 2xx that cannot be read may follow the sale reaching the terminal, so the result
  is `Unconfirmed` (below).
* **Poll**: status codes are mapped, and `pendingResponseCodes` means the customer is still paying.
* **Cancel**: cancels the transaction with its original amount.
* **Approved, not recorded**: when the bill or admission refuses an approved sale's receipt (an advance for a stay whose
  account closed meanwhile, say), Billing keeps the reason on the sale, the counter warns not to take the money again,
  and a `UnrecordedPayment` exception keyed on the transaction id alerts the accountants, as for an online payment.
  A receipt recorded later clears it.

* **Counters' sales**: the pharmacy and the canteen take card and UPI payments on the same terminal through the Platform
  contract `ICounterTerminal` (below), not through `IPosTerminal`.

**A lost upload answer.** Pine Labs' reference to the sale (`PlutusTransactionReferenceID`) travels in the upload's
answer, and the status and cancel calls need it, so when the answer is lost the outcome cannot be fetched. If Pine Labs did
receive the upload, the terminal keeps the sale open for `autoCancelMinutes` (default 5) and the customer can still pay
on it, so showing a decline there would invite a second push and a double charge. The result is therefore
`PosTransactionStatus.Unconfirmed`, with an empty provider id that `PosTerminalRouter` replaces by a unique
`unconfirmed-…` id (a decline gets `declined-…`). Billing keeps the sale, refuses a new sale to that terminal for
`autoCancelMinutes` plus two minutes, and lets the accountants check it once that time has passed (see
[billing.md](billing.md#card-and-upi-sales-whose-upload-answer-was-lost)). A lost status or cancel answer is still read as
"still waiting".

A status code that is neither 0 nor in `pendingResponseCodes` ends the sale (declined, or cancelled or timed out when the
message says so). Pine Labs' Cloud Integration document (v1.36) confirms the payment-mode codes HC360 sends (`0` all
modes, `1` card, `10` UPI sale; several joined with `|`), the cancel request, and the `RRN`, `ApprovalCode` and
`Card Number` tags it reads; it says only that a non-zero status code is not a success (it shows `1008` "TXN VOIDED"
and `1077` "PAYLATER_TXN_INITIATED") and lists no code for a sale still waiting. That code is therefore checked in UAT
before going live (DEPLOYMENT.md, "Card and UPI terminals (Pine Labs)"): a waiting sale reported with a code not in
`pendingResponseCodes` would otherwise end while the customer can still pay. The same API can send a linked refund of a
card sale to the terminal (`TxnType` 3 with the sale's transaction id); HC360 does not use it yet, so a card refund is
made on the terminal and recorded with its RRN.

Transaction ids encode what status and cancel need (`OPD-1:987654:125075`, meaning terminal, provider reference and
paise), so no extra table is required. A sale that never reached a terminal gets a unique `declined-…` id; one whose
upload answer was lost gets a unique `unconfirmed-…` id. A lost status or cancel response reports "still waiting" rather
than a decline. Only the last four card digits are kept. The admin "test" checks configuration only, because pushing a sale
would prompt a customer at a counter.

**Background re-check.** Every `IPosTerminal` call names the facility whose settings apply (null: the signed-in
facility). Billing's `PosRecheckJob` uses it to ask about sales the counter stopped polling with the sale's facility's
terminal, and to cancel those nobody paid within `billing.pos.recheck` (see
[billing.md](billing.md#outbox-jobs-and-notifications)); its log rows count against that facility.

**Counters that bill their own sales.** The pharmacy and the canteen use the terminal through the Platform contract
`ICounterTerminal`, which Billing implements (`CounterTerminalService` over `PosService`), so a counter's sale has the
same lifecycle as Billing's: pushed, polled every two seconds, cancelled, followed by `PosRecheckJob` when the counter
stops polling, and cancelled and timed out after `billing.pos.recheck`. Billing keeps every terminal sale in
`billing.pos_transactions`; a counter's has `owner` set to the counter (`pharmacy` or `canteen`), no receipt, and no
patient for a walk-in. The contract's methods:

| Method | Does |
|---|---|
| `StartAsync(CounterTerminalStart)` | Pushes the amount (counter, amount, terminal id, card or UPI, patient if registered) to the terminal; the signed-in facility's settings apply |
| `RefreshAsync(counter, id)` | The sale as the terminal has it now |
| `CancelAsync(counter, id, note)` | Cancels it on the terminal; a sale the customer paid first stays approved. For an `Unconfirmed` sale, which is on no terminal HC360 can reach, it is the cashier's confirmation that the terminal shows no sale: `note` is required (400 `note`), is audited (`billing.pos.unconfirmed_cleared`), and frees the terminal |
| `UnusedAsync(counter)` | The counter's approved sales that no payment records yet and the accountants have not closed, within two days, newest first |
| `UseAsync(CounterTerminalUse)` | Marks the approved sale as recorded by the counter's payment and returns what the terminal reported (`CounterTerminalPayment`: RRN, approval code, card digits) |

`UseAsync` is staged in the counter's own unit of work, so the sale is recorded in the same database transaction as the
invoice or bill, once (unique index on `owner_payment_id`). It is refused when the sale is another counter's or unknown
(`pos.sale_unknown`), the customer has not paid yet (`pos.sale_pending`), it was declined, cancelled or timed out
(`pos.sale_not_paid`), it is of another amount or mode (`pos.sale_amount`, `pos.sale_mode`), the accountants closed its
unrecorded-payment exception (refunded on the terminal, say: `pos.sale_closed`; all 422), or an invoice already records
it (`pos.sale_used`, 409). Only a counter that reports its card and UPI payments to the settlement match
(`ICounterSalesSource`) may take terminal payments. The Platform helper `MapCounterTerminalSales` gives each counter the
endpoints `POST …/terminal-sales`, `GET …/terminal-sales/{id}`, `POST …/terminal-sales/{id}/cancel` and
`GET …/terminal-sales/unused` (see [pharmacy.md](pharmacy.md) and [supportservices.md](supportservices.md)), returning
`CounterTerminalSale` (with `retryAfter`, when a new sale may go to the terminal, for an unconfirmed one). `…/cancel` takes
an optional body `{ "note" }`. A new sale to a terminal an unconfirmed sale may still be on is refused with
`pos.terminal_unconfirmed` (422), for the counters as for Billing. An approved sale that no invoice records within the timeout is shown to the accountants as an
unrecorded payment (see [billing.md](billing.md#outbox-jobs-and-notifications)). Without Billing, `NullCounterTerminal`
refuses with `pos.unavailable` and the counter's payment is typed from the slip.

**Reconcile.** The terminal's RRN and approval code are kept with the receipt, and Billing matches them with the
acquirer's settlement report, which an accountant imports; see *Card and UPI reconciliation* in
[billing.md](billing.md#card-and-upi-reconciliation-int-pos). The simulator's sales can be turned into a training
report there.

### Biometric attendance terminals (INT-BIO)

Terminals that can push send their punches to HR directly, over ZKTeco/eSSL ADMS (`/iclock/*`) or the JSON punch
API; see [hr.md](hr.md#biometric-attendance-int-bio). Terminals that cannot are **read** by HC360 through
`IAttendanceTerminalClient`, over the protocol ZKTeco, eSSL and compatible terminals speak on TCP port 4370 (the one
their own attendance software uses):

* **What is read.** Connect (with the COMM Key when the terminal asks for one), check the serial number, read the
  clock and what the terminal holds and has room for (its free-sizes reply), then read the attendance buffer in pieces
  of at most 65,472 bytes, free it, ask for the firmware version (command 1100) and the model name (option
  `~DeviceName`), and exit. A terminal that cannot give its firmware or model, does not answer within 5 seconds or
  drops the connection then leaves them unknown, and nothing more is asked of it; the punches read are kept.
  Fingerprint templates and faces are never asked for, and no punch is deleted from the terminal. The only change ever
  made is setting its clock, when HR asks.
* **Memory.** The free-sizes reply is twenty 32-bit counts: people at the 5th, fingerprints at the 7th and attendance
  records at the 9th; room for fingerprints at the 15th, people at the 16th and records at the 17th. Terminals that
  recognise faces add three more (faces, then room for faces at the 3rd). The terminals' SDK reads its device status
  from the same reply. HR keeps the counts and warns when a terminal is 90 % full
  ([hr.md](hr.md#biometric-attendance-int-bio)).
* **People enrolled** (`UsersAsync`, only when HR opens a terminal's page). The user list is read through the same
  buffer (command 9 with entry kind 5, the people and not their fingerprints): 72-byte entries (firmware of the last
  decade) or 28-byte entries (older firmware), chosen by the buffer's length as the attendance records are. Only each
  person's number, name and privilege (administrator, switched off) are taken; the password and card number in each
  entry are skipped. Entries without a number of letters and digits are counted and left out. Each read is logged as
  `terminal.users` with counts only, never numbers or names.
* **Serial number.** A terminal that reports a serial number other than the registered one is not read, so punches
  are never put on the wrong terminal when an address changes hands.
* **Records.** 40-byte records (firmware of the last decade) and 16-byte records with a work code (older firmware) are
  read. If the terminal took punches between counting and reading, the buffer is read in the layout that fits it.
  8-byte records of the oldest firmware are refused with what to do instead. A record whose time is not a date is
  counted as unreadable and left out. A buffer over 16 MB is refused.
* **Protocol details** (`ZkTecoProtocol`, unit-tested against bytes worked out with the open-source pyzk client): each
  packet is framed by `50 50 82 7D` and its length; the checksum is the SDK's ones'-complement-style sum, computed with
  the previous reply number while the packet carries the next one; the COMM Key is bit-reversed, added to the session
  id and mixed with "ZKSO" and a tick count; times count 31-day months from 2000.
* **Failures in words.** Every failure becomes a sentence for HR staff: no answer within the timeout, connection
  refused, not an attendance terminal, the key missing or refused, another serial number, firmware too old. Each read
  and clock change is logged as `terminal.read` or `terminal.set_clock` with the serial number and counts; the COMM Key
  is never logged.
* **Simulator.** The training terminal keeps the punches HR makes on it (`TerminalPunch` rows in
  `integrations.simulator_transactions`: serial number, employee number and the terminal's time) and returns those of
  the last 90 days on every read, as a real terminal does. Its clock is India time. The people enrolled on it are the
  numbers that punched on it, without names, and it has no limit to fill.
* **Dashboard and test.** The biometric row shows the provider (or `push` while terminals only push), and its health
  from the log: reads, pushes, refused serial numbers and terminals HR was told had gone quiet. The test checks the
  settings; HR reads each terminal with Read now.

### Aadhaar authentication (INT-BIO, patient identity)

Checks that a patient's fingerprint is that of the Aadhaar number they give, through `IAadhaarAuthenticator`
(`AadhaarAuthRouter`). Staff start it from the patient record (**Identity** tab; the endpoints are in
[clinical.md](clinical.md#identity-checks-int-bio)). A fingerprint can only be checked this way: a certified reader
encrypts every capture for UIDAI, so nobody else can match it, HC360 included. The hospital therefore needs an **AUA
licence** (or a sub-AUA agreement with an AUA) and an **authentication service agency (ASA)**; until it has them, only
the simulator works.

* **The workstation.** A UIDAI-certified fingerprint reader (a *registered device*, L0 or L1) and its maker's **RD
  service**, which on Windows is a local HTTP server on `127.0.0.1`, ports 11100 to 11120 (UIDAI RD specification
  2.0). HC360 Desktop (`fingerprint.status`, `fingerprint.capture`; `FingerprintReader` over
  `WindowsInterop/Biometrics/RdServiceClient`) finds it with the `RDSERVICE` method, asks `DEVICEINFO`, and sends
  `CAPTURE` with `PidOptions` built from the setup the server gives the staff app (`GET
  /api/v1/patients/identity-checks/setup`): `fCount`, `fType` (`0` FMR, `1` FIR, `2` both), `pidVer` 2.0, `env`, the
  timeout, and never iris, face or `wadh` (no e-KYC). Only `127.0.0.1`, those ports and the paths the service names
  (absolute, plain characters, no `..`) are ever called, with no proxy, no redirects and a 2 MB limit on answers.
  One capture at a time; a reader error comes back as `no_reader`, `not_ready`, `busy`, `timeout`, `capture_failed`
  or `reader_error` with words for staff (RD error codes 700, 710, 720 and 730 included). The capture (`PidData`) is
  passed on as the device returned it and is never logged or kept, on the workstation or the server.
* **The request** (`UidaiAuthXml`, Aadhaar Authentication API 2.5): `<Auth uid rc="Y" tid ac sa ver="2.5" txn lk>`
  with `Uses` (`bio="y"`, `bt` from the capture, everything else `n`), `Meta` from the capture's `DeviceInfo` (`udc`,
  `rdsId`, `rdsVer`, `dpId`, `dc`, `mi`, `mc`), and the capture's `Skey`, `Data` and `Hmac` unchanged. `udc` is the
  enrolled workstation's code (`HC360` and the end of its device id), so only HC360 Desktop on an enrolled computer can
  check. `txn` is `HC360` and a version 7 GUID. The AUA signs the document with its certificate: an enveloped XML
  signature, RSA with SHA-256, inclusive canonicalisation, carrying the certificate. It is posted as `application/xml`
  to the ASA's address, where a Virtual ID sends `0` and `0` for the number's first two digits. UIDAI is given
  `timeoutSeconds`; a POST is never retried.
* **The answer.** `AuthRes` is believed only when its `txn` is the request's and, once `uidaiCertificate` is set,
  when it carries exactly one enveloped signature over the whole answer that verifies with that certificate. `ret="y"`
  is **Verified**. UIDAI's refusals are sorted by error code (`UidaiAuthXml.Refusal`): 300 (the biometric did not
  match), 330 (biometrics locked by the holder) and 996 to 998 (the number cannot be used) are **Not verified**;
  capture problems (501, 503, 521, 527) and set-up problems (510, 512, 520, 540, 554, 588, 590) are **Failed** with what
  to do; any other code is Failed and named. An HTTP error, a timeout, an unreadable or unsigned answer are Failed with
  "nothing is known about the fingerprint". HC360 keeps the transaction id and UIDAI's `code` (its reference for the
  check) with the outcome, not the signed answer itself.
* **What the patient record keeps** (`patients.patient_identity_checks`): outcome, message, the number's last 4
  digits, whether a Virtual ID was used, the device's provider and model, `txn`, UIDAI's code and error, who checked
  and when. Never the number, the capture or the request. A check only happens with the patient's consent (the request
  says so; the server refuses without it), so every row is also the record of that consent. A check UIDAI never saw
  (not set up, a capture that could not be used) keeps nothing.
* **Linking the number.** Before asking UIDAI, the number must be the one on the record when the record has one
  (compared by its blind index; a Virtual ID cannot be compared) and must not be linked to another patient. A verified
  check of an Aadhaar number links it to a record that had none (last 4 digits and blind index only, unlike registration: SECURITY.md, "Aadhaar
  numbers"). Switching this integration on would make the hospital answer to UIDAI's Aadhaar Data Vault rules.
* **Log.** Each call is logged as `authenticate` with `uid ****<last 4>`, the biometric type, the device and `udc`, and
  `ret`, `err` and `code`; the licence keys, the certificate and the capture are never logged.
* **Simulator.** Stands in for UIDAI in training: a *training capture* (`RdService.TrainingCapture`, made by the staff
  app's `trainingCapture` when no reader is connected) that stands for a matching finger is Verified and one that does
  not is Not verified (300); a real capture is Verified without asking anyone. The staff app marks every simulator
  check as training. `uidai` refuses a training capture.
* **Test.** The admin test checks the settings, the licence keys and that the signing certificate loads with an RSA
  private key and is within its dates. Nothing is sent to UIDAI: check a patient's identity to test the whole path.
* **To confirm with the ASA at onboarding.** These follow Auth API 2.5 and RD 2.0 as published, but could not be
  checked against a live ASA: the Auth XML namespace (`http://www.uidai.gov.in/authentication/uid-auth-request/2.0`),
  the `tid` value for registered devices (`registeredDeviceTid`), the address form and where `asalk` goes (`authUrl`),
  the content type, RSA-SHA256 for the AUA's signature, and that the ASA passes UIDAI's signed `AuthRes` through
  unchanged (otherwise leave `uidaiCertificate` empty and rely on the TLS connection to the ASA). Run a staging (`S`)
  licence with a test reader first.

### Tally Prime (INT-TALLY)

Billing builds the day book and keeps what Tally answered for every voucher; see
[billing.md, The Tally day book](billing.md#the-tally-day-book). This module sends the vouchers, reads a day back and
builds the import file.

* Vouchers are sent as `ENVELOPE / HEADER / TALLYREQUEST = Import Data` with `SVCURRENTCOMPANY`, one
  `TALLYMESSAGE / VOUCHER` per voucher (`REMOTEID="HC360-<reference>"`, `VCHTYPE`, `ACTION="Create"`,
  `OBJVIEW="Accounting Voucher View"`), and `ALLLEDGERENTRIES.LIST` lines, built with LINQ to XML so every value is
  escaped.
* Voucher types are the facility's (Billing's `voucherTypes`): the bills' sales under "IP Sales", "OP Sales" or "Lab
  Sales", the pharmacy's invoices (or its day's summary) under "Pharmacy Sales", goods receipts under "Purchase", by default; the canteen's
  sales "Sales", and "Credit Note", "Receipt", "Payment", "Journal" and "Debit Note" as before. Tally refuses a voucher
  whose type it does not have, so they are created there first.
* A voucher with a GST party (a B2B pharmacy invoice or return, a purchase) carries `PARTYLEDGERNAME` (renamed with
  `ledgerMap` like any ledger), `PARTYGSTIN`, `STATENAME` and `PLACEOFSUPPLY` (states as GST names them); a purchase
  carries the supplier's invoice number and date as `REFERENCE` and `REFERENCEDATE` (`yyyyMMdd`). Each is written only
  when known. Per-line HSN (inventory entries) is not sent: it waits for the hospital's formats (T10).
* REMOTEIDs: bills `HC360-<bill number>`, cancellations `HC360-<bill number>/C`, receipts, refunds, credit notes and
  payouts their own numbers, claim deductions `HC360-<claim>/<settlement digits>`, doctor-fee journals
  `HC360-DF-<facility>-<yyyyMMdd>-<doctor code>` (`HC360-DF-<yyyyMMdd>-001` on days posted before per-voucher
  tracking), the pharmacy's invoices and returns their own numbers and an invoice's balances paid on a day
  `HC360-<invoice>/<yyyyMMdd>`, a summarised pharmacy day and the canteen's `HC360-PH-<facility>-<yyyyMMdd>` and
  `HC360-CT-…` with `-R` and `-C` for returns and balances collected, goods receipts their own numbers. The `HC360-`
  prefix tells HC360's vouchers from the hospital's own.
* Sign convention: a debit is `ISDEEMEDPOSITIVE=Yes` with a negative `AMOUNT`, a credit is `No` with a positive one.
  A line's bank and bill allocations carry the line's sign.
* Inside a ledger line, in this order: `BANKALLOCATIONS.LIST` per cheque or transfer of a line on a bank ledger
  (`DATE`, `INSTRUMENTDATE` (the cheque's date, else the voucher's), `TRANSACTIONTYPE` "Cheque", "e-Fund Transfer" or
  "Others", `INSTRUMENTNUMBER` and `BANKNAME` when known, `AMOUNT`), `BILLALLOCATIONS.LIST` per bill of a line on a
  party's ledger (`NAME` except for On Account, `BILLTYPE` "New Ref", "Agst Ref", "Advance" or "On Account", `AMOUNT`),
  then cost centres under `CATEGORYALLOCATIONS.LIST`. Ledger names are mapped with `ledgerMap`. Which lines carry
  allocations is Billing's ([billing.md, The Tally day book](billing.md#the-tally-day-book)).
* Every voucher is validated first: balanced, positive amounts, ledgers present, at least two lines, a party's ledger
  named, and a line's allocations positive, named (bills, except On Account) and adding up to the line. One bad
  voucher is reported by number instead of Tally's generic totals error, and nothing of the set is sent.
* The import goes in batches of `batchSize`. `REMOTEID` makes a retried batch alter rather than duplicate.
* The response counters `CREATED`, `ALTERED` and `ERRORS`, plus `LINEERROR` texts, are parsed from both the classic
  and the Prime layout. Tally's illegal XML character references are tolerated and DTDs are prohibited.
* Tally answers a batch with counts, not per voucher. When the counts account for every voucher, each is reported as
  created, altered or (mixed counts) accepted. Otherwise the batch's vouchers are sent again one at a time to learn
  which ones Tally refused and why; the REMOTEID makes the second sending alter what the first created.
* The caller's cancellation token is its deadline. Once it is cancelled no further envelope is sent (also inside the
  one-at-a-time loop), a call in progress is cut short, and the vouchers not answered come back as not sent ("the
  attempt ran out of time") rather than as an exception. Billing stops calling Tally 24 s into a post attempt, inside
  the outbox's 30 s, and each HTTP call has 20 s.
* `ReadDayAsync` (behind `ReadBackAsync`) first checks that the configured company is open (a closed company would
  read as an empty day), then asks for the day's vouchers as a collection export and streams the answer (20 s).
  `TallyReadBack` matches HC360's vouchers by REMOTEID: present, amount, type, and ledgers as net amounts per ledger
  after the `ledgerMap` renaming, ignoring case and line order. Allocations and party details are not compared: the
  reader takes each line's own `AMOUNT`, never an allocation's. Voucher numbers are not compared (Tally may renumber);
  Tally's number is reported. HC360 vouchers on the day that the expected list does not have are returned as
  `Others`; the hospital's own vouchers are ignored.
* `PingAsync` asks for the list of open companies and checks the configured one.
* `BuildImportFile` produces the same envelope for manual import (Tally → Import → Vouchers) and works even while the
  integration is disabled.
* The simulator keeps a company per `companyName` in `integrations.simulator_tally_vouchers` (one row per company and
  REMOTEID, so an import alters as Tally does) and answers the read-back from it, so the whole flow can be tried
  without Tally. It validates as the real exporter does and keeps each voucher's XML as sent, party details and
  allocations included.
* **For the connector to come.** The hospital's Tally partner would pull vouchers as JSON through a connector of its
  own (T1 to T11); its format has not arrived. What the hospital answered for it is recorded as requirements in
  [NANA-THENI-ANSWERS-ACCOUNTS.md](../deployment/NANA-THENI-ANSWERS-ACCOUNTS.md#4-requirements-for-the-tally-partners-connector).

### E-invoice portal (IRP, GST rule 48(4))

The Invoice Registration Portal gives a B2B tax invoice, credit note or debit note its IRN. Billing keeps the register
and decides when to ask ([billing.md](billing.md#gst-e-invoicing)); this module only talks to the portal, behind the
Platform contract `IInvoiceRegistrationPortal`, through `IrpRouter` and the provider named per facility in
`integrations.irp` (its credentials, per GSTIN, in `integrations.irp.secret`):
* **`nic` / `gsp`** (`NicIrpClient`): the NIC e-invoice API v1.03, directly (encrypted as NIC requires, `NicIrpCrypto`)
  or through a GST suvidha provider passing it on (plain JSON unless `encrypt`). The token and session key are kept per
  facility, GSTIN and credential; 1005 (token not valid) signs in again, once.
* **`simulator`** (`SimulatorIrp`), on training and test servers only: the portal's IRN hash, 2150 with the IRN it
  holds, 2270 after 24 hours, an IRN's details as `ACT` or `CNL` (with when) to its own GSTIN only, and e-way bills:
  one per IRN (4002 after), given back by the IRN to its own GSTIN (4005 while there is none), numbered with 12 digits,
  or 14 from 1 January 2027 as the portal will (GSTN advisory 687 of 4 November 2026).

What HC360 relies on from the portal, and where it comes from:

| Behaviour | Used for | Source |
|---|---|---|
| A document asked for twice is refused with 2150 and the IRN the portal holds (`InfoDtls`, `DUPIRN`) | Asking again after a lost answer never makes a second IRN | NIC API v1.03, as built in `NicIrpClient` |
| An IRN is cancelled only within 24 hours of its generation (2270 after) | The cancel window | NIC API v1.03 |
| An IRN's details (`Invoice/irn/{irn}`) carry its `Status`: `ACT` or `CNL` (`IrpIrn.IsActive`, `IrpIrn.IsCancelled`; an answer without it confirms neither), and a cancelled one's `CancelDate` | Reading back a cancellation whose answer was lost; checking an IRN recorded by hand | GSP documentation of the NIC API; to be confirmed on NIC's sandbox |
| The details are given for about three days after the IRN's generation (`IrpIrn.DetailsWindow`: HC360 asks within two) | Whether an IRN recorded by hand is checked with the portal | GSP documentation of the NIC API; to be confirmed on NIC's sandbox |
| Documents more than 30 days old are refused from taxpayers with an aggregate turnover of ₹10 crore or more (from 1 April 2025) | The register's due dates and the morning reminder | GSTN advisory of 5 November 2024 |
| A second e-way bill asked for from an IRN is refused with 4002 ("EwayBill is already generated for this IRN") | Asking again after a lost answer never makes a second e-way bill | GSP documentation of the NIC API (Logitax, *Generate E-way bill by IRN*, a 4002 sample); to be confirmed on NIC's sandbox |
| An IRN's e-way bill (GET `/eiewb/v1.03/ewaybill/irn/{irn}`, `NicIrpClient.GetEwayBillAsync`) answers `EwbNo`, `Status` (`ACT` or `CNL`, `IrpEwayBill.IsCancelled`), `GenGstin`, `EwbDt` and `EwbValidTill` (null on a sample cancelled one), or 4005 ("Eway Bill details are not found") when there is none | Reading back an e-way bill request that failed (`EwayBillRequests`); checking an e-way bill recorded by hand (`EwayBillEntries.Against`) | GSP documentation of the NIC API (Vayana's and Logitax's *Get EWB details by IRN*, with samples; `EwbNo` comes as a number in one and a string in the other); to be confirmed on NIC's sandbox |
| An e-way bill generated on the e-way bill portal, not from the IRN, is not given back by the IRN (4005) | Recording such an e-way bill on its print instead of refusing it | GSP documentation (ClearTax: an e-way bill's state is fetched only for one generated through them with the IRN); to be confirmed on NIC's sandbox (check 5 below) |
| E-way bill numbers have 12 digits, and 14 for those generated from 1 January 2027; no check digit or inner structure is published | Reading an e-way bill number entered by hand (`EwayBillEntries.Number`; `long` holds both) | GSTN advisory 687 of 4 November 2026, as reported (its own text could not be fetched from this session) |
| Since 1 January 2025 an e-way bill is generated only for a document at most 180 days old (820, 4043 through the e-invoice API) and extended to at most 360 days after its generation (821) | Refusing an e-way bill entered by hand that the portal could not have generated | GSTN advisory of 17 December 2024, as reported |

`IrpAnswers.Irn` reads an IRN's details whoever passed them on: a live IRN needs its acknowledgement and signed QR code,
while a cancelled one is read for its state alone, since the portal may give it without them.

**What a failed call means.** `IrpError.Unreachable` is a call that got no usable answer (a timeout, a broken
connection, an answer that could not be read or decrypted): the portal may have done what was asked. Billing asks again
where the portal makes that safe (generation, through 2150) and reads back what the portal holds where it does not: the
IRN after a cancellation, and the IRN's e-way bill after an e-way bill request, whose second asking the portal refuses
(4002); it never takes an unanswered call for nothing done. `IrpError.NotConnected` is a connection that cannot be used
(switched off, credentials missing). Anything else is the portal's refusal, in its own code and words; Billing does not
repeat a refused request, but still reads back a refused cancellation or e-way bill request, since the portal refuses
to cancel an IRN it already cancelled and to make a second e-way bill.

**Practising the failures.** The simulator's ledger takes faults (`SimulatorIrpLedger.Fail`) on the next calls of an
operation (`SimulatorIrpOperations`: `irn.generate`, `irn.cancel`, `irn.get`, `ewaybill.generate`, `ewaybill.get`), for
one IRN or for any: the portal does what was asked and loses its answer (`LoseAnswer`), or is not reached and does
nothing (`Down`). Each failed call is in the integration log as the real portal's would be. The integration tests drive
the lost answers end to end with them (`EInvoiceRegisterTests`; e-way bills in `GstComplianceTests`).

**Not yet confirmed on NIC's sandbox.** The rows sourced to GSP documentation are GSPs' accounts of NIC's API, not NIC's
own: its pages and sandbox (`einv-apisandbox.nic.in`) could not be reached when they were written, and the sandbox needs
the hospital's credentials. For the e-way bill read-back, run these against the sandbox with an invoice of goods, and
move each row's source to NIC once it holds:
1. Generate the e-way bill from the IRN, then GET `…/ewaybill/irn/{irn}`: the fields above, `Status` `ACT`, the dates as
   `yyyy-MM-dd HH:mm:ss` India time, and whether `Data` comes under the session key like the other answers.
2. Generate again: 4002, and whether that refusal itself names the e-way bill (HC360 reads it back either way).
3. GET for an IRN without an e-way bill: 4005.
4. Cancel the e-way bill on the e-way bill portal, then GET: `CNL`; then whether the IRN gives a second e-way bill, and
   which of the two GET answers with afterwards (HC360 records only an `ACT` one).
5. Generate an e-way bill on the e-way bill portal for the same document, not from the IRN: whether GET by IRN finds it,
   and what generating from the IRN then answers.
6. How long after its generation GET still answers (an IRN's own details are given for about three days).

### PACS (INT-PACS)

PACS work has three parts: searches and images over DICOMweb (`DicomWebPacsProvider`, behind `IPacsClient`), which
Diagnostics uses to link studies and to show their images; the viewer launch link; and the DICOM modality worklist
server, which modalities query over DICOM. Diagnostics owns the rules about studies: see the radiology section of
[diagnostics.md](diagnostics.md).

#### Searches (QIDO-RS)

* **Studies**: `GET {qidoUrl}/studies?StudyInstanceUID&AccessionNumber&PatientID&StudyDate=from-to&ModalitiesInStudy`
  with `includefield` for description, series and object counts, modalities and timezone offset, and `limit` (at most
  500). DICOM wildcards `*` and `?` and control characters are stripped and values are cut at 64 characters, so one
  lookup can never scan the whole archive.
* **Series of a study**: `studies/{study}/series` with description, body part and object count.
* **Objects of a series**: `studies/{study}/series/{series}/instances` with frames, rows, columns and instance number,
  read in pages of 500 up to 2000 objects, returned in instance-number order.
* DICOM JSON is parsed by tag: PN `SHARMA^RAVI` becomes "SHARMA RAVI", IS values may arrive as numbers or strings,
  and date and time are read with offset `00080201` or the PACS zone.
* Authentication is none, basic or bearer. Accept is `application/dicom+json`, then `application/json`.
* UIDs go into URL paths only after they pass the DICOM UID check (digits and dots, at most 64 characters). The router
  refuses any other value before a provider sees it.
* The integration log gets one line per search, with the query shape, the patient ID masked to its last four
  characters, and counts. Results hold patient names, so they are never logged.

#### Images (WADO-RS)

* **Rendered image**: `studies/{study}/series/{series}/instances/{object}/rendered`, or `…/frames/{n}/rendered` for
  one frame of a multi-frame object. **Series thumbnail**: `studies/{study}/series/{series}/thumbnail`.
  Each asks `viewport={size},{size}`, and Accept prefers `image/jpeg`, then `image/png`. The root is `wadoUrl`, or
  `qidoUrl` when that is empty.
* Only JPEG or PNG is passed on: the declared type must be `image/jpeg` (or `image/jpg`) or `image/png`, and the bytes
  must start with that format's signature. HTML error pages, multipart bodies and DICOM itself are refused.
* **Size limits**: 16 MB for a rendered image, 2 MB for a thumbnail. A declared length over the limit is refused before
  anything is read. An image of declared length is read straight into one array of that size and refused if it ends
  early or runs on; one of undeclared length grows a single buffer up to the limit. The filled part goes to the
  response without another copy.
* 404, 410 and 204 mean the image is not there; 400, 406, 415 and 501 mean the PACS does not offer that
  representation (thumbnails are optional in DICOMweb). Other statuses are failures. When the PACS gives no series
  thumbnail, Diagnostics renders the middle image of the series at 160 pixels instead.
* A viewer fetches hundreds of images, so image retrievals are written to the integration log only when they fail.
* The images reach the browser only through the server, never straight from PACS, so PACS credentials stay on the
  server. The endpoints are Diagnostics' `/api/v1/radiology/studies/{id}/images…`: they need `radiology.images.view`,
  pass the restricted-record guard, write the PHI access audit, answer `Cache-Control: no-store`, and accept only the
  series and object UIDs PACS lists for that study. The thumbnail and rendered-image endpoints use the
  `radiology-images` rate-limit policy: per person, 6 images fetched at once and 32 waiting, then 429.

#### Sending (STOW-RS)

Cardiology sends the DICOM files of echos and other studies that machines export (see *Cardiology to the PACS* in
[diagnostics.md](diagnostics.md)). `StoreAsync` takes the files and the patient and study they belong to
(`PacsStudyIdentity`); the router prepares each file (`DicomStow.Prepare`, fo-dicom) and the provider sends it.

* **Filed under HC360's patient and study.** A machine records whatever was typed at its console, often a name without
  the UHID, and its own study. HC360 writes Patient ID (the UHID), Patient's Name, Birth Date and Sex, Study Instance
  UID, Accession Number (left empty when HC360's is longer than DICOM's 16 characters) and Study Description over them,
  so the PACS files the object with the patient's other studies and the viewer link finds it. Values are cut to their
  DICOM lengths (64 characters for LO and each PN component group).
* **Nothing the machine recorded is lost.** The values replaced go in the object's Original Attributes Sequence
  (0400,0561; PS3.3 §C.12.1) with Modifying System `HC360`, reason `COERCE` and the time; an earlier entry (from another
  system) is kept. A value HC360 does not change is not listed.
* **Same object, same UID.** The SOP class and instance UIDs (and the series UID) are kept, so sending a file again
  replaces the same object in the PACS instead of adding a copy. A file without a SOP class or instance UID in the
  object, a DICOMDIR (a CD's index) or a file fo-dicom cannot read is not sent (`NotDicom`).
* **Character sets.** When a new value holds characters the object's character set cannot (a name in Devanagari in a
  Latin-1 or ASCII object), the object is changed to UTF-8 (`ISO_IR 192`); fo-dicom then writes all of its text,
  nested sequences included, in UTF-8. ASCII values never change the character set.
* **The request.** One object per request: `POST {stowUrl or qidoUrl}/studies` with
  `Content-Type: multipart/related; type="application/dicom"` and one `application/dicom` part, Accept
  `application/dicom+json`, and the PACS's sign-in. Sending has its own HTTP client with two minutes per file (a file is
  at most 25 MB); searches keep their 20 seconds. POST is never retried at the HTTP layer.
* **The answer.** 200 (and 204) is stored; 202 is stored with a warning. The DICOM JSON body is read for this object:
  in the Failed SOP Sequence (0008,1198) it is refused with the Failure Reason (0008,1197) in words (out of resources,
  SOP class not supported, does not match its SOP class, transfer syntax not supported, cannot understand); in the
  Referenced SOP Sequence (0008,1199) a Warning Reason (0008,1196) is passed on. Failure reason 0111 (the PACS already
  holds the object) counts as stored, and a failure in a 200 answer still refuses it. Without a body: 409, 400, 413 and
  415 are refusals; 401 and 403 (sign-in), 404, 405 and 501 (wrong address) and other statuses are failures, which
  sending again may get past.
* **Log.** One `stow` line per object, with its SOP instance UID, its size and the HTTP status, and the reason when it
  was not stored. The patient's details are never logged.
* **Where it went.** `StoreDestinationAsync` gives the provider and the STOW-RS root, for example
  `dicomweb http://orthanc:8042/dicom-web`, or `simulator`. Cardiology keeps it with each outcome, so an object stored
  in the simulator while training, or in the PACS used before, is not taken as held by the PACS set up now. URLs cannot
  carry credentials, so neither does this.

#### Viewer launch

* `BuildViewerUrl` fills `viewerUrlTemplate` with URL-encoded values and returns only http(s) URLs. A template must
  name the study with `{studyUid}`, `{accession}` or both, and gets no link when a value it needs is missing. It works
  even while the integration is disabled.
* Diagnostics decides when to offer it. Once a study is linked, the template gets the study UID and the accession
  number. Before that, the server first asks PACS for the study and offers the link only when PACS holds exactly one
  study under the accession, with the patient's UHID as its patient ID; a template with only `{accession}` is then
  enough. An accession number longer than DICOM's 16 characters cannot reach PACS, so a template with only
  `{accession}` gets `pacs.accession_too_long`.

#### Simulator

`"provider": "simulator"` answers every accession-number or study-UID query with one study, held under the patient ID
HC360 expects (the query's `ExpectedPatientId`, which real PACS never receive), with three series: a localiser (one
image), an image series (eight images) and a cine loop (one object of twelve frames, without a series thumbnail).
Images are generated PNGs. UIDs are derived from the accession number or study UID, so they stay the same. Objects sent
to it (STOW-RS) are prepared as for a real PACS and taken as stored; they are not kept.

#### Modality worklist server (DICOM MWL SCP)

Modalities (CT, MR, X-ray, ultrasound, mammography, fluoroscopy) ask HC360 over DICOM for the studies they are to do,
and get the patient's details, the accession number and the study UID HC360 assigned at ordering, so nobody types
them at the console and the images reach PACS under the right study. The server is built on **fo-dicom** 5
(`ModalityWorklistService`, `ModalityWorklistGateway`, `ModalityWorklistHostedService`).

* **Settings**: one global row, `integrations.mwl` (table above), edited in Administration › Integrations › Modality
  worklist. It is off until turned on. Each modality on the allow-list has its own **calling AE title** (1–16
  letters, digits, inner spaces, `.`, `-` or `_`; case does not matter), at least one **IP address**, the **facility**
  whose studies it sees (by facility code; may be left out when there is one facility) and the **kinds of study** it
  does (`CR` or `DX` for X-ray, `CT`, `MR`, `US`, `MG`, `RF`; `XR` is read as `CR`). An entry that cannot be used is
  left out and its reason is listed on the dashboard; the rest still work. Two entries with the same AE title, or a
  modality with the server's own AE title, are refused.
* **Listener**: `ModalityWorklistHostedService` runs only where `PlatformOptions.RunsJobs` is true. Every minute it
  reads the settings. An allow-list change applies at once; a change of address, port, AE title or association limit
  restarts the listener; turning it off stops it; a port that could not be opened is tried again the next minute.
* **Who may speak**:
  * A connection from an address no listed modality has is closed before anything is read.
  * An association must call the server's AE title, from a listed AE title and one of its addresses. Others are
    refused (called or calling AE title not recognised) and the connection is closed two seconds later.
  * Associations beyond `maxAssociations` are refused as a temporary local limit. An association idle for
    `idleTimeoutSeconds`, while no query is being answered, is closed.
  * The server's own AE title from this machine is accepted for C-ECHO only: that is the administrator's test.
  * Every C-FIND checks the modality again against the settings in force. A modality removed from the list or from
    that address meanwhile gets "unable to process" and its connection is closed; one moved to another facility reads
    that facility's worklist from its next query.
* **Services**: Verification (C-ECHO) and Modality Worklist Information Model – FIND (C-FIND), Explicit or Implicit VR
  Little Endian. Nothing else is accepted.
* **Entries offered**: the modality's facility's imaging studies that are ordered, scheduled, arrived or started, of the
  kinds of study the modality does, whose step starts from today minus `daysBack` to today plus `daysAhead` (hospital
  time). The step starts at arrival, else at the appointment, else when the study was ordered. A study with a station
  assigned goes only to that station; one without goes to every station.
* **Matching keys**:
  * Patient's Name: wildcards `*` and `?`, without regard to case, ignoring empty trailing components; a key without
    `^` or wildcards also finds the family name alone, as staff type "SHARMA" at the console.
  * Patient ID, Accession Number and Requested Procedure ID: exact or with wildcards. An accession number longer than
    16 characters is matched only by an empty or `*` key.
  * Modality: `CR` and `DX` stand for each other. Scheduled Station AE Title: wildcards; entries without a station
    match.
  * Scheduled Procedure Step Start Date and Time: one value or a range; the time range applies to each day.
  * Other keys are not used for matching; they come back empty.
* **Paging and the cap**: the database filters on the facility, kinds of study, days, start times of each day,
  station, the patient ID and accession number with their wildcards, and the literal start of the family name. Entries
  nearest to now come first. The server reads page after page until `maxResults` entries match every key, at most 5000
  entries for one query, so entries the database cannot rule out never push matching ones out of the answer. When more
  entries match than `maxResults`, the first `maxResults` are sent and the integration log line says the answer was cut
  short.
* **Answers**: each entry holds exactly the attributes the modality asked for (plus Specific Character Set), the ones
  HC360 knows filled, the rest empty. Patient name as `FAMILY^GIVEN^MIDDLE` (a patient registered without a surname
  goes whole in the family component; a name over 64 characters loses the middle, then the given name), UHID as
  Patient ID, birth date, sex, the accession number, Requested Procedure ID and Scheduled Procedure Step ID (the
  accession number, or for one longer than 16 characters a 16-character code made from the study's id), the Study
  Instance UID (`2.25.…`), the step's modality, station, start date and time, status (SCHEDULED, ARRIVED or STARTED),
  room, description, body part, referring doctor, priority (STAT, HIGH or ROUTINE), and the placer and filler order
  numbers. An accession number longer than 16 characters is never cut: it is sent empty and in full as the Filler Order
  Number, and the images are linked by study UID instead. A value that does not fit its DICOM type is left out, never
  shortened. The step's modality is the X-ray code the modality uses (a DR room sees DX, a CR reader sees CR).
* **Audit and logs**: before anything is sent, one PHI access audit entry (`worklist.queried`) records who asked, from
  where, the facility and how many entries went; if it cannot be written, nothing is sent ("unable to process"). One
  integration-log line per C-FIND records the query shape with the patient name as `***` and the patient ID masked to
  its last four characters, and the number of entries. fo-dicom's dataset and PDU logging are off, and its own
  per-association lines are logged at Debug. Exception messages are not logged, only their type, because they can
  quote patient data.
* **Refusals**: every refused connection, association or query is counted on the dashboard and logged at Debug. A
  warning and an integration-log line are written at most once per ten minutes for each kind of refusal and network
  (/24 for IPv4, /64 for IPv6), with the number left out since. Past 1000 networks, refusals are throttled by kind
  alone. So a scan of the hospital network cannot flood either log.
* **Status and test**: the dashboard shows the listener (state, open associations, answered and refused counts, last
  error). `POST /api/v1/admin/integrations/mwl/test` sends a C-ECHO from the server to itself. With several servers
  (SCAL-01) the worklist server runs on the node that runs the jobs, which answers no requests: it shares its status
  with the analysers' (`LabStatusBoard`, see Laboratory analysers), so the dashboard on an API node shows it, and the
  test there reports it (the error it failed with, not started yet, or listening as which AE title on which port)
  instead of an echo, which only that node can send. When no node that runs the jobs reports at all (System health
  knows), the test says so, rather than that the worklist server starts within a minute.

### Laboratory analysers (INT-LAB)

Analysers send results to HC360, ask it which tests to run on a tube (host query), and are sent orders without asking
(order download). The analyser's protocol always runs on the server, whichever way the analyser is connected.

* **Setting up an analyser.** The analyser itself (code, name, bench, protocol HL7 or ASTM, Bidirectional, active) is
  registered in Lab setup › Analysers (Diagnostics). Its connection is set up on the same screen (Connection), which
  saves it in `integrations.lab.instruments` through `/api/v1/integrations/lab/connections`. The protocol is always
  taken from Lab setup. The laboratory gateway as a whole is switched on in Administration › Integrations ›
  Laboratory equipment (`integrations.lab.enabled`). Changes apply within a minute.
* **Bidirectional is the one switch.** Host queries and order download are on exactly when the analyser is active and
  Bidirectional in Lab setup. Otherwise a host query is acknowledged and answered with nothing (ASTM), or answered
  `QAK|…|AR` (HL7), and no orders are queued for it. The retired per-connection `"hostQuery": false` still keeps both
  off for a connection that carries it; saving the connection in Lab setup removes it, and the connection list flags
  it until then.
* **Facilities.** Analyser codes are unique across facilities, so the gateway finds an analyser by its code. Lab
  setup › Analysers › Connection shows and edits only the signed-in facility's analysers and lab agents (an account
  with no facility sees all). A serial analyser can only be relayed by a lab agent enrolled at its own facility.
  Results, host queries and orders only ever reach tubes of the analyser's own facility.

#### Network analysers (transport `Tcp`)

`LabGatewayHostedService` runs only where `PlatformOptions.RunsJobs` is true. Every minute it reconciles one TCP
listener per enabled network analyser with the settings: it starts new listeners, restarts changed ones, stops
removed ones and retries ports that could not be bound.

* An analyser connects without signing in, so its address is the only check. A connection needs at least one
  address in `allowedIps` (Lab setup does not save one without), and connections from anywhere else are closed at
  once. Use the analyser's fixed IP. A connection saved without an address before one was required takes any address:
  the gateway logs a warning when it starts listening, and Lab setup › Analysers shows it as *Open to any device*.
* At most `maxConnectionsPerInstrument` connections are served at a time.
* Idle connections close after `idleTimeoutSeconds`.
* A port the HC360 server uses itself (HTTPS, the HTTP redirect, mDNS 5353) is refused, and two analysers cannot share
  a port.
* The Windows firewall must allow the port (`Install-HC360Server.ps1 -LabPorts … -LabAnalyserAddresses …`).

#### Serial analysers through a lab agent (transport `Serial`)

An analyser with an RS-232 port is cabled to a Windows PC in the lab that runs the **HC360 lab agent** (`src/agent`,
`HC360LabAgent.exe`, Windows service `HC360LabAgent`). It is a separate program from HC360 Desktop, because analysers
run day and night and HC360 Desktop closes when its user signs out. Installing and enrolling it is described in
[DEPLOYMENT.md](../deployment/DEPLOYMENT.md#lab-analysers).

* **Enrolment.** The agent is an enrolled device of kind `LabAgent` ("Lab analyser agent" in Administration ›
  Devices), with a one-time code like HC360 Desktop. Its device secret is protected with machine DPAPI on the lab PC.
  A lab agent's credential is accepted only by the lab agent endpoints and the backup witness's report (below): it
  never counts as an enrolled workstation for sign-in, and the desktop heartbeat refuses it.
* **Pinned CA.** Enrolment requires the hospital CA fingerprint (there is nobody at a service to confirm one). Every
  call the agent makes, the relay included, accepts only a server certificate that chains to exactly that CA
  (intermediates the server sends are used), is for a TLS server (serverAuth) and names the host the agent contacts.
* **Heartbeat.** Every minute the agent calls `POST /api/v1/integrations/lab/agent/heartbeat` with its version and the
  state of each COM port it was asked to open (open, or the Windows error). The answer lists its analysers and their
  port settings (COM port, baud rate, data bits, parity, stop bits, handshake, DTR, RTS). The agent starts, restarts or
  stops relays to match and leaves working lines alone.
* **Relay.** For each analyser the agent opens the COM port and a WebSocket to
  `/api/v1/integrations/lab/agent/relay/{code}` (sub-protocol `hc360.lab-relay.v1`, keep-alive pings every 15 s). Binary
  messages carry the serial line's bytes both ways; a text message ends the relay as a protocol error. The server runs
  the same protocol session on the relay as on a TCP socket, and a relayed line never times out as idle. The agent
  never answers the analyser itself, and bytes read while no relay is open are dropped (E1381's timers make the
  analyser send again).
* **Checks.** Every agent request carries `X-Device-Id` and `X-Device-Key` and uses the `device` rate limit. An agent
  that is not enrolled, is revoked, or is another kind of device gets 401; an analyser not assigned to that agent gets
  404; with the gateway off the relay answers 503. One relay per analyser: a new one replaces the old. Every minute the
  server checks again that the agent is enrolled and the analyser is still assigned to it, unchanged.
* **Ending a relay.** The server sends a WebSocket close frame that says why (replaced by a newer relay, agent
  revoked, analyser no longer assigned, its settings changed, gateway switched off, server stopping), waits up to 5 s
  for the agent's reply, then closes the connection. The agent logs the reason and connects again after a wait that
  grows to a minute.
* **Logging.** The agent logs ports, connections and byte counts, never the bytes. Warnings and errors go to the
  Windows Application log (source *HyFib HC360 Lab Agent*).
* **Backup witness** (SRS BKS-04 to BKS-07). Where the backups' second copy is the hospital's OneDrive folder, the same
  service, once its installer is given `-BackupSyncedFolder` and `-BackupVaultDir`, checks every file of the backups
  OneDrive brings to the lab PC against the manifest the server wrote, and keeps the newest whole ones in a vault
  outside OneDrive, within a quota (DEPLOYMENT.md section 8, *Backups in the hospital's OneDrive folder*). Every hour it
  reports what it found to `POST /api/v1/devices/backup-witness` (in Platform, `BackupWitness`), with the same
  credential headers and the `device` rate limit; the answer, `{ keepDays }`, is how long the vault may keep a backup,
  the server's own backup period. It never touches the relays, and a report that cannot be sent is sent again every
  five minutes until the next pass.

#### HL7 v2 over MLLP

Messages are framed `0x0B … 0x1C 0x0D`. Every message the analyser sends gets exactly one framed answer, and
acknowledgements are never acknowledged in turn.

* **Results**: ORU^R01/R30/R32 and OUL^R21–R24.
  * Samples are identified by `sampleIdFields`, default SPM-2, SAC-3, OBR-3, OBR-2. Results of an order with none of
    them go to the LIS under no sample id, which keeps them for the lab to assign.
  * The patient of the PID before an order goes with its results, for the LIS to check against the tube's patient
    (*Patient identity check* in [diagnostics.md](diagnostics.md)): from PID-3, the id whose assigning authority is
    `HC360` (as HC360's 2.5.1 orders send the UHID), else a medical record number (type `MR`) no other authority
    assigned, else the only id when it names neither, never another authority's id or one of several bare ones; from
    PID-5, the family, given and further given names (not the prefix, suffix or degree). A PID field listed in
    `sampleIdFields` holds the analyser's sample id and is not read as the patient's. A sample sent under two patients
    goes to the LIS as two messages. A message without a PID, or with an empty one, carries no patient.
  * OBX handling:
    * NM, ST and TX values are read as text.
    * CE, CWE and CNE use the coded value's text.
    * SN is joined, for example `<5` or `1:160`.
    * ED, RP and AD values are skipped, whatever their status.
    * An OBX whose OBX-11 is `D` (deleted) or `W` (posted in error) is passed on as the analyser withdrawing its result,
      and one with `X` as a result it could not obtain; neither needs a value. See *Withdrawn results and results not
      obtained* in [diagnostics.md](diagnostics.md#analyser-interface) for what the LIS does with them.
    * The unit (OBX-6), the abnormal flags (OBX-8) and the result status (OBX-11: F final, P preliminary, C
      correction…) go with the value, and the NTE segments straight after an OBX are its comment.
  * Results are timed from OBX-14, falling back to OBR-7 and then MSH-7, interpreted in the lab's zone.
  * Acknowledgements: `MSA|AA` once the LIS has stored the results, on the sample's tests or among its unmatched
    results; `MSA|AE` when it could not store them (the LIS away, the analyser not in Lab setup), so the analyser keeps
    and resends them; `MSA|AR` for other message types or text that cannot be read. The ACK swaps sender and receiver
    and echoes the version.
* **Host query**:
  * `QBP^Q11` (HL7 2.5, IHE LAW): the sample is QPD-3, else QPD-4. The answer is `RSP^K11` with MSA, QAK (the query
    tag; `OK` with orders, `NF` without, `AR` when host queries are off, `AE` when the LIS cannot answer), the QPD
    echoed, then the patient and one order group per test.
  * `QRY^Q02` (HL7 2.3.1): the sample is QRD-8. The answer is `QCK^Q02` (MSA, and QAK with QRD-4 as the tag); the
    orders found then follow on the connection as order messages.
* **Orders** are sent in the connection's `orderMessage`: `OML^O21` (HL7 2.5.1, the default) or `ORM^O01` (2.3.1, also
  chosen for an analyser that writes 2.3 in MSH-12). PID with the UHID and the patient, then per test ORC (`NW` new,
  `CA` cancel; ORC-2 the barcode), a TQ1 with the priority (OBR-5 in 2.3.1), OBR (OBR-2 the barcode, OBR-4 the
  analyser's channel code, OBR-7 the collection time) and for 2.5.1 SPM (SPM-2 the barcode). Every value is escaped. One
  sample goes per message, each waiting up to 30 s for the analyser's acknowledgement before the next, and at most 10
  per quiet spell, so results never wait long behind a backlog.
* A message larger than `maxMessageKilobytes` closes the connection.

#### ASTM E1381/E1394

* **Link layer**: ENQ/ACK handshake, frame-number and checksum checks (NAK on error), a frame repeated after a lost
  ACK is acknowledged again without being applied twice, ETB continuation, frame numbers modulo 8. Frames up to 64 KB
  are accepted, since some analysers exceed E1381's 247 bytes.
* **Results**: the frame completing a message (the one with the L record) is ACKed **only after** the LIS stored the
  results, on the sample's tests or, when they cannot go on one (an unknown sample, a sample not in the lab), among its
  unmatched results for the lab to assign. If the LIS is unavailable or refuses the analyser, that frame is NAKed and
  the analyser retransmits it, so a result is never acknowledged and then lost. An analyser that ends its message with
  EOT and no L record has had every frame acknowledged before the message can be stored, so it can no longer be
  refused: when the LIS cannot store it then, the message is kept on the server, in `lab\unstored` in the data folder
  (`LabMessageSpool`), and tried again while the line is idle, at most once a minute, until it is stored. It is
  encrypted with a key derived from the original master key, which a key rotation never retires, so a message waiting
  through a rotation stays readable. A copy written whole but not yet renamed when the server stopped is recovered at
  the next start. System health is critical once one has waited five minutes (`lab.results_kept`): its results
  are not on the samples yet. Records H/P/O/R/C/L use the delimiters
  from the header. The sample comes from O.3, falling back to O.4; results under an order record with neither, or with
  no order record, go to the LIS under no sample id rather than being dropped. Results with status `I` (pending on the
  analyser) are skipped. `X` (the test could not be done) is passed on as a result not obtained, which needs no value;
  see *Withdrawn results and results not obtained* in [diagnostics.md](diagnostics.md#analyser-interface) for what the
  LIS does with it. `W` is passed on as a value: in ASTM it only warns that the value's validity is questionable,
  whereas in HL7 it withdraws the result. Each result passed on carries its unit (R.5), abnormal flags (R.7) and status
  (R.9: F final, P preliminary, C correction…), and the C records after an R record are its comment. The patient of the
  P record before them goes with them, for the LIS to check against the tube's (*Patient identity check* in
  [diagnostics.md](diagnostics.md)): the first of P.3 (where HC360's orders put the UHID), P.4 and P.5 the analyser
  filled, and P.6 (last, first and middle name). A sample sent under two P records' patients goes to the LIS as two
  messages; an empty P record, or none, carries no patient.
* **Size limit**: once a message passes `maxMessageKilobytes`, the transfer is refused as a whole: that frame and every
  later one are NAKed until the analyser gives up with EOT, and nothing of it is stored, not even frames already
  acknowledged. The rejection is logged without the message.
* **Host query**: Q records ask the LIS through `GetOrderForSampleAsync`. HC360 answers after the analyser's EOT with
  H, then P and O records (O.5 `^^^code` repeats, O.26 `Q`) and `L|1|F`, or `L|1|I` when there are no orders.
* **Orders** (order download): H, then a P and an O record per sample (P.3 the UHID, O.6 priority `S`, `A` or `R`, O.12
  the action `N` new, `A` add for a rerun, `C` cancel, O.26 `O`) and `L|1|N`, at most 10 samples per message, sent while
  the line is idle.
* **Sending and contention** (E1381): HC360 bids with ENQ. If the analyser bids at the same moment, the instrument has
  priority: HC360 does not answer the colliding ENQ, answers the analyser's next ENQ and receives its message, and bids
  again no sooner than 20 s after the contention. After a NAK (busy) it bids again no sooner than 10 s later. While it
  waits it keeps listening, so the analyser can send at any time. After three refused bids the send is given up (EOT).
  NAKed frames are retransmitted up to six times. A receiver interrupt (EOT instead of ACK) acknowledges the frame, and
  the rest of the message is still sent so the analyser never holds half an order.
* **Dialects** (`astmDialect`, *Analyser model* in Lab setup › Analysers › Connection): an ASTM analyser whose model
  departs from E1394 is named on its connection, and the gateway follows that model. With none (the default) the rules
  above apply as written. An unknown name is refused on save and read as E1394 if stored.
  * **HORIBA Yumizen C150** (`YumizenC150`, clinical chemistry; HORIBA's *LIS Communication Protocol* for the C150).
    It connects to HC360 as a network client (*Server IP* and *Port* in its Maintenance › Parameter settings) or over
    RS-232 (9600 8N1 by default). Its glucose channel, `GLU`, serves every glucose test, the glucose challenge test
    (LAB-GCT) included: each timed one is drawn into its own tube, so the result goes on the test its tube was drawn for. It writes `H|\^&` but repeats with a backtick (`Q|1|^S1`S2`, `^^^GLU`^^^UREA`), so
    the backtick is the repeat delimiter both ways, and HC360 writes `H|`^&`. Its *Patient ID* (P.3) is the id it keys a
    sample by: it asks for orders by it and uploads results as H, P, R… L **without an O record**, so HC360 sends the
    tube's barcode in P.3 (not the UHID) and reads the sample from P.3 when no O record names one; the patient is then
    named by P.6 (and P.4/P.5 if sent), never by P.3. Lab staff therefore type or scan the tube's barcode as the
    analyser's Patient ID: the 10-digit tube number ending in its check digit, which a lab without barcodes writes on the tube. Its result records sit one field to the right of E1394 from R.7 on (flags R.8, status R.10,
    completion time R.14), as the result frames in the manual show (their checksums match their bytes); a record in
    the manual's table layout (status R.9) is still read. HC360 sends it a 14-digit date of birth (an 8-digit one shows
    "Invalid DateTime"), the name cut to 30 characters, O.16 always (`SERUM`, `PLASMA`, `URINE`, `CSF` or `BLOOD`;
    `SERUM` when unknown, and any other specimen as HC360 names it, for the analyser to refuse), O.26 `O` also in a query
    answer, H.13 `E 1394-97`, and `L|1|N` in every message. The header time is read from H.13 when it holds a full
    timestamp (any analyser).
  * **HORIBA Yumizen H500 / H500E** (`YumizenH500`, OT and CT, haematology with ESR; HORIBA's *Output Format for Host
    Connection*, RAA085BEN, software 4.0.x). Use its **ASTM** format: over RS-232 (38400 baud 8N1 by default, through a
    lab agent) or the network, where it connects to HC360's port (*Host Settings* in Settings › System › General
    Communication › Host). Its HL7 format needs `OML^O33` orders on a second socket, which HC360 does not send. It is
    ordered by panel: O.5 is `^^^CBC`, `^^^DIF` (which also measures the CBC) or `^^^ESR`, and any other test name
    makes it refuse the order, so HC360 turns the channels pending on the tube into panels (DIF when a differential
    parameter such as LYM# or NEU% is pending, else CBC; ESR when ESR is), while each result still comes back under its
    parameter (R.3 `^^^WBC^6690-2`, the channel code being the 4th component). HC360's catalogue maps the CBC's analytes
    to the analyser's parameter codes (WBC, RBC, HGB, HCT, MCV, MCH, MCHC, RDW-CV, RDW-SD, PLT, MPV, PCT, PDW, P-LCR,
    LYM#/%, MON#/%, NEU#/%, EOS#/%, BAS#/%, IMG#/%, and ESR on LAB-ESR), so every one of them is on the report (see *The
    Yumizen H500's parameters* in [diagnostics.md](diagnostics.md)); its research-use parameters (ALY#/%, LIC#/%, MIC,
    MAC…) and P-LCC are on none, listed in Lab setup among the channels no test maps. Its units `1E03/mm3`, `1E06/mm3`
    and `µm3` read as 10³/µL, 10⁶/µL and fL. It takes orders
    **only in answer to its own query** and ignores any other, so no orders are sent unasked (queued ones are closed as
    skipped with that reason), and a queried sample with nothing pending is answered with an empty order (`P|1|`,
    `O|1|id||^^^|||||||N||||||||||||||Y`), exactly as its manual does. The answer's H.5 is a copy of the query's H.10,
    H.13 is `LIS2-A2`, O.6 is `R` or `S` (urgent goes as stat), O.16 is `BLOOD`, the name is cut to 20 characters and
    the sample id must fit its 16 (HC360's tube numbers have 10 digits, which a lab without barcodes writes on the tube
    and types as the sample id). QC and technician runs (H.12 `Q` or `D`) and control samples (O.16 `CONTROL`) are
    acknowledged but not stored as patient results; R.4 `---` (no result) and `+++` (beyond the reportable range) are
    passed on as results not obtained with that note; R.7 flags (`L`, `H`, `LL`, `HH`, `<`, `>`, `A`, `N`) and R.9
    `W` (suspect) pass as sent. Its text is UTF-8 (the default for this model unless the connection names an
    encoding), with control characters escaped as `&Xhhhh&`, which HC360 decodes for every ASTM analyser. Alarms sent
    after a result record become that result's comment; curves and matrices (M records) and run-level alarms are not
    stored.

#### Order download

* **What is sent.** Diagnostics asks for orders in the same transaction as the change that causes them (see
  [diagnostics.md](diagnostics.md#analyser-interface)): a tube received in the lab (`New`), a reopened result (`Rerun`),
  a cancelled test or a rejected tube (`Cancel`). It writes one `lab.analyser.order` outbox message naming the active
  bidirectional analysers of the tube's facility that run its tests, with their channel codes.
* **Queue.** `LabOrderOutboxHandler` adds one `integrations.lab_order_downloads` row per analyser, in the transaction
  that commits the message as delivered (each message has its own); a redelivered message adds nothing. It is on the
  outbox's local lane, so an internet outage never holds an order up. Rows hold the barcode and channel codes, never patient data. They
  wait until the analyser is connected and its line is quiet (looked for every 3 s).
* **Built when sent.** The order is built from the LIS when its turn comes (`GetOrderToSendAsync`), so a test
  cancelled or resulted in the meantime is not sent. A row with nothing left to send is closed as `Skipped` with the
  reason, and so are all of an analyser's rows when it is no longer active and bidirectional. A cancellation is sent
  only to an analyser that was sent the sample.
* **Claims.** A session claims the rows it sends for 2 minutes under a claim id of its own, and extends the claim every
  30 s for as long as the send takes (bids, back-offs, the analyser's own messages in between). Only the holder of the
  claim records the outcome, so a claim that lapsed (a crashed session) never lets two sessions record the same order.
* **Retries.** A refused send is tried again after 30 s, 1, 2, 4 and 8 minutes, then every 10 minutes, at most 10
  times (`Failed`). Rows not sent within 72 hours expire (`Expired`); finished rows are deleted after 30 days. The
  hourly housekeeping runs in `LabGatewayHostedService`.

#### LIS bridge, status and logging

* Every message gets its own DI scope and resolves `IInstrumentResultSink`, which the Diagnostics module implements.
  If no sink is registered, results are refused (AE or NAK) and logged, never dropped silently.
* Each sample of a message is stored whole or not at all, in a DI scope (so a `DbContext`) of its own. A sample that
  fails, even inside `SaveChanges`, stores nothing and is reported as `<sample>: could not be stored`, while the
  message's other samples are stored; the message is refused, so the analyser sends it again, and on that resend the
  stored samples change nothing and the failed one is stored.
* Raw messages, host queries and orders sent are written to the integration log only after `LabPhiMasking` has removed
  names, dates of birth, addresses and phones and cut identifiers to their last four characters. Relay log rows hold the
  agent, the line settings and byte counts.
* Live status per analyser (listening, connected through its agent, waiting for its agent, COM port problem, failed,
  training; connections, accepted and refused counts, last error, orders waiting) appears on the integration dashboard
  and in Lab setup › Analysers. Administration › Integrations › Test reports how many network analysers are listening,
  serial analysers connected and training analysers ready, and which are not working. With several servers (SCAL-01)
  each knows a part: the node that runs the jobs listens for the network analysers, and a lab agent's relay and
  heartbeats reach whichever API node the proxy chose. Each writes its part (`LabGatewayState`, and on the node that
  runs the jobs its worklist server's, `ModalityWorklistState`) to
  `integrations.lab_gateway_nodes` within seconds of a change and every minute (`LabStatusSharing`), and every server
  shows them together (`LabStatusBoard`): a relay's or its agent's state over the gateway's, the latest of two that say
  as much, every server's counts. A server's part ends three minutes after it last wrote it, by the database's clock
  so that servers whose clocks differ agree on it, and it removes it as it stops. A single Server Node keeps it in memory only.

#### Training analyser (transport `Simulator`)

The lab's simulator: an analyser in Lab setup whose connection is *Training analyser (simulator)*. Nothing connects to
it, so the lab can practise without an analyser. Code: `Features/LabConnections/LabTrainingAnalyser.cs`.

* **Sending results.** In Lab setup › Analysers, *Send results* (needs `integrations.lab.connections`) takes a received
  sample's barcode and lists the analyser's channel codes the sample still needs (the same answer as a host query,
  `IInstrumentResultSink.GetOrderForSampleAsync`). Someone enters the values, and HC360 writes the message the analyser
  would send: an ORU^R01 (HL7 2.5.1, the barcode in OBR-2, OBR-3 and SPM-2, each result final in OBX-11 and timed in
  OBX-14) or an ASTM E1394 message (the barcode in O.3, each result final in R.9), per the analyser's protocol in Lab
  setup.
* **The same path.** The message is read back with the gateway's own mappers (`Hl7ResultMapper`, honouring the
  analyser's sample-id fields, or `AstmMessageMapper`) and handed to the LIS through `ILabMessageProcessor`. So results
  are matched by channel code, auto-validated, delta-checked and held by QC lockout as a real analyser's are, and are
  logged (provider `simulator:<code>`) and counted on the dashboard.
* **Limits.** Only a training or test server has a training analyser (otherwise 422 `lab.training_server`): on a
  hospital's live server, results typed in would be patients' results no analyser measured. Only an analyser whose
  connection is `Simulator` takes results from the screen (otherwise 422
  `lab.not_training_analyser`), with the gateway on, the connection and the analyser switched on, at the user's own
  facility. Values and units cannot hold the characters analyser messages reserve (`| ^ ~ \ &`, line breaks); at most
  100 results a message. Use it only for training: the results are real results on the sample.

#### Device authentication

Each network connection says how its devices prove who they are before a message is read (`DeviceAuthentication`):
**SharedSecret** (the gateway sends `HC360-CHALLENGE <32 hex>`; the device, or its middleware box or serial-to-network
converter, answers `HC360-AUTH <key id> <HMAC-SHA256(secret, challenge) in hex>`; the gateway answers `HC360-OK` or
closes), **MutualTls** (a client certificate whose SHA-256 fingerprint is approved; the gateway serves its LAN
certificate, TLS 1.2 or 1.3), or **None** (the IP allow-list only: connections saved before this keep it until the lab
chooses). A serial connection may require its lab agent to be approved for it (**LabAgent**). A device not approved is
refused and listed in Lab setup › Analysers › Connection (at most 20 unknown devices per connection); someone who sets up
connections adds it (a shared-secret device is then given a key id and a secret, shown once), and someone else approves
it in Approvals (`lab.device`, the one who added it cannot). Revoking is immediate. The check lives in the connection
layer (`Laboratory/Devices/LabDeviceGate.cs`), before the HL7/ASTM session; nothing about results, QC or EQAS changed.
Endpoints: `GET/POST /api/v1/integrations/lab/devices`, `POST /api/v1/integrations/lab/devices/{id}/revoke`
(`integrations.lab.connections`). Tests: `LabDeviceAuthenticationTests` (IntegrationTests, over loopback TCP and TLS),
staff `modules/lab/setup/LabDevicesPanel.test.tsx`.

### Barcode labels (INT-BAR)

The server writes printer commands; it never prints. HC360 Desktop sends the commands to the workstation's label or
wristband printer (`printer.printRaw`). Each workstation keeps its own printers (see *Printers on this computer*
below); the facility only chooses, in `integrations.labels`, between those printers and the simulator. Code: `Labels/`
(canvas, writers, fonts, Code 128, QR sizing) and `Labels/Templates/`, endpoints and `LabelJobs` in
`Features/Labels/`.

**Log and health.** Every label request is traced in the integration log (integration `labels`): the kind of label
as the operation, the printer language as the provider, `n label(s) × copies, W × H mm at D dpi` as the request, and
the outcome, with the reason when a label is refused. What is on the labels is never logged. The integrations dashboard
takes Barcode labels' health from these rows, as for any integration.

**Simulator.** With `integrations.labels` `provider: "simulator"` (Administration › Integrations › Barcode labels),
nothing prints. `GET /api/v1/integrations/labels/mode` answers `LabelMode { simulator }` (cached a minute by the staff
app); the staff app still posts each job, for this computer's ZPL or TSPL printer if it has one and otherwise for
standard stock (50 × 25 mm labels, 25.4 × 279.4 mm bands, ZPL at 203 dpi). The server writes the commands as usual and
keeps them in the simulator inbox (channel `Labels`: the kind and size as the subject, the commands as the body), and
the staff app shows the label page in the print dialog instead of printing it silently.

**Typed labels.** Each kind of label has a template that lays out the same facts as the staff app's own label page, so
a label looks the same whichever way it is printed. The staff app sends the data; nothing is looked up here.

| Endpoint (`POST /api/v1/integrations/labels/…`) | Data (`LabelData.cs`) | What prints | Scanned value |
|---|---|---|---|
| `lab-tubes` | `LabTubeLabel { barcode, patientName, uhid, ageSex, accessionNumber, stat, tube, bench, tests[], collectedAt }` | Name and age/sex, UHID, STAT in white on black (or the accession number), the barcode and its number, tube and bench, the tests (`CBC, ESR +2` when they do not fit), collection time | Sample barcode (Code 128) |
| `wristbands` | `WristbandLabel { uhid, patientName, ageSex, admissionNumber, ward, bed, allergies }`, plus `code` (`Code128` or `QrCode`) for the request | Along the band: name, UHID and age/sex, admission number and ward / bed, the allergy mark, then the code | UHID (Code 128 or QR) |
| `dispensing` | `DispensingLabel { patientName, medicine, quantity, directions, batch, expiry, dispensedOn, hospital }` | Name, medicine and quantity, directions (up to two lines each), batch and expiry, hospital and date. On a short label the hospital gives way first, then the second line of the directions, then of the medicine; the expiry is never shortened | none |
| `blood-units` | `BloodUnitLabel { unitNumber, bloodGroup, component, volumeMl, cleared, expiresAt, storage }` | Group with POS or NEG in full, component and volume, TTI NON-REACTIVE, or QUARANTINE / NOT FOR ISSUE in white on black until cleared; the barcode and unit number, expiry, storage | Unit number (Code 128) |
| `cssd-packs` | `CssdPackLabel { packNumber, setName, method, sterileUntil }` | Set name, the barcode and pack number, method and use-by date, or NOT RELEASED in white on black while `sterileUntil` is null | Pack number (Code 128) |
| `asset-tags` | `AssetTagLabel { assetTag, assetName, hospital }` | Hospital, asset name, the barcode and tag | Asset tag (Code 128) |
| `pharmacy-tags` | `PharmacyTagLabel { barcode, medicine, batch, expiry, mrp, unit }` | Medicine, `B {batch}   Exp {Mon yyyy}`, `MRP Rs {mrp}/{unit}`, the barcode and its value. On a short label the MRP line gives way first, then the batch line; the barcode is never dropped | Item code and batch, `PCM500#AB1234` (Code 128) |
| `test` | `TestLabelRequest { printer, stock (Label or Wristband), computer }` | A frame 1 mm inside the edges, the printer as HC360 sees it (language, dpi, size), a sample barcode at real module width, the computer and time | `HC360-TEST` |

Each request carries `printer: LabelPrinterSetup { language, dpi, widthMm, heightMm }` and `copies` (1–10); the answer
is `LabelCommands { language, content, labels }`. At most 100 labels a request, 10 wristbands.

**Pharmacy tags.** A tag goes on a strip, bottle, box or shelf. Its barcode is the item code and the batch number
joined by `#` (`PCM500#AB1234`); item codes never hold a `#`, so the server splits the value unambiguously
(`BatchTag` in SupplyChain). A batch that cannot be coded (too long, or with `! > " \`) gets the item code alone. The
staff app prints tags from a posted goods receipt (Print tags) and from a batch on the stock screen (Tags), one per
batch with as many copies as needed, at most 100 labels a print. Scanning a tag:

* at the counter (`GET /api/v1/pharmacy/stock?search=PCM500%23AB1234`) finds the medicine by its exact code (and any
  item whose own barcode is the whole text, since a barcode may hold a `#`; that item gets no `scanned`) and answers
  `scanned: ScannedBatch { batchNumber, batchId, expiryDate, mrp, available, problem }`. The batch is the usable one
  of that number that expires first (the number matches whatever the case); otherwise `batchId` is null and `problem`
  says why: not in this store, blocked (with the reason), expired, or nothing left to sell. The counter adds the
  medicine with that batch, or warns.
* in the dispensing queue, the "Scan to check a medicine" box checks the strip or tag in hand against the prescription:
  a medicine not on it is warned about, and a tag's batch is picked for its line. Only an exact match counts (the tag's
  item, or the item whose code or barcode is the scan); a medicine that only matched on its name does not.

**Wristband allergy mark.** `GET /api/v1/inpatient/admissions/{id}/wristband` gives the chart's allergy status, and the
staff app passes it through as `allergies`:

* `Recorded` (active allergies on the chart): a black ALLERGY mark.
* `NoKnownAllergies` (a clinician recorded it): no mark.
* `NotRecorded` (nobody has recorded allergies or their absence): an outlined "ALLERGIES / NOT RECORDED" mark, black
  text in a frame, so a patient never assessed does not look like one with no known allergies.

A band is not reprinted by itself when allergies are recorded later; staff reprint it (see [inpatient.md](inpatient.md)).

**Printers and sizes.**

* Languages: `zpl` (ZPL II, Zebra and compatibles) and `tspl` (`tspl2` accepted; TSC and compatibles). Resolution 203
  or 300 dpi; positions are printer dots (8 per mm at 203 dpi, about 11.8 at 300 dpi).
* Label rolls: 25–110 mm wide, 15–100 mm tall. Wristband bands: 15–40 mm wide, 80–350 mm long. Sizes are to one
  decimal place. Wristband text and codes are turned a quarter turn so they read along the wrist.
* ZPL: one `^XA … ^XZ` per label with `^CI28`, `^PW`, `^LL` and `^PQ` for copies; text in font 0. TSPL: `SIZE`,
  `GAP 2 mm,0 mm`, then `CLS … PRINT 1,copies` per label; text in the dot fonts.
* **Code 128**: 1 to 48 printable ASCII characters (not `!`, `>`, `"` or `\`), code sets chosen for the shortest
  barcode. Every module is a whole number of dots, at least 0.19 mm and at most 0.5 mm, with quiet zones of ten
  modules, so barcodes scan. A value too long for the label is refused.
* **QR**: model 2, at most 400 bytes, the smallest version that fits. On a band each module is at least 0.33 mm, or
  the band is refused with "Use Code 128".
* **Text** is printed in the printer's own fonts, which cover printable ASCII only. Accents are dropped (José → Jose),
  typographic marks become ASCII (– → -, ° → deg, ₹ → Rs), white space collapses, and text too long for its line is
  shortened with "...". Letters with no ASCII form (Devanagari, say) cannot be printed this way.
* **Escaping**: in ZPL every field goes through `^FH`, with `^`, `~`, `_` and non-ASCII bytes written as `_hh`; in TSPL
  quotes are written as `\["]` and control characters dropped. Label data can never become a printer command.

**Refusals and the page fallback.** A label that does not fit its media answers 422 `labels.does_not_fit`, and text the
printer fonts cannot print answers 422 `labels.text_not_printable`, each with a message for staff. A request that
breaks the validation rules answers 400.

**How the staff app prints a label** (`printLabel` in `packages/core/src/print/labels.ts`, used through
`printLabelJob`):

1. It reads the workstation's printers from HC360 Desktop. Wristbands use the wristband printer, every other label the
   label printer.
2. For a ZPL or TSPL printer it posts the labels to the endpoint for their kind and sends the answer to the printer with
   `printer.printRaw`.
3. On `labels.text_not_printable`, or on a 400, it prints the label page (HTML) on the same printer through its Windows
   driver instead. Any other error (sign-in, permission, network, `labels.does_not_fit`) stops the print and is shown.
4. With a printer set to `driver`, it prints the label page silently on that printer. With no printer for the kind, or
   in a browser, it prints the page with the print dialog.

**General-purpose label.** `POST /api/v1/integrations/labels` (`ILabelPrinterService`) takes one value as Code 128 or
QR with up to six text lines of 80 characters: `PrintLabelRequest { value, symbology, textLines, widthMm, heightMm,
copies, language, dpi }` → `PrintLabelResponse { language, content, copies }`.

#### Printers on this computer

HC360 Desktop keeps each workstation's printers for every Windows account on it, in
`%ProgramData%\HyFib\HC360Desktop\Workstation\printers.json`. The staff app's screen is Printers on this computer
(`/workstation/printers`, in the user menu inside HC360 Desktop).

* **Roles.** `labels` and `wristbands` (each with a language `zpl`, `tspl` or `driver`, and for the first two the
  resolution and label or band size; wristbands also `code128` or `qr`), `receipts` (80 mm slips and token slips) and
  `documents` (A4 and A5). A page goes to the printer for its page size, silently; a role with no printer shows the
  print dialog, so nothing prints on whichever printer is the Windows default.
* **Who may change them.** Anyone may see the printers and print a test. Changing them needs
  `integrations.printers.setup`:
  1. `POST /api/v1/integrations/printers/changes/approval` checks the permission and the change and answers
     `PrinterChangeApproval { changedBy }`, the signed-in user's name. Nothing is recorded yet.
  2. HC360 Desktop saves the change (`printer.saveSetup`), with that name as "saved by".
  3. `POST /api/v1/integrations/printers/changes` records it in the audit trail as `workstation.printers_changed`, with
     each role's printer, language, resolution, size and the wristband code. A change HC360 Desktop refused is not
     recorded. If this call fails after the save, the screen says the printers were saved but not recorded.
* **What protects the setup.** HC360 Desktop cannot confirm the server's approval: it holds no user's sign-in and
  nothing the server signs, so `printer.saveSetup` saves what the staff app sends, and every Windows user on the
  computer may change `printers.json` (the installer gives Users modify rights so any logon can save). The "saved by"
  name is a note, not proof; the audit trail is the record. Where local users or scripts must not change the printers,
  IT sets them in the machine policy (`policy.json`, `printers` entry, see the deployment guide), which is read-only
  to users: HC360 then shows them and refuses changes.
* **Checked when read.** The saved file and the policy are checked like a save. A printer that is not installed any
  more, or not a valid setup, is not used (that kind of print shows the print dialog), and the screen says which and
  why.
* **Only installed printers.** `printer.printRaw` and `printer.printHtml` print only to printers installed on the
  workstation. A shared queue on another computer (`\\host\queue`) must be added in Windows first.
* **A paused or offline printer is not "printed".** Windows takes a job for a paused, offline or faulty printer and holds
  it, so once the job is accepted `printer.printHtml` reads the printer's queue (`PrinterStatus`) and answers
  `{status, printer, message}`: `printed`, or `queued_printer_paused`, `queued_printer_offline` (including "Use Printer
  Offline") or `queued_printer_needs_attention` (paper out or jammed, door open, no toner, error), with the message in
  words for the person. Those are not failures: the job waits in the Windows queue and prints once the printer is
  resumed or back, but the screen must not say "printed" (`printHtml` in the web core returns the outcome;
  `isQueuedBehindPrinter` tells a queued one). From the Windows print dialog the printer is the person's choice, and
  that printer's queue is read the same way. A queue that cannot be read is treated as ready, never as a fault. An older HC360 Desktop answers nothing, which is
  taken as printed.
* **The print dialog.** Where a page has no printer (or is not silent), HC360 Desktop shows the Windows print dialog,
  owned by its window, and prints to the printer and copies chosen there; closing it prints nothing and answers
  nothing. WebView2's own print dialog is not used: it returns before anything is printed, so the document could be
  closed while the person was still choosing. The dialog is the classic one (`UseEXDialog = false`): Windows 11 replaces
  the extended one, and WebView2's, with its own, whose preview pane says "This app doesn't support print preview".
  A document the server makes is fetched only after the dialog: `printer.choose` shows the dialog and answers with the
  printer, copies, sides, colour and collation (nothing when closed), which the staff app sends with the document to
  `printer.printHtml` (`choosePrinter` and `printServerDocument`).
* **A page the printer has no paper for.** A printer refuses a page size it has no paper for (an 80 mm receipt sent to
  an A4 inkjet), and WebView2 then fails the job. So `printer.printHtml` asks for the page's size only where the
  printer lists a paper that fits, and otherwise prints on the printer's own paper at the page's size. A job WebView2
  still cannot print is printed as page images through the Windows print path (`PrintPlan`, `PdfPagePrinter`), shrunk
  only to fit the printable area, never enlarged. Each attempt and its result is in the desktop log.
* **Test print.** For a ZPL or TSPL printer the screen prints the server's test label; for any other printer a test page
  in the role's paper size.

#### Printers at terminals

On a computer that serves several terminals at once (vCloudPoint zero clients, thin clients of a Remote Desktop, Citrix
or MultiPoint server, VMware Horizon desktops) HC360 Desktop runs in each terminal's session, and keeps printers for
each terminal beside the computer's own (`Bridge/TerminalSession.cs`, `Bridge/PrinterNames.cs`, `Bridge/PrinterSetup.cs`).
The screen becomes Printers on this terminal.

* **Which terminal.** Read from Windows at every `printer.getSetup` and `printer.saveSetup`, as a session can be taken
  up again at another terminal: a session is a terminal's when it is remote (Remote Desktop, vCloudPoint, Citrix) or is
  not the session on the computer's own screen, and on a Horizon desktop (`ViewClient_Machine_Name`). The terminal is known by its
  client name (`WTSClientName`), else by the Windows account, or always by account with `"terminals": { "identifyBy":
  "account" }` in the machine policy. `printer.getSetup` answers it as `terminal { name, identifiedBy, nameShared }`;
  null on the computer's own screen.
* **Kept apart.** Each terminal's printers are in `Workstation\Terminals\<kind>-<name>-<hash>.json` (the hash, of the
  name in capitals, keeps names apart that differ only in characters a file name cannot hold). A terminal with nothing
  set shows the print dialog: never the computer's printers or another terminal's. HC360 refuses a junction or link
  in the `Terminals` folder's place, which any user could make there.
* **Same name, two terminals.** When another session in use has the same name (`nameShared`), HC360 cannot tell the
  terminals apart: it answers no printers (the print dialog) and refuses saves (`terminal_shared`).
* **Moved terminal.** The staff app sends the terminal it showed with `printer.saveSetup` (`terminal`, null for the
  computer's own screen); a session on another one now is refused with `terminal_changed`, and nothing is recorded.
* **Printers the terminal brings.** Remote Desktop names a redirected printer `Name (redirected 3)` and Citrix
  `Name (from CLIENT) in session 3`, after the session. A saved one is found again by its name without that part among
  the printers of this session only, and `printer.getSetup` answers it as Windows names it now.
* **Fixed by IT.** `terminals.printers` in the machine policy, by terminal name, locks those terminals' printers; the
  `printers` entry is the computer's own screen's. The audit trail and the test print name the place
  `<terminal> on <computer>`.
* **No serial scanner.** At a terminal HC360 Desktop does not listen to the computer's COM-port scanner (its scans could
  reach another person's screen) and refuses `scanner.saveSetup`; keyboard-mode scanners work in each session.

#### Serial barcode scanners

A scanner that types like a keyboard (USB HID, the usual kind) needs no setup: it types the code and presses Enter in
whatever field has the focus. A scanner on a COM port (RS-232, or USB set to its serial mode) is read by HC360 Desktop,
which hands each code to the staff app; the staff app types it into the focused field of the window in front and
presses Enter, so every scan box works with either kind. Code: `Bridge/SerialScannerService.cs`,
`Bridge/ScanAssembler.cs` and `Bridge/ScannerSetup.cs` in HC360 Desktop; `packages/core/src/bridge/scans.ts` in the
staff app.

* **Setup.** One scanner per workstation, on the Printers on this computer screen (Barcode scanner): the COM port
  (COM1–COM256), speed (1200–115200 baud), data bits (7 or 8), parity (none, even, odd) and stop bits (1 or 2), as set
  on the scanner; most leave the factory at 9600, 8, none, 1. Saved in
  `%ProgramData%\HyFib\HC360Desktop\Workstation\scanner.json`, or fixed by IT with a `scanner` entry in the machine
  policy. Changing it follows the printers' approval and record steps, with
  `/api/v1/integrations/scanners/changes/approval` and `/api/v1/integrations/scanners/changes` (audited as
  `workstation.scanner_changed`).
* **Reading.** A scan ends at CR, LF or tab, or after 100 ms of silence (for a scanner set to send no suffix). GS, RS,
  EOT and NUL are dropped, as a keyboard scanner drops them. Anything else outside printable ASCII means the port's
  settings do not match the scanner's, so that scan is refused rather than typed, and the screen says to check them.
  More than 512 characters without an end is refused as noise.
* **Where scans go.** Into a focused text, search, number, phone, URL or e-mail field, or a text area (where Enter
  starts a new line unless the page takes it); never a password, a disabled or read-only field, or anything else. A
  scan with no field focused, or while HC360 is not the window in front, goes nowhere.
* **Port trouble.** While the port is missing (a USB scanner unplugged), held by another program or failing, HC360
  Desktop tries again every 5 seconds, and the screen shows which (`not_found`, `busy`, `error`), with the last scan's
  time. "Try a scan" on the screen shows what a scan reads, from either kind of scanner.
* **Bridge.** `scanner.getSetup` → `ScannerSetupInfo { setup, lockedByPolicy, computerName, problems, status, ports }`;
  `scanner.saveSetup { setup }` saves and listens to it; each scan arrives as the `scanner.scan` event `{ text }`.

### ICD lookup (INT-ICD) and the Clinical module

* WHO ICD-API v2 with OAuth2 client credentials (`scope=icdapi_access`). Tokens are cached until one minute before
  they expire, and a semaphore prevents a stampede of token requests.
* Every call sends the `API-Version: v2` and `Accept-Language` headers.
* **ICD-11 MMS search**: `icd/release/11/{release}/mms/search?q=…&flatResults=true`. Highlight markup is removed and
  entities without a code are skipped.
* **ICD-10**: looks up codes and their children by code (`icd/release/10/{release}/{code}`). Child links are reduced
  to safe paths on the configured host. The ICD-API has **no ICD-10 free-text search**; that stays with Clinical's
  local catalogue.
* **Release labels** accepted by `IIcdLookup.SearchAsync`:
  * `ICD-11 MMS`, `11` or empty searches ICD-11.
  * `ICD-10 2019`, `ICD-10`, `icd10` or `10` looks up ICD-10 by code.
  * `ICD-10-PCS` returns nothing.
* Answers are cached for `cacheHours`. Failures are not cached.
* **Full local catalogues.** The online lookup is not needed for ICD-10 search once the hospital imports its own copy
  of the WHO ICD-10 2019 ClaML file (WHO-licensed, supplied by the hospital) or the public-domain CMS ICD-10-PCS order
  file into Clinical's local catalogue: Medical records > ICD catalogue > Import, or `catalogue import --file <file>` on
  the Server Node. See [Clinical, Catalogue import](clinical.md#catalogue-import).
* **Simulator.** With `provider: "simulator"` the lookup answers from a short built-in list of common codes
  (`SimulatorIcdCatalogue`, 27 ICD-11 and 27 ICD-10 entries), the way the ICD-API does: ICD-11 by words in the title or
  the start of the code, ICD-10 by code with its subcategories. Nothing goes to WHO and no credentials are needed; each
  search is logged (provider `simulator`). The codes and titles are real, but the list is a sample for training, not
  the classification.
* **Registration.** `IIcdLookup` is **always registered**, so Clinical's 422 `icd.online_unavailable` path, which is
  taken only when no implementation exists, is not reached. How the lookup behaves:
  * It stays **inactive until configured**: disabled, not configured or `provider: "disabled"` returns an empty list.
  * When the ICD-API fails (network, timeout, 4xx/5xx, rejected credentials), it throws `HttpRequestException` with a
    staff-facing message. Clinical already maps that to 422 `icd.online_failed`, "could not be reached".
  * Distinguishing "not configured" from "no matches" would need a Platform contract addition such as
    `IIcdLookup.IsAvailableAsync`.

## Endpoints

| Method | Path | Permission | Notes |
|---|---|---|---|
| GET | `/api/v1/admin/integrations` | `admin.integrations.manage` | → `IntegrationStatusDto[]`: provider, enabled/configured, health (`healthy`, `degraded`, `failing`, `idle`, `disabled` or `not_configured`), last success/failure, failures in 24 h, lab and modality worklist listener status |
| POST | `/api/v1/admin/integrations/{name}/test` | `admin.integrations.manage` | `TestIntegrationRequest { to, message, dltTemplateId, templateName, languageCode }` → `IntegrationTestResult`. Sends a real test SMS, WhatsApp or e-mail, creates a ₹1 order, pings Tally, PACS or ICD, echoes the modality worklist server (`mwl`; on an API node of several, reports the status the node that runs the jobs shares of it), and checks lab, label and biometric configuration. Audited as `integration.tested`. |
| GET | `/api/v1/admin/integrations/logs` | `admin.integrations.manage` | paging + `integration, success, from, to, search` → `PagedResult<IntegrationLogDto>` |
| GET | `/api/v1/admin/integrations/simulator/messages` | `admin.integrations.manage` | paging + `channel` → simulated SMS, WhatsApp, e-mail and Tally deliveries |
| GET | `/api/v1/admin/integrations/simulator/transactions` | `admin.integrations.manage` | paging + `kind` → simulated payment orders, links and refunds, POS sales, and punches on training attendance terminals |
| GET | `/api/v1/admin/integrations/whatsapp/inbound` | `admin.integrations.manage` | paging + `keyword` → `InboundWhatsAppMessageDto` (sender masked) with `keyword` and `keywordAction` (`OptedOut`, `OptedIn`, `Superseded`, `None`, or null for replies not acted on yet). The staff inbox shows it as the Result column |
| GET | `/api/v1/integrations/lab/connections` | `integrations.lab.connections`, `integrations.lab.status` or `admin.integrations.manage` | → `LabConnectionsDto { gatewayEnabled, listVersion, connections[], agents[] }`: each analyser's connection with its Lab setup state, live status and orders waiting, and the facility's enrolled lab agents (online when seen in the last 3 minutes or relaying) |
| PUT | `/api/v1/integrations/lab/connections/{code}` | `integrations.lab.connections` | `SaveLabConnectionRequest { transport, enabled, port, allowedIps, encoding, sampleIdFields, orderMessage, agentDeviceId, serial, listVersion }` → 204. 404 for an analyser not in Lab setup or of another facility; 400 for a port the server uses, a port or an agent's COM port already taken, or an agent that is not an enrolled lab agent of the analyser's facility; 409 when the list changed since `listVersion`; 422 `lab.training_server` for a `Simulator` connection on a live server. Clears the retired `hostQuery`. Audited as `lab.connection.saved` |
| DELETE | `/api/v1/integrations/lab/connections/{code}?version` | `integrations.lab.connections` | → 204; 409 on a stale version. Audited as `lab.connection.removed` |
| GET | `/api/v1/integrations/lab/connections/{code}/training/samples/{barcode}` | `integrations.lab.connections` | Training analyser only → `TrainingSampleDto { sampleBarcode, patientName, patientId, channels[] }`; 422 `lab.training_server` on a live server, `lab.training_no_tests` when the sample needs nothing from the analyser, `lab.not_training_analyser`, `lab.gateway_off` or `lab.training_off` |
| POST | `/api/v1/integrations/lab/connections/{code}/training/results` | `integrations.lab.connections` | `TrainingResultsRequest { sampleBarcode, results[{ channel, value, units }] }` → `TrainingResultsOutcome { accepted, message, rawMessage }`; the same 422s; 400 for values analyser messages cannot carry |
| POST | `/api/v1/integrations/lab/agent/heartbeat` | anonymous, lab agent credential (`X-Device-Id`, `X-Device-Key`), `device` rate limit | `LabAgentHeartbeatRequest { appVersion, ports[] { code, open, error } }` (at most 64 ports) → `LabAgentAssignments { deviceId, deviceName, gatewayEnabled, heartbeatSeconds, instruments[] }`; 401 for a device that is not an enrolled lab agent |
| GET | `/api/v1/integrations/lab/agent/relay/{code}` | anonymous, lab agent credential, `device` rate limit | WebSocket, sub-protocol `hc360.lab-relay.v1`: the analyser's serial bytes. 401 not an enrolled lab agent, 404 analyser not assigned to it, 503 gateway off |
| POST | `/api/v1/integrations/labels` | `integrations.labels.print` | `PrintLabelRequest { value, symbology, textLines, widthMm, heightMm, copies, language, dpi }` → `PrintLabelResponse { language, content, copies }` |
| POST | `/api/v1/integrations/labels/{lab-tubes\|wristbands\|dispensing\|blood-units\|cssd-packs\|asset-tags\|pharmacy-tags}` | `integrations.labels.print` | `{ printer: LabelPrinterSetup, labels[], copies }` (wristbands also `code`) → `LabelCommands { language, content, labels }`; 422 `labels.does_not_fit` or `labels.text_not_printable`. See [Barcode labels](#barcode-labels-int-bar) |
| POST | `/api/v1/integrations/labels/test` | `integrations.labels.print` | `TestLabelRequest { printer, stock, computer }` → `LabelCommands` |
| GET | `/api/v1/integrations/labels/mode` | `integrations.labels.print` | → `LabelMode { simulator }`: whether the facility's labels go to the simulator |
| POST | `/api/v1/integrations/printers/changes/approval` | `integrations.printers.setup` | `PrinterSetupChange { computer, deviceId, roles[{ role, printer, language, dpi, widthMm, heightMm, code }] }` → `PrinterChangeApproval { changedBy }`; records nothing |
| POST | `/api/v1/integrations/printers/changes` | `integrations.printers.setup` | `PrinterSetupChange` → 204; audited as `workstation.printers_changed` |
| POST | `/api/v1/integrations/scanners/changes/approval` | `integrations.printers.setup` | `ScannerSetupChange { computer, deviceId, port, baudRate, dataBits, parity, stopBits }` → `PrinterChangeApproval { changedBy }`; records nothing |
| POST | `/api/v1/integrations/scanners/changes` | `integrations.printers.setup` | `ScannerSetupChange` → 204; audited as `workstation.scanner_changed` |
| POST | `/api/v1/integrations/webhooks/sms/msg91` | anonymous, token | delivery reports (JSON or form `data`) |
| POST | `/api/v1/integrations/webhooks/sms/twilio` | anonymous, `X-Twilio-Signature` | status callbacks (form) |
| GET, POST | `/api/v1/integrations/webhooks/sms/generic` | anonymous, token | `{ id\|messageId\|msgid…, status }` |
| GET | `/api/v1/integrations/webhooks/whatsapp` | anonymous, verify token | Meta subscription check |
| POST | `/api/v1/integrations/webhooks/whatsapp` | anonymous, `X-Hub-Signature-256` | statuses and inbound messages |

Webhooks use the platform's `partner` rate-limit policy (1,200 a minute per address, outside the per-address limit on every request, so a campaign's delivery receipts are taken), read at most 256 KB and accept `?facility=<id>`.

The PACS images and the modality worklist have no endpoints here: the images and the viewer link are served by
Diagnostics (`/api/v1/radiology/studies/{id}/images…` and `/viewer`), and the worklist is DICOM on its own port.

Permissions:
* `IntegrationsModule` declares `integrations.labels.print` (all staff roles), `integrations.printers.setup` (changes
  a workstation's printers; Hospital Admin by default), `integrations.lab.connections` (set up analyser connections:
  ports, allowed addresses, serial ports and lab agents; HospitalAdmin) and `integrations.lab.status` (see whether
  analysers and their agents are connected; LabTechnician, Pathologist, HospitalAdmin).
* The dashboard, test sends, logs and inboxes need the platform's `admin.integrations.manage`. It has no default role:
  only Super Admin holds it until an administrator grants it, because it exposes message logs and live test sends.
* Integration settings and credentials are saved through the platform settings API (`/api/v1/admin/settings`), which
  needs `admin.settings.manage`. Credentials are write-only, and each change is audited as a warning. Every change to
  an `integrations.*` setting, credentials included, waits for a second administrator who may change settings
  (`settings.change`, SECURITY.md, Maker-checker): the form asks why, and the credentials asked are held with the
  request only encrypted. Lab setup's analyser connections keep their own endpoint and permission.
* The Tally day book's own endpoints (`/api/v1/billing/tally`, posting, the file, the checks, mark imported and the
  ledger names) belong to Billing and need `billing.tally.export` or `billing.tally.configure`; see
  [billing.md](billing.md#tally--apiv1billingtally).

## DI registrations (`IntegrationsServiceCollectionExtensions.AddIntegrations`)

* **Scoped helpers**: `IntegrationSettingsReader`, `SimulatorInbox`, `NotificationLogUpdater`,
  `WhatsAppInboundStore`, `IntegrationStatusService`, `IntegrationTestService`. `IntegrationTrace` is registered by
  Platform, with the `IIntegrationLogger` it writes through.
* **Typed HTTP clients** with the standard resilience handler: `Msg91SmsProvider`, `TwilioSmsProvider`,
  `GenericHttpSmsProvider`, `MetaWhatsAppProvider`, `RazorpayGateway`, `PineLabsPosTerminal`, `DicomWebPacsProvider`
  and `WhoIcdApiClient` use a 15 s attempt timeout and 20 s total. `TallyPrimeExporter` uses 20 s for both. Every one
  connects within 5 s or fails (`IntegrationHttp.ConnectTimeout`).
* **Providers** (scoped, keyed by `Key`):
  * `ISmsProvider`: msg91, twilio, generic, simulator.
  * `IWhatsAppProvider`: meta, simulator.
  * `IEmailProvider`: smtp, simulator.
  * `IPaymentProvider`: razorpay, simulator.
  * `IPosProvider`: pinelabs, simulator.
  * `IAttendanceTerminalProvider`: zkteco, simulator.
  * `IAccountingProvider`: tally, simulator.
  * `IPacsProvider`: dicomweb, simulator.
  * `IAadhaarAuthProvider`: uidai (a typed HTTP client, 60 s), simulator.
  * `IIrpProvider`: nic and gsp (`NicIrpClient`, a typed HTTP client), simulator (with the singleton `SimulatorIrpLedger`).
* **Platform contracts** (scoped routers):
  * `ISmsSender` → `SmsRouter` (with `ISmsTemplateCatalog` → `SmsTemplateCatalog`)
  * `IWhatsAppSender` → `WhatsAppRouter`
  * `IEmailSender` → `EmailRouter`
  * `IPaymentGateway` → `PaymentGatewayRouter`
  * `IPosTerminal` → `PosTerminalRouter`
  * `IAttendanceTerminalClient` → `AttendanceTerminalRouter`
  * `IAccountingExporter` → `AccountingExporterRouter`
  * `IPacsClient` → `PacsClientRouter`
  * `IIcdLookup` → `IcdLookupRouter`
  * `IInvoiceRegistrationPortal` → `IrpRouter`
  * `IAadhaarAuthenticator` → `AadhaarAuthRouter` (Platform's fallback, without this module, is
    `UnconfiguredAadhaarAuthenticator`, which refuses every check)
  * `ILabelPrinterService` → `LabelPrinterService`, a singleton
  * `IPdfRenderer` → `EdgePdfRenderer`, a singleton (disposed with the host, which closes the browser)
* **Singletons**: `SimulatorSigningKey`, `IcdTokenCache`, `LabGatewayState`, `LabRelayRegistry` (the live relays),
  `LabStatusBoard` (every server's status of the analysers, with the hosted service `LabStatusSharing` that writes this
  server's part on a node of several), and `ILabMessageProcessor` → `LabMessageProcessor`.
* **Modality worklist** (`AddModalityWorklist`): fo-dicom's services (`AddFellowOakDicom`, with dataset and PDU logging
  off), the singletons `ModalityWorklistState` and `ModalityWorklistGateway`, the scoped `IWorklistFacilities` →
  `WorklistFacilities` and `ModalityWorklistSelfTest`, and the hosted service `ModalityWorklistHostedService`.
* **Lab, scoped**: `LabOrderQueue`, `LabAgentAuthenticator`, `LabConnectionService`.
* **Hosted services**: `LabGatewayHostedService`, `ModalityWorklistHostedService`.
* **Found by the module scan** (not in `AddIntegrations`): the outbox handlers `WhatsAppReplyConfirmationHandler`
  (`whatsapp.reply_confirmation`) and `LabOrderOutboxHandler` (`lab.analyser.order`), and the seeder
  `WhatsAppReplyBacklog`.

## Security summary

* Every inbound webhook is verified with a token, signature or verify token, all compared in constant time
  (`CryptographicOperations.FixedTimeEquals`; tokens are compared by SHA-256 so their length does not leak). Optional
  IP allow-lists apply. Bodies are capped, and the anonymous rate limit applies.
* Secrets are read only from `*.secret` settings and never logged or returned. Log summaries are built by the
  adapters, and patient data in analyser messages is masked.
* Every network call has a timeout. The TCP listeners limit message size, connection count and idle time and apply
  per-instrument allow-lists, which every network analyser's connection must have.
* Lab agents authenticate with their device id and secret (compared in constant time) on every call, may relay only
  the analysers assigned to them, and are checked again every minute. A lab agent's credential is refused everywhere
  else but the backup witness's report, sign-in included. The agent trusts only the pinned hospital CA.
* The modality worklist listener admits only listed modalities, by calling AE title and IP address together, and
  closes other connections before reading anything. It checks the modality again on every query, serves only the
  modality's own facility, writes one PHI access audit entry per answer before sending it, masks patient keys in the
  integration log and throttles refusal logging by network. DICOM has no encryption or passwords here, so keep the
  port on the imaging network (see [SECURITY.md](../security/SECURITY.md)).
* PACS images reach the browser only through the server, as JPEG or PNG within a size limit, for people with
  `radiology.images.view`, with a per-person limit on images in flight.
* Attendance terminals are read only at an IP address that HR registered, never at a host name, a loopback, link-local
  (cloud metadata), multicast or broadcast address; the address is checked when it is saved and again before every
  read. Each read has a time limit (`timeoutSeconds`) and a size limit.
* Aadhaar authentication never keeps or logs the Aadhaar number, the fingerprint capture or the signed request:
  only the last 4 digits, UIDAI's codes and the transaction id. The AUA's licence keys and signing certificate are
  secrets; an answer is believed only for its own transaction, and only with UIDAI's signature once its certificate is
  set. HC360 Desktop talks to fingerprint readers on `127.0.0.1` alone, without a proxy.
* External ids and paths (Razorpay ids, POS transaction ids, WhatsApp phone-number id and API version, ICD child
  links, PACS viewer templates, DICOM UIDs) are validated before they are used in URLs.
* Queries order only by timestamps. Enum columns (stored as text) are only compared for equality.

## Not implemented here

* **Aadhaar fingerprint sign-in for staff** (INT-BIO, "fingerprint login/verification at workstations"): blocked, not
  built. A fingerprint can only be matched by UIDAI, so signing staff in with one means an Aadhaar authentication for
  every sign-in, and keeping each staff member's Aadhaar number to send, which UIDAI allows only in an Aadhaar Data
  Vault (an HSM-backed store) and under the AUA licence. It needs the hospital's AUA licence and ASA, certified readers
  at every workstation, the vault, and a decision by the hospital's management and security officer that Aadhaar may
  be used for staff sign-in at all. Until then staff unlock with Windows Hello (UX-11), which needs none of this. The
  pieces it would use are here: the reader bridge, `IAadhaarAuthenticator`, and the unlock flow's
  `AuthService.FinishUnlockAsync`.
* **Biometric attendance**:
  * Pushes are received by HR itself (ZKTeco/eSSL ADMS on `/iclock/*`); only reading terminals lives here.
  * Terminals that speak the protocol over UDP only, and Suprema, Matrix or other makes' own protocols, are not read:
    they can push over ADMS-compatible firmware or the JSON punch API through their middleware.
  * Real-time events (the terminal reporting each punch on an open connection) are not used: terminals are read on a
    schedule, every few minutes.
* **ABDM (HIP/HIU)**: the ABDM documents (EHR-08) and the gateway client (sessions, HIP-initiated linking and the
  gateway's signed callbacks) are in the Interop module, not here; nothing is sent until the hospital has NHA
  credentials and switches the gateway on ([interop.md](interop.md#abdm-gateway)). The **HL7 FHIR R4 read facade** (EHR-05) is not an adapter either:
  it is the Interop module (`/fhir/r4`), documented in [interop.md](interop.md).
* **ICD-10 free-text search online**: the WHO ICD-API does not support it, so the local catalogue answers instead.
* **DICOM beyond the worklist and DICOMweb reads**:
  * No C-STORE: HC360 sends objects over STOW-RS only, and only cardiology's DICOM device files; modalities send their
    images to PACS directly. PDFs and SCP-ECG are not turned into DICOM (Encapsulated PDF, ECG waveform) to send.
  * No C-MOVE or C-GET, no WADO-URI, and no download of DICOM files: HC360 shows JPEG or PNG renderings only.
    Windowing, measurements and the diagnostic read happen in the PACS viewer.
  * No Modality Performed Procedure Step (N-CREATE/N-SET) and no storage commitment: a study's progress is recorded by
    the radiographer in HC360, and its images are found by `PacsLinkJob`.
  * No DICOM TLS or user identity negotiation on the worklist port, and no query/retrieve SCP: the worklist answers
    C-FIND for modality worklist and C-ECHO only.
  * QIDO-RS searches by patient name, and searches with wildcards, are not offered.

### NHCX message envelope (not live)

Insurance claims go to payers through the National Health Claims Exchange (NHCX), which runs the HCX open protocol.
Each message is a JWE in compact form (RFC 7516), posted as `{"payload": "<JWE>"}`: its protected header joins the JOSE
header (`alg`, `enc` A256GCM) and the `x-hcx-*` protocol headers (sender and recipient participant codes, API call id,
correlation id, optional workflow id, timestamp, status), which the gateway reads to route and audit the message, while
the FHIR bundle is encrypted so that only the recipient reads it. The content key is wrapped with the recipient's RSA
public key, from their encryption certificate in the NHCX registry; the payload is AES-256-GCM with the encoded
protected header as additional authenticated data, so changing a header in transit breaks the tag.

`Nhcx/NhcxEnvelope.cs` seals and opens messages and checks the protocol headers as the HCX reference gateway does
(`Swasth-Digital-Health-Foundation/hcx-platform`, `api-gateway`): both participant codes present, ids that are UUIDs, a
status allowed for a request (`request.queued`, `request.dispatched`) or a response (`response.complete`,
`response.partial`, `response.error`, `response.redirect`), and a timestamp **neither in the future** nor older than the
allowed age. A server clock running a few seconds fast therefore has every message refused: the server's clock is the
one HC360 already checks against NIC and NPL.

**Key algorithm.** The HCX protocol specification fixes `RSA-OAEP` (OAEP with SHA-1), its pipeline test data uses it,
but the HCX reference applications encrypt with `RSA-OAEP-256`. HC360 opens both, choosing by the message's own `alg`,
and seals with `RSA-OAEP-256` unless told otherwise; which one NHCX's gateway and payers expect is to be confirmed in
the NHCX sandbox.

**Checked against.** `NhcxEnvelopeTests` opens two messages sealed by node-jose 2.2.0, the library the HCX reference
applications use (one per algorithm, with a Tamil name in the payload), and checks altered headers and payloads are
refused. In the other direction, messages sealed here under both algorithms were opened by node-jose 2.2.0 and by jose
5.9.6 when this was built (a one-off check, as it needs Node).

### NHCX claim documents (not live)

What the envelope carries to the payer is a FHIR bundle in the NRCeS profiles for NHCX, which are part of the ABDM
implementation guide (`ndhm.in` 6.5.0). `Interop/Nhcx/NhcxClaimBundle.cs` builds a pre-authorisation request or a claim
as a `ClaimBundle`: a `collection` Bundle with the Claim (profile `Claim`), the Patient, the insurer's and the hospital's
Organizations, the Coverage and the treating doctor.

* **Claim.** `use` is `preauthorization` or `claim`; the type is inpatient, outpatient or day-care management from the
  IG's `ndhm-claim-type`; the identifier is the hospital's pre-authorisation or claim number; diagnoses are ICD-10, typed
  preliminary on a pre-authorisation and final on a claim (`ndhm-diagnostic-type`); each service carries HC360's service
  code and name (`urn:hc360:service-item`, which the IG's example binding allows), quantity, unit price and net in
  rupees, and the total is their sum. A claim quotes the insurer's pre-authorisation approval in `insurance.preAuthRef`.
  A claim to **AB PM-JAY** names the scheme's HBP procedure on each line instead (`urn:hc360:pmjay-hbp`: neither NHA nor
  the IG publishes a URI for HBP codes, so HC360 names them under its own namespace until the NHCX sandbox says which
  one the scheme reads) and carries the programme on each line (`item.programCode`: `AB-PMJAY` from the IG's
  `ndhm-program-code`); a line without an HBP procedure code is refused, since the scheme pays only the procedures it
  lists ([PM-JAY procedures](billing.md#pm-jay-procedures-hbp)).
* **Coverage.** The policy number under the payer's code, the member id as `subscriberId`, the policy's period, and the
  patient's relation to the holder (self, spouse, child, parent or other). The holder is the patient for "self";
  otherwise the holder is named and not sent as a resource.
* **Patient.** Only what an insurer needs to match the policy (UHID, ABHA number, name, gender, birth date, phone,
  address): next of kin, marital status and language are left out.
* **Refused before building**, as the insurer would refuse them: no number, no diagnosis, a code that is not ICD-10, no
  services or a total of nothing, a quantity of zero, a treatment that ends before it starts, and a treatment that
  starts outside the policy's period.

Ids are derived from HC360's ids as the ABDM documents' are, so the same request built twice is the same bundle.

**Checked against.** `NhcxClaimBundleTests` validates pre-authorisations and claims against the ClaimBundle profile with
Firely's validator. The IG's own pre-authorisation and settlement examples pass the same validator, so it is set up as
NRCeS meant, and a bundle with the insurer or a diagnosis type removed fails it. Every element the IG's
pre-authorisation example fills in its Claim is filled here too, except coded procedures (HC360 keeps a
pre-authorisation's procedures as text, so they go as services). Firely does not report a code outside an extensible
binding, so the claim types and diagnosis types sent are checked against the IG's value set files directly.

### NHCX eligibility checks and insurers' answers (not live)

`Interop/Nhcx/NhcxEligibilityBundle.cs` builds the coverage eligibility check as a `CoverageEligibilityRequestBundle`:
the CoverageEligibilityRequest (profile `CoverageEligibilityRequest`) followed by the Patient, the staff member who
checks (the profile wants a Practitioner as `enterer`), the hospital and the insurer as Organizations, the hospital as
a Location (`facility`, required) and the Coverage. The patient, insurer and policy are built exactly as on a claim, so
the insurer matches them the same way.

* **Purpose.** `validation` (is the policy in force), `benefits` (what is covered and how much is left, per service),
  `auth-requirements` (do these services need approval in advance) or `discovery` (which policies the insurer holds for
  the patient). A benefits or approval question names the services, each with HC360's service code (or a scheme's
  package code) and the ICD-10 diagnosis it is for; one without services is refused, as is a code that is not ICD-10.
* **Identifier.** The hospital's number for the check, which the insurer quotes back.

`Interop/Nhcx/NhcxResponses.cs` reads what comes back, once the envelope is opened, into what Billing records:

* **ClaimResponseBundle** (the answer to a pre-authorisation, an enhancement of one, a predetermination or a claim):
  for each ClaimResponse, its use, the outcome (`queued`, `complete`, `partial`, `error`), the insurer's words
  (`disposition`), the approval reference and how long it holds (`preAuthRef`, `preAuthPeriod`), the totals by
  adjudication category, each line's figures and reasons by the line's sequence on the request, the payment (amount,
  date, reference), whether an approval or settlement letter came with it (`formCode`, `form`), and the errors.
  **Approved** is the `benefit` total, else the `eligible` one; NRCeS's own examples put the approved amount under
  `eligpercent`, so that is read last.
* **CoverageEligibilityResponseBundle**: the purposes answered, the outcome, the words, any approval reference, and per
  policy whether it is in force, its benefit period, and per service whether it is excluded, needs approval, and what
  is allowed and used (money or counts). Exactly one response is expected.
* An element the FHIR model does not know is skipped rather than refusing the answer; a body that is not FHIR JSON, not
  a Bundle, or carries no response of the expected kind is refused.

**Checked against.** `NhcxResponseTests` validates HC360's eligibility checks of all four purposes against the
CoverageEligibilityRequestBundle profile, and every element the IG's benefits example fills is filled here too (except
`language`). The IG's own four ClaimResponseBundle examples (pre-authorisation, enhancement, predetermination,
settlement) and four CoverageEligibilityResponseBundle examples validate against their profiles and are read figure by
figure: the approval references, periods, submitted and approved totals, each line's amounts and reasons, the letters,
the policies in force and their periods, and the benefits allowed and used.

Not built (they need the NHCX sandbox and the hospital's participant registration): the registry lookups for a
payer's encryption certificate, the API calls and callbacks that carry these bundles, and NHCX's signing of messages,
if the sandbox requires it. Also not built: loading a pre-authorisation, claim or eligibility check from Billing into
the builders, sending it, and recording the insurer's answer on Billing's records.

### Not covered yet: payment gateway
* **PayU** and other gateways: only Razorpay, Cashfree (and the simulator) implement `IPaymentProvider`, settlements
  and refund status included.
* **Cashfree's in-page checkout** (cashfree.js and `payment_session_id`) is not used: its SDKs do not document it, so
  the portal opens Cashfree's hosted page for a link. **Answering a Cashfree dispute** (accepting it, uploading
  documents) is done in Cashfree's dashboard, as with Razorpay.
* **Cashfree facts the SDKs leave open** and HC360 reads defensively (check them in Cashfree's sandbox before going
  live): whether ids come as numbers or strings; the unit of `x-webhook-timestamp` and whether retries sign again; the
  names of the dispute, payment-link and failed-payment webhooks; the date format of the settlement filters; whether
  `refund_details.refund_id` in a settlement is the merchant's id; `link_status` values beyond `ACTIVE`.
* **Instant (on-demand) settlements** are read like any other settlement; HC360 does not request them.
* **Settlement webhooks** (`settlement.processed`) are recorded but not acted on; the hourly reconciliation job reads
  the settlements instead.
* **Card/UPI settlement reports** are imported by an accountant (Billing); HC360 does not fetch them from the acquirer.

## Database

The tables `integrations.simulator_messages`, `integrations.simulator_transactions`,
`integrations.simulator_tally_vouchers` (unique company and remote id) and `integrations.whatsapp_inbound_messages`
are configured in `Persistence/IntegrationsConfigurations.cs` and `Tally/SimulatedTallyCompany.cs`. The EF
migration is created centrally. They have unique `external_id` and `provider_message_id` indexes, and all three
entities are `[NotAudited]` because the integration log already traces them. `whatsapp_inbound_messages.keyword_action`
(text, nullable) records what a STOP or START did; rows stored before it existed stay empty until
`WhatsAppReplyBacklog` acts on them. The number-level opt-out itself is the platform's `platform.whatsapp_opt_outs`.
`simulator_transactions.settlement_id` and `settled_at` record which simulated settlement paid a payment or took a
refund (indexed by `settled_at`); the gateway's real settlements are stored by Billing (`billing.gateway_settlements`).

`integrations.lab_order_downloads` (`LabOrderDownload`, `Persistence/LabOrderDownloadConfiguration.cs`, migration
`LabAnalyserOrders`) is the order download queue: one row per analyser and request, with `facility_id`,
`instrument_code`, `sample_barcode`, `action` and `status` (text), `channel_codes` (text array), `attempts`,
`created_at`, `next_attempt_at`, `claimed_until` and `claimed_by` (the sending session's claim), `completed_at`,
`last_error` and `source_message_id`. A unique index on (`source_message_id`, `instrument_code`) makes a redelivered
outbox message add nothing, and (`instrument_code`, `status`, `next_attempt_at`) serves the sessions' look-ups. Rows
hold no patient data and are `[NotAudited]`; finished rows are deleted after 30 days. The lab connections themselves are
the global setting `integrations.lab.instruments`. Lab agents are rows of the platform's `identity.devices` with kind
`LabAgent` (stored as text, so no schema change).
