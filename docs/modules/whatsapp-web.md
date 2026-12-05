# WhatsApp Web provider (unofficial)

Sends the hospital's WhatsApp messages (text, documents with a caption, and the text of template messages) through
the hospital's own WhatsApp Business app, linked to HC360 as a device the way WhatsApp Web is linked to a computer. It
uses no WhatsApp API. Nana Hospitals asked for it on 5 December 2026 (SRS revision 2.3, section 2.3.B, WAW-01 to
WAW-10).

| | |
|---|---|
| Provider key | `whatsapp-web` in `integrations.whatsapp` → `provider`, beside `meta` (the Cloud API) and `simulator` |
| Code | `src/server/HyFib.HealthCare360.Integrations/WhatsApp/Web` (provider, sender, session, page driver, host, ledger, status board, commands, health warnings); the browser plumbing it shares with the PDF renderer in `Integrations/Pdf` (`BrowserLocator`, `DevToolsPipe`, `HeadlessBrowser`) |
| Tables | `integrations.whatsapp_web_sends` (send ledger), `whatsapp_web_status` (the state the session publishes), `whatsapp_web_commands` (administrators' requests), `whatsapp_web_acknowledgements` (who accepted the risks, when); migration `WawWhatsAppWeb` |
| Endpoints | `/api/v1/admin/integrations/whatsapp-web` (state, QR code, relink, log out, test, acknowledgement), permission `admin.integrations.manage` |
| Screen | Administration › Integrations › WhatsApp Web; the settings under Integrations › WhatsApp |
| Requirements | SRS 2.3.B: WAW-01 to WAW-10, traced in TRACEABILITY.md under *Revision 2.3* |
| Tests | `tests/HyFib.HealthCare360.Integrations.Tests/WhatsApp/Web` (pacing, caps, ledger and retries, state machine, inbound keywords, the provider, System health's warnings, and the session driven in a real Chromium against a page that mimics WhatsApp Web); `OutboxDispatcherTests` and `OutboxRetryPolicyTests` (waits a provider asks for); `tests/HyFib.HealthCare360.IntegrationTests/WhatsAppWebAdminTests.cs` (the endpoints); `src/web/apps/staff/src/modules/admin/whatsAppWeb.test.tsx` and `settingsForms.test.ts` (the screen and the settings) |

## Read this first: the risks

**WhatsApp Web is not an API, and automating it breaches WhatsApp's terms of service.** WhatsApp can restrict or ban
the hospital's number for it at any time, without warning and without appeal. When WhatsApp changes its page, messages
can stop going until the selectors are updated, and in rare cases one can go twice (see *Exactly once, as far as a
browser allows*). **The WhatsApp Business Cloud API (provider `meta`) remains the supported way** to send WhatsApp
messages, and the one to move to.

HC360 sends slowly, within daily caps, and honours STOP, which lowers the risk but does not remove it. Nothing is sent,
and the browser is not even started, until an administrator has read the risk statement on the WhatsApp Web screen and
acknowledged it: their name, user id, the time and the statement's version are stored
(`whatsapp_web_acknowledgements`), and a new version of the statement needs a new acknowledgement. System health warns
while the provider is chosen and nobody has acknowledged it.

The linked device's keys live in the browser profile on the server (below). Whoever can read the server's data folder
can read and send the hospital's WhatsApp messages: the folder is restricted to the account HC360 runs as (and, on
Windows, SYSTEM and the Administrators group), and its path and contents are never logged.

## How it works

* **One session, on the server that runs the background jobs.** `WhatsAppWebHost` is a background service that runs
  only where `RunsJobs` is set, so with several servers only the holder of the job lease runs a browser
  (`OutboxDispatcher` sends WhatsApp messages from the same server). It starts the session when WhatsApp is on in the
  settings **for all facilities**, its provider is `whatsapp-web`, and the risks are acknowledged. A facility's own
  settings cannot choose it: messages for a facility whose settings choose it while the all-facility settings do not
  wait, and are given up after seven days, with "not the provider of the WhatsApp settings for all facilities".
* **A persistent browser profile.** Microsoft Edge or Google Chrome (`HealthCare360:WhatsAppWeb:BrowserPath`, else
  the PDF renderer's `HealthCare360:Pdf:BrowserPath`, else the one found on the server) runs headless with a profile kept in `<data folder>/whatsapp-web/profile`, so the device stays
  linked across restarts. HC360 drives it over the Chrome DevTools protocol on a pipe, never a network port. The PDF
  renderer's own browser is unchanged: an ephemeral profile per document, as before.
* **States.** `Starting`, `NeedsQr` (waiting for the phone to scan the QR code), `Linked`, `Disconnected` (the phone
  or the server is offline), `LoggedOut` (the phone unlinked the device, or an administrator logged it out), `Failed`
  (the browser would not start or stopped), and `Stopped` (not chosen, not acknowledged, or logged out by an
  administrator). A browser that fails is started again after 5 s, 15 s, 30 s, 1 min, 2 min, then every 5 min.
* **Shared through the database.** The session publishes its state, when it last changed, what it sent today and,
  while it waits to be linked, the current QR code (a PNG, kept only while it is valid) to `whatsapp_web_status`
  every 30 seconds and at each change; a state not refreshed for 2 minutes is shown as not running. Every server's
  screen and System health read it from there. Administrators' requests (relink, log out, test) are rows in
  `whatsapp_web_commands` that the session picks up within seconds (every 3 seconds while not linked, 10 while linked,
  15 while the provider is not chosen).
* **Several servers.** The profile is on the server that runs the jobs. If the job lease moves to another server, that
  server starts with an empty profile and waits for its QR code to be scanned: link the device again from the
  WhatsApp Web screen (System health warns after the alert time).

## Linking the device

1. Under Integrations › WhatsApp, switch WhatsApp on and choose **WhatsApp Web (unofficial: the number can be
   banned)** in the settings for all facilities. Saving it waits for a second administrator, as every change to an
   integration's provider does.
2. Under Integrations › WhatsApp Web, read the statement, tick the box and press **Acknowledge the risks**.
3. Within a minute the state goes from *Not running* to *Starting* and then *Waiting to be linked*, with a QR code. On
   the hospital's phone, open WhatsApp Business, then Settings (or the ⋮ menu) › Linked devices › Link a device, and
   point the phone at the code. The page shows each new code WhatsApp makes (every 20 seconds or so); a code that ran
   out is renewed for 15 minutes after a start, after which **Relink** brings a new one.
4. The state turns to *Linked*. Send a test message to a number you can see.

**Relink** unlinks the device, if linked, and shows a new QR code. **Log out** unlinks it through WhatsApp Web's menu,
deletes the profile with its keys, and stops the session until someone presses Relink. Unlinking from the phone
(Linked devices › the device › Log out) turns the state to *Logged out*.

## Sending

Messages reach the provider through the WhatsApp outbox lane like any other provider's (`IWhatsAppSender` →
`WhatsAppRouter` → `WhatsAppWebProvider` → `WhatsAppWebSender` → `WhatsAppWebSession`):

* **Text**: the chat opens from WhatsApp's click-to-chat address (`https://web.whatsapp.com/send?phone=<digits>&text=…`),
  HC360 waits for the message box to hold the text, presses Send, and waits for the message to show in the chat.
* **Documents** (reports, bills): the chat opens the same way, the file goes into the attach menu's document input
  (`DOM.setFileInputFiles`, from a temporary copy deleted straight after), the caption is typed, and Send is pressed.
  The file name is cleaned (letters, digits, dots, dashes, underscores and spaces, at most 120 characters, extension
  kept) and the size is held to `maxDocumentMegabytes`.
* **Templates**: WhatsApp Web has no templates. HC360 renders every message from its own template, the text the
  hospital approved, and that text is sent as a text message (with a document header, as the document's caption).
  `parameters` and `languageCodes` apply only to the Cloud API. The administrator's test template sends "This is a
  test message from HealthCare360, sent through WhatsApp Web."
* **What the outbox is told.** Sent: done. A number not on WhatsApp ("Phone number shared via url is invalid"): failed
  at once and not tried again. Not linked, phone offline, the browser busy, or a chat that did not open in time:
  unreachable for now, tried again with the outbox's back-off (10 seconds up to an hour, given up after seven days),
  and a provider unreachable three times running cools down.
* **Waiting is not failing.** A message whose turn has not come (the pace), or that finds the day's cap reached, holds
  the whole WhatsApp lane: the outbox tries no `whatsapp` message until the wait is over, and the message keeps its
  place at the front, so messages still go in the order they were queued. A message to a number that has had
  its day's messages waits alone, for the next day, while the rest go on. None of these waits is a try or counts
  towards a cool-down: a message that waited many turns still has every try for a real failure. Its notification log
  stays *Queued*. A wait that would outlast the message (an appointment reminder past its appointment, or seven days)
  ends it at once, and its log shows *Failed* with the reason.
* **Where the hold is kept.** The outbox keeps the hold in memory, on the server that sends (the one running the
  background jobs). After a restart, or on a server taking over the jobs, the first WhatsApp message asks again and is
  told how long to wait. The hold is on the `whatsapp` outbox provider as a whole: while WhatsApp Web waits, a facility
  that sends through the Cloud API waits too.

## Exactly once, as far as a browser allows

The outbox may deliver a message again (a crash, a timeout, a restart). `whatsapp_web_sends` keeps one row per
reference (the notification log id): `Pending` → `Sending` → `Sent` or `Failed`, written on its own connection the
moment each step happens. A message already `Sent` is never sent again, and one `Failed` (not on WhatsApp) is refused
again. A try that finds the row left in `Sending` (the previous try was cut short mid-send) opens the chat and looks at
the latest outgoing messages for this one (by a keyed fingerprint of its text, never the text itself) before sending
it again. The recipient is stored encrypted with a blind index; rows are deleted after 30 days.

What remains: if WhatsApp's page changes so that the check cannot read the chat, or a message is sent but never shows
before the try is cut short and the chat cannot be read either, the message may go twice.

## Pace and limits

Under Integrations › WhatsApp, *WhatsApp Web: pace and limits*, stored in `integrations.whatsapp` → `web`. The values
are held to these bounds when read, so a slip cannot turn the safety off.

| Setting (`web.`) | Default | Bounds | What it does |
|---|---|---|---|
| `minimumSecondsBetweenSends` | 30 | 10–3600 | The shortest gap between two messages. |
| `jitterSeconds` | 30 | 0–3600 | Up to this much more, at random, each time. |
| `dailyCap` | 200 | 1–1000 | The most messages in the hospital's day; the rest go the next day. |
| `perRecipientDailyCap` | 5 | 1–50 | The most messages to one number in a day. |
| `alertAfterMinutes` | 30 | 5–1440 | How long *Waiting to be linked* or *Phone offline* may last before System health warns. |
| `scanForOptOuts` | true | | Look at unread chats for STOP and START while idle. |
| `userAgent` | the browser's own, without "Headless" | | The browser identity WhatsApp Web sees. |
| `selectors`, `timings` | shipped | | See *When WhatsApp changes its page*. |

There are no quiet hours: HC360 has no quiet-hours rule for notifications on any channel, and none was added here.
Opt-outs go through the existing WhatsApp policy: a number that sent STOP gets nothing but sign-in codes, and messages
that need an opt-in still need it.

## STOP and START

Every two minutes while linked and idle (when `scanForOptOuts` is on), the session looks at the chat list for unread
chats whose last message is a STOP or START keyword the WhatsApp policy knows (`STOP`, `STOP ALL`, `UNSUBSCRIBE`,
`OPT OUT`, `OPTOUT`, `START`, `SUBSCRIBE`, `OPT IN`, `OPTIN`, `UNSTOP`), opens only those, reads the sender's number
(from the chat's name when it is a number, else from the message's id), and records the keyword through
`WhatsAppInboundStore.SaveAsync` exactly as the Cloud API's webhook does: so the opt-out, the opt-in and the
confirmation reply work as there, and the message shows in the WhatsApp inbox. No other chat is opened and no other
message content is read or kept. Things to know:

* Opening a chat marks it read on the phone too, as WhatsApp Web always does. HC360 closes the chat afterwards, so a
  later reply arrives unread.
* A STOP from someone whose chat shows a name and whose message id carries no number (WhatsApp's newer private ids)
  cannot be attributed to a number: it is counted in the log, never named, and must be handled by hand.
* A message's id keeps a STOP found twice from counting twice, and lets a second STOP after a START count.

## Ticks

A message's tick when it was sent is kept in the ledger. Two ticks (delivered) or blue ticks (read) are passed to the
notification log as *Delivered* through `NotificationLogUpdater`, as a delivery receipt; the notification log has no
*Read* status, so the read time stays in the ledger. A light re-check opens a few recent chats (at most three every ten
minutes, each no more than every half hour, for a day after sending) to pick up ticks that moved on.

## When WhatsApp changes its page

Every place HC360 looks on WhatsApp Web's page is a setting: `web.selectors`, versioned (HC360 ships version
`2026.12`). When an update of WhatsApp Web breaks sending or linking, the first signs are *Failed* or *Starting* that
never ends, "The chat did not open in time" or "did not put the message in the chat's box" in the integration log.
An administrator can then replace only the selectors that changed, with a version of their own, under
*WhatsApp Web: page*:

```json
{ "version": "2027.01-local", "composeBox": "footer div[role='textbox'][contenteditable='true']" }
```

The names are those of `WhatsAppWebSelectors`: `chatList`, `qrCode`, `qrReload`, `offline`, `composeBox`,
`sendButton`, `popup`, `invalidNumberText`, `popupButton`, `attachButton`, `documentInput`, `captionBox`,
`mediaSendButton`, `outgoingMessage`, `incomingMessage`, `messageText`, `tickPending`, `tickSent`, `tickDelivered`,
`tickRead`, `unreadChat`, `chatTitle`, `chatPreview`, `messageIdAttribute`, `senderPattern`, `menuButton`,
`logOutText`. A selector may list alternatives separated by commas. `web.timings` (`startSeconds`, `chatOpenSeconds`,
`sendConfirmSeconds`, `attachSeconds`) sets the waits; a send's waits stay inside the outbox's 30 seconds. When a newer
HC360 ships newer selectors, System health says the custom ones are older: remove them to use the shipped ones.

The shipped selectors were written from WhatsApp Web's page as publicly described when this was built and from the
test page that mimics it (`FakeWhatsAppWeb.html`); they have not been run against the live WhatsApp Web, which this
work had no account or network access for. Check them after linking, with a test message.

## Troubleshooting

| What you see | What to do |
|---|---|
| *Not running*, with "no administrator has acknowledged its risks" | Acknowledge the risks on the WhatsApp Web screen. |
| *Not running* for more than a minute after acknowledging | Check that the WhatsApp settings for all facilities have WhatsApp on and `whatsapp-web` chosen (a change may still wait for its second administrator), and that the server running the jobs is up. |
| *Failed*: no browser | Install Microsoft Edge or Google Chrome on the server that runs the jobs, or set `HealthCare360:WhatsAppWeb:BrowserPath`. |
| *Waiting to be linked* for long | Scan the code with the hospital's phone; System health warns after `alertAfterMinutes`. |
| *Phone offline* | The phone must be on and online now and then (WhatsApp unlinks devices whose phone has been away for about two weeks). |
| *Logged out* | Someone unlinked the device from the phone, or WhatsApp did: press Relink and scan. If it keeps happening, WhatsApp may be restricting the number. |
| Messages *Failed* with "not on WhatsApp" | The number has no WhatsApp account; nothing more is tried for that message. |
| Messages wait with "daily cap" | The day's cap was reached; they go the next day, in the order they were queued. Raising the cap raises the risk of a ban. |
| Sends fail after a WhatsApp update | See *When WhatsApp changes its page*; meanwhile choose the Cloud API or the simulator. |
| The number was banned | Choose the Cloud API (`meta`) for a number registered with Meta; WhatsApp does not unban on request from HC360. |

## Not built

* A *wa.me* link with the message's text for staff to send by hand when the provider is down: the delivery log
  (Notifications › Delivery log) keeps neither the message's text nor the full number, and showing them would need a
  guarded, audited read of the queued message that this work did not add.
* Quiet hours (no such rule exists for any channel).
* Images, audio, location, contacts and groups: text and documents only.
