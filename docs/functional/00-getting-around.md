# Getting around HC360

This part covers what every member of staff meets before and around their daily work: signing in, the frame around every screen (the menu, search, alerts, the connection light and your user menu), the lock screen, the **Home** page, **My account** and **Tasks**. HC360 shows each person only the menu links, buttons and Home tiles their role allows. Links you may not use are hidden, not greyed out. So two people may see different menus on the same computer. The work screens themselves are covered in parts 01–09.

## How the work flows

1. Open HC360 in HC360 Desktop or a browser and **Sign in** with your hospital user name and password. Add the 6-digit code from your authenticator app if your account uses two-step verification.
2. If HC360 asks for it, choose a new password or turn on two-step verification first. Nothing else opens until you do.
3. You land on **Home**. It shows your shortcuts and live tiles for your role.
4. Move around with the left-hand menu, or press **Ctrl+K** and type a UHID, mobile number, ABHA number, part of a name or a screen name.
5. Watch the bell for alerts and the **Tasks** count for work waiting for you.
6. Step away and the screen locks on its own after the idle time (10 minutes unless the hospital changes it). Press **Ctrl+Shift+L** to lock it yourself. Unlock with your PIN or password.
7. At the end of the shift use **Sign out** from your name at the top right. On a shared computer, closing the browser tab does **not** sign you out.

- Session: Signed in → Locked (idle or **Ctrl+Shift+L**) → Unlocked. Side exits: **Sign out**, or ended by HC360 (too many wrong unlock tries, signed out from another device, password changed).
- Task: **Open** → **In progress** → **Done**. Side exits: **Blocked** → resumed; **Cancelled**; a done or cancelled task can be **Reopened**.

## Screens

### 1. Sign in
**Where:** the first page of HC360 · **Route:** `/login` · **Used by:** all staff

**Purpose.** Signs you in to the hospital's HC360 server.

**What it shows.**
- On the left: "HyFib HealthCare360", the hospital's name, three promises (an encrypted and audited connection; work that is not lost if the WiFi drops; each role sees only the screens it needs) and the server name and version.
- The **Sign in** card ("Use your hospital user name and password.").
- A status line: "Connected to *server*", or "Cannot reach the server. Check the WiFi connection."

**What you can do.**
- **Sign in** — **User name** and **Password** are both required. The eye button shows or hides the password, and a "Caps Lock is on" warning appears when needed.
- **Two-step verification** step — enter the 6-digit **Verification code** from Microsoft or Google Authenticator, then **Verify**. The button works only once 6 digits are typed, and a wrong code clears the box. **Use a different account** goes back.
- "Forgot your password? Ask the IT help desk to reset it." There is no self-service reset.

**Rules and checks.**
- Five wrong passwords lock the account for 15 minutes. Passwords have at least 12 characters.
- Two-step verification is compulsory for hospital administrators, HR managers, accountants, system administrators and anyone given an administrative right. CRM and quality staff need it when they administer their area.
- Codes change every 30 seconds. A phone with the wrong time gives wrong codes.
- A lost phone goes to the IT help desk. An administrator resets two-step, a second administrator approves the reset, and you set it up again at your next sign-in (→ see 09-people-insights-admin.md, Approvals).
- After signing in you go back to the screen you asked for, but only if you opened it yourself. Otherwise you go to **Home**, so a shared computer never opens the previous user's patient.

### 2. Restricted session (new password or two-step required)
**Where:** shown instead of the app right after sign-in · **Route:** — · **Used by:** any user it applies to

**Purpose.** Makes you fix your account before you can work. The server refuses every other request until you do.

**What it shows.**
- "Choose a new password" — shown after a temporary password from the help desk, or when your password appears in lists of leaked passwords.
- "Turn on two-step verification" — shown when your account has administrative or financial rights and two-step is off.

**What you can do.**
- Set the new password, or set up two-step, using the same forms as **My account** (screen 9).
- **Sign out**.

### 3. The app frame and menu
**Where:** around every screen · **Route:** — · **Used by:** all staff

**Purpose.** Gets you to any screen and keeps you aware of alerts, connection and who is signed in.

**What it shows.**
- Top bar, left to right:
  - the menu button (**Hide navigation** / **Show navigation**);
  - the HC360 name, which goes to **Home**;
  - **Search patients or screens** (**Ctrl+K**);
  - the assistant (screen 5);
  - the connection light (screen 6);
  - the bell (screen 7);
  - your name, which opens the user menu (screen 8).
- Left menu: **Home**, then up to twelve sections in this order: Patient services, Clinical, Diagnostics, In-patient, Pharmacy & stores, Billing & finance, Virtual care, Support services, Engagement & quality, People, Insights, Administration.
  - A module with one screen shows as a single link. A module with several screens opens to show them.
  - One group is open at a time, and the group of the screen you are on opens by itself.
  - **Tasks** carries a count of your open tasks, shown in red when one is overdue.
- On narrow screens (under about 1024 pixels wide) the menu slides over the page instead.
- When administration needs HC360 Desktop, the menu says so: "Users, roles, settings, devices, backups, integrations and the audit log open in HC360 Desktop on a computer IT has enrolled." In HC360 Desktop, **Enrol this computer** below it opens the window for the one-time code (also in the menu of the HC360 icon beside the Windows clock). Sign out and in again afterwards.

**Rules and checks.**
- Leaving a screen with unsaved changes asks "Leave without saving?". **Stay** keeps you there. The browser also warns before the tab closes.
- When another HC360 window on this computer switches facility, this window shows "Now working in *facility*" with **Go to the home screen** and **Dismiss**.
- "Not printed yet": a notice that a document is waiting in a paused, offline or faulty printer's queue (HC360 Desktop only; a browser cannot tell).

### 4. Search and jump (command palette)
**Where:** top bar › **Search patients or screens**, or **Ctrl+K** · **Route:** — · **Used by:** all staff (patient search needs `patients.read`)

**Purpose.** Finds a patient or a screen without using the menu.

**What it shows.**
- The box says "Search patients by UHID, mobile, ABHA or name, or jump to a screen". Staff who may not read patients see "Jump to a screen".
- **Patients**: up to 6 matches once you type 3 characters. Each shows the name, UHID, age and sex, and a partly hidden mobile number.
- **Screens**: menu links and Home shortcuts that match the words typed.
- "No matches. Try a UHID, a 10-digit mobile number, an ABHA number or part of a name."
- Staff who may not read patients who type 3 characters or more see "Your role cannot search patients, so no patient was looked for. Ask your administrator to add "Search and view patient demographics" to your role." This tells them the patient may well be registered, and what the administrator adds in Administration › Roles.

**What you can do.**
- Use ↑ ↓ to move, Enter to open and Esc to close. A patient opens their profile (→ see 01-op-front-desk.md, Patient profile).

### 5. Assistant
**Where:** top bar, next to search, or **Ctrl+Space** · **Route:** — · **Used by:** Doctor, Nurse, Front office (`ai.assistant.use`)

**Purpose.** "Say or type a command" to open screens or find things by voice or text.

**Rules and checks.**
- The conversation is kept only while you stay signed in. It is not saved.
- How the hospital controls AI use is covered in → see 09-people-insights-admin.md.

### 6. Connection light, offline banner and offline copy
**Where:** top bar · **Route:** — · **Used by:** all staff

**Purpose.** Tells you whether your work can be saved right now.

**What it shows.**
- The light reads one of:
  - **Connected** (green);
  - **Connection is weak** (amber);
  - **Offline** (red);
  - **HealthCare360 database down**.
- Click the light for details: the server (Reachable / Answering, but its database is not / Not reachable), live updates (On / Off (retrying) / Connecting…), the network (cable speed, or WiFi name and signal %) and the last contact. HC360 checks the server every 15 seconds.
- When the connection is lost, a banner appears with a title: "This computer is offline", "Cannot reach the HealthCare360 server" or "HealthCare360 cannot reach its database".
  - It reassures you that unsaved work stays on the screen. Saving again with the same details does not save twice.
  - If you changed anything, first check whether the earlier save went through.
  - **Check again** retries. Screens refresh by themselves when the connection returns.
- "Saving is paused" (the hospital's standby server is in charge): you can still look things up, IT has been told, and **Check again** retries.
- After 15 seconds on a weak link: "Live updates are paused" (queues, bed boards and alerts may be out of date) or "The WiFi signal is weak". You can hide this message.

**What you can do during an outage.**
- If this computer holds an offline copy, the banner shows "Read-only copy: ward sheets and medicines as of *time*" and **Open the offline copy**. Nothing can be saved there; record on paper.
  - A copy more than an hour old warns you to check medicines against the paper drug chart (MAR).
  - The copy refreshes every 15 minutes and is wiped when you sign out.
- Without a copy: "No offline copy on this computer". Work from the printed pre-downtime pack and paper forms (→ see 01-op-front-desk.md, Downtime continuity).

### 7. Notifications (the bell)
**Where:** top bar bell · **Route:** — · **Used by:** all staff

**What it shows.**
- The number of unread alerts, up to 99+.
- The **Notifications** panel: unread alerts in bold, and critical alerts with a red edge.
- When there is nothing new: "You're all caught up — New alerts and updates will appear here."

**What you can do.**
- Click an alert to mark it read and open the screen it is about.
- **Mark all read**.

**Rules and checks.**
- In HC360 Desktop a Windows notification also pops up when HC360 is in the background. A browser shows alerts only inside HC360.

### 8. User menu (your name, top right)
**Where:** top bar › your name · **Route:** — · **Used by:** all staff

**What it shows.** Your name, roles and current facility.

**What you can do.**
- **My account and security** — opens screen 9.
- **Lock screen** (**Ctrl+Shift+L**) — locks this computer at once. HC360 Desktop also locks when Windows is locked or a terminal is switched off, and comes back locked when it is opened again.
- **Printers on this computer** (HC360 Desktop only; Printers on this terminal at a vCloud or Remote Desktop terminal) → see 09-people-insights-admin.md, Printers.
- **Facility** — shown only to staff who work at more than one branch. Pick another branch: HC360 first asks about unsaved changes, then opens **Home** for that branch. If the switch fails: "Could not switch facility".
- **Appearance** — **Same as Windows**, **Light**, **Dark** or **High contrast**.
- **Sign out** — warns if unsaved drafts on this computer would be removed, and wipes the offline copy.

### 9. My account
**Where:** user menu › **My account and security** · **Route:** `/account` · **Used by:** all staff

**Purpose.** "Your profile, password, two-step verification, lock screen and signed-in devices".

**What it shows.** Your name, role badges and whether two-step verification is on or off, and four tabs.

#### Tab: Password
- **Current password**, **New password** (12–128 characters, different from the current one) and **Confirm**, then **Change password**.
- The server also refuses leaked passwords, common words, your own name and passwords you used before.
- Changing the password signs you out of your other devices.

#### Tab: Two-step verification
- When off:
  1. Type your password and choose **Set up two-step verification**.
  2. Scan the QR code with Microsoft or Google Authenticator. You can also copy the key.
  3. Type the 6-digit code and choose **Turn on**. Your other devices are signed out.
- When on: **Turn off**, with your password. Where two-step is compulsory for your account, the button is still shown but HC360 refuses with "Your account requires two-step verification."

#### Tab: Lock screen
- **Set PIN** / **Change PIN**: a PIN of 4–8 digits, confirmed, plus your password. The PIN only unlocks the lock screen; it never signs you in.
- "Windows Hello or fingerprint":
  - **Set up this device** asks for your password and a name for the device. It is offered only where the hospital allows it and the computer supports it.
  - Remove a device from the list ("Remove this device?").
  - Shared kiosk computers carry a warning.

#### Tab: Signed-in devices
- A table of Device ("This device", "Locked"), Network address, Signed in and Last used.
- **Sign out** a single device, or **Sign out everywhere else**. Both ask for your password again.

### 10. Lock screen
**Where:** over every screen after the idle time, or **Ctrl+Shift+L** · **Route:** — · **Used by:** all staff

**Purpose.** "The screen was locked to protect patient information". Your open screens stay as they were behind it.

**What you can do.**
- Unlock with your **PIN** or **Password**, then **Unlock**. Switch between them with "Use my password instead" or "Use my PIN instead".
- **Unlock with Windows Hello** — only if the hospital allows it, this device is set up and the server is reachable.
- "Not *your name*? Sign out" — for when someone else needs the computer. Your drafts stay sealed for you.
- During an outage, **Open the offline copy** using the PIN or password checked on this computer, with a limited number of tries.
  - The copy shows over the lock and closes on the idle timer.
  - When the server returns: "HealthCare360 is back — Close the copy and unlock the screen to carry on."

**Rules and checks.**
- Locking and unlocking apply to every HC360 window on the same computer.
- Too many wrong tries end the session. Offline: "Too many wrong tries… Work from the printed pre-downtime pack."

### 11. Home
**Where:** menu › **Home**, or the HC360 name · **Route:** `/` · **Used by:** all staff

**Purpose.** Your starting point: shortcuts and live tiles for your role.

**What it shows.**
- "Good morning / afternoon / evening, *first name*", today's date (India time) and your facility.
- Shortcut cards (quick actions), each with an icon, a label and one line of explanation. See the table below.
- Live tiles (widgets) in a four-column grid.
  - A tile that cannot load shows its own error; the rest of Home keeps working.
  - Tiles refresh by themselves.
- With no shortcuts or tiles: "Welcome to HealthCare360 — Use the navigation on the left, or press Ctrl+K to find a patient or a screen."

**Rules and checks.**
- A shortcut or tile appears only if your role holds its permission. Some also need a hospital feature switched on under Hospital setup › Features.
- The switches that matter here are video consultations (`telehealth`, on by default), the patient portal (`patientPortal`, on by default) and ABDM / ABHA (`abdm`, off by default).

### 12. Tasks
**Where:** Patient services › Tasks › **Tasks** · **Route:** `/tasks` · **Used by:** every staff role (`tasks.read`; creating tasks needs `tasks.create`, which the same roles hold)

**Purpose.** "What has to be done next, by whom, and how long it has waited."

**What it shows.**
- Tabs:
  - **My tasks**;
  - **Queues** (tasks waiting for a role, such as the Nurse or Cashier queue);
  - **All tasks** (`tasks.manage`, hospital administrator by default).
- Columns:
  - Task (its title, with the patient's UHID and name);
  - Priority (**Urgent**, **High**, **Normal**, **Low**);
  - Status (**Open**, **In progress**, **Blocked**, **Done**, **Cancelled**);
  - With (a person, or "*role* queue");
  - Due ("(overdue)" in red).
- 25 per page.

**What you can do.**
- **New task**:
  - Fields: "What has to be done" (required, up to 200 characters); Details; Priority; a person ("Assign to a person"), or "Or to a role queue" (Nurse, Doctor, Pharmacist, Cashier, Front office, Housekeeping, Lab technician, or a role you type); the patient (optional); Due.
  - Messages: "Enter what has to be done." / "Choose a person or a role queue."
  - **Create**.
- Open a task to see:
  - its badges (status, priority, **Overdue**, "Escalated (level n)");
  - Assigned to, Patient, Opened, Due, how long it Waited and its Turnaround;
  - any reason it was blocked or cancelled;
  - comments and history.
- Buttons in the task, as its state allows:
  - **Start** / **Resume**;
  - **Take it** (from a queue);
  - **Block** (reason required);
  - **Complete** (optional note);
  - **Cancel task** (reason);
  - **Reopen** (reason).
- **Add comment** (up to 1,000 characters).

**Rules and checks.**
- Tasks tied to the out-patient journey open and close by themselves as the work is done: taking vitals, the consultation, dispensing and settling the bill.
- The history records every step (opened, assigned, started, blocked, resumed, completed, cancelled, reopened, escalated) with the person's name, or "System".

### 13. Task turnaround
**Where:** Patient services › Tasks › **Task turnaround** · **Route:** `/tasks/turnaround` · **Used by:** hospital administrator (`tasks.manage`)

**Purpose.** Shows how quickly each kind of task gets done.

**What it shows.**
- **From** and **To** dates, the last 7 days by default.
- Per kind of task: Completed, Average, Median, 90th percentile, Average wait and Late.

## Dashboard tiles and shortcuts

**Keyboard shortcuts.**

| Key | Where | Does |
|---|---|---|
| Ctrl+K | anywhere | Search patients or screens |
| Ctrl+Space | anywhere (assistant users) | Open the assistant |
| Ctrl+Shift+L | anywhere | Lock the screen |
| Ctrl+S | registration and other long forms | Save |
| F2 | Appointments / Patient queue | Book appointment / call the next patient |
| Alt+← / Alt+→ | Appointments, Calendar | Previous / next day (or week) |
| / | Appointments | Jump to the search box |

**Home shortcuts (quick actions).** These are the default roles that see each one. The hospital administrator sees nearly all of them.

| Shortcut | What it says | Seen by (default roles) |
|---|---|---|
| Register patient | New UHID with duplicate check | Nurse, Front office, Billing, Insurance desk |
| Find patient | By UHID, mobile or name | nearly all clinical and desk roles |
| Book appointment | Find a free slot with a doctor | Doctor, Nurse, Front office, CRM executive |
| Patient queue | Call the next token | Doctor, Nurse, Front office |
| Book health check-up | Package, date and the day's itinerary | Front office |
| My patients | Today's queue, results and unsigned work | Doctor, Nurse, MRD officer |
| Video consultations | See who is waiting and join (only when video consultations are switched on) | Doctor |
| Admit patient | Choose a bed and print the wristband | Doctor, Nurse, Front office |
| Medication round | Doses due now on your ward | Doctor, Nurse |
| OP billing | Bill a visit and collect payment | Front office, Billing, Cashier |
| Collect deposit | Advance for an admitted patient | Billing, Cashier |
| Dispense prescriptions / Counter sale | Open the e-prescription queue / Sell medicines over the counter | Pharmacist |
| Raise ward indent | Ask the IP pharmacy for medicines | Nurse, Pharmacist |
| Raise store indent | Request items from the central store | Nurse, Pharmacist, Store keeper |
| Stock transfers | Send stock to another store, or receive it | Pharmacist |
| Collect samples | Draw blood and print tube labels | Nurse, Lab technician |
| Enter results | Bench worklist and verification | Lab technician, Pathologist |
| Request blood | Component, units and urgency for a patient | Doctor, Nurse, Blood bank officer |
| Book surgery | Theatre, team and time with clash check | Doctor, OT coordinator |
| Take an ambulance call | Record the call and send a vehicle | Nurse, Front office |
| Dialysis board / Physiotherapy worklist / Meal round | Each department's day | Dialysis technician (also Doctor, Nurse) / Physiotherapist / Dietitian (also Nurse, Canteen manager) |
| Request sterile sets / Issue sterile packs | CSSD requests and issues | Nurse, OT coordinator, CSSD technician / CSSD technician |
| Ask for a cleaning | A spill, a terminal cleaning or anything else on the ward | Doctor, Nurse |
| Weigh a waste bag | Bar-code and weigh a bag of bio-medical waste | Nurse, Lab technician, OT coordinator, CSSD technician, Quality manager |
| Report equipment breakdown | Tell biomedical engineering | Nurse, Store keeper, Purchase officer, Biomedical engineer |
| Receive goods | Record a vendor invoice (GRN) | Store keeper |
| Code discharges | ICD-10 coding waiting after discharge | MRD officer |
| Today's follow-up calls | Call patients who are due, record the outcome | CRM executive |
| Record a complaint | Walk-in, phone or e-mail complaint, with its resolution deadline | CRM executive, Quality manager |
| Report an incident | Near miss, fall, medication error… you can stay anonymous | every staff role |
| Log a privacy request | Access, correction, erasure or a grievance about personal data | Front office, MRD officer, Quality manager |
| Apply for leave / Apply for overtime | Your balance and requests | every staff role |
| MIS reports | Census, occupancy, revenue, TAT… with Excel and PDF export | Front office, Pharmacist, MRD officer, Quality manager, Accountant, MIS analyst |
| Canteen billing | Quick sale with GST receipt | Canteen manager |
| AI usage / Test an integration / Simulator inbox | Administration checks | hospital or system administrator |

**Home tiles (widgets).** These tiles show live counts for your area:
- front-office numbers and department queues;
- appointments today and doctors' OPD load (a doctor also sees "Your OPD today");
- today's health check-ups;
- results to review and clinical tasks (Doctor);
- ward occupancy and pending discharges;
- today's collections (cash counters) and discount approvals (Accountant);
- claims pending (Insurance desk, Accountant);
- near-expiry stock;
- the pharmacy queue;
- critical results and lab turnaround;
- medical records (MRD officer);
- dialysis, physiotherapy and meal-round days;
- open incidents (Quality manager) and the privacy overview (MRD officer, Quality manager);
- equipment needing attention (Biomedical engineer);
- the canteen's day;
- video consultations today and remote-monitoring alerts;
- an analytics snapshot;
- pending HR approvals;
- system health (administrators).

Each tile follows the same permission rule as the menu link it belongs to. The tiles for parts 01–09 are described at the end of each part.
