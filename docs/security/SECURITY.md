# HyFib HealthCare360 – security overview

HC360 holds the most sensitive data a hospital has. This document explains how it is protected, what the hospital must
do, and how to report a problem. Requirement IDs refer to `docs/requirements/SRS.md` (SEC-*, PRV-*, DED-*).
[ASVS-L2.md](ASVS-L2.md) checks HC360 against every OWASP ASVS 5.0 Level 2 requirement and plans the open gaps.

## 1. Threats we design for

- **Someone else on the WiFi**, e.g. a visitor's laptop that has the password, or a compromised device. They could
  sniff traffic or impersonate the server.
- **Shared workstations**: a nurses' station left signed in, or one staff member using another's session.
- **Insiders** browsing records they have no reason to see, e.g. VIP or staff patients.
- **Stolen or lost devices**: laptops, tablets, a backup disk, the server or its disk (not encrypted: Disk encryption).
- **Ransomware or disk failure** on the Server Node.
- **Retries on flaky WiFi** creating duplicate bills, payments or orders (a data-integrity risk, not only a security one).

## 2. Controls

### Network and transport
- HTTPS only (TLS 1.2/1.3). The Server Node creates a **private hospital CA** and a server certificate naming its host
  name and addresses; the certificate is re-issued automatically when the address changes, and 30 days before it
  expires: the running server checks every six hours, so one left running for a year still serves a valid certificate.
- **HC360 Desktop and the HC360 lab agent pin the hospital CA**:
  - The server's certificate must chain to exactly that CA (through the intermediates the server sends, if any), be
    issued for a TLS server (serverAuth), and name the host being contacted.
  - The public Windows trust store is not consulted.
  - The CA fingerprint is confirmed by a person, or pre-set by IT policy, when a workstation is set up. A certificate
    that contradicts IT's fingerprint, or the one the server announced on the network, is refused outright.
  - The lab agent runs unattended, so its fingerprint is always given by IT at installation; enrolment stops if the
    server's CA does not match it. Every call the agent makes, its analyser relays included, is pinned the same way.
  - A CA rollover keeps the pins, in two steps (docs/deployment/CA-ROLLOVER.md). `certificates prepare-ca` makes the
    next CA (the current one's name, a new key) and a certificate the current CA signs for that key; the server keeps
    serving with the current CA and hands both out. HC360 Desktop and the lab agent hold the next CA as a second pin
    only on the current CA's word (`WindowsInterop/Trust/HospitalCaSuccession`): over a connection already pinned to
    the current CA they fetch what the server hands out, and take a CA only when it is in the pinned CA's name, with
    another key, and comes with a CA certificate for that name and key that the pinned CA itself signed, valid now. A
    CA in the hospital's name signed by its own key, by another hospital's CA, or not a CA, is refused. Each reports in
    its heartbeat the CAs it holds. `certificates switch-ca` is refused while any device seen in the last 30 days, and
    not revoked, does not hold the next CA, as the database says; it then makes the next CA the server's. Devices pin it
    within six hours, and keep the CA it replaced as a second pin until it expires (`Trust/HospitalCaPins`, one copy of
    the check for both apps), so a standby not switched yet still serves them. Nothing else is trusted more: a device
    trusts the CA it pins, the next CA its pinned CA vouched for, and the CA its pinned CA replaced, and a device that
    pins another CA still refuses the server. A CA whose key may have been seen is never rolled over, since whoever
    holds the key could sign a "next" CA of their own: it is replaced (`certificates new-ca`), and every device set up
    again.
  - The server only ever sends its own certificate, and nothing is put into the Server Node's certificate stores: no
    rollover depends on what Windows' TLS would send with it.
  - A device builds the chain from what the server sent in the handshake and its pinned CAs only. Windows also takes
    certificates from the computer's own stores to build a chain; whether the server is trusted does not depend on what
    happens to be there. The certificate probe checks the same way.
  - An IT policy fingerprint (HC360 Desktop) is compared with the certificate the workstation pins, not with the
    fingerprint written beside it in the user's settings file, which the user can edit. A workstation that switched in
    a rollover keeps a policy that still names the CA it replaced only when that CA's signature on the new key, kept
    since, shows it (`HospitalCaSuccession.Succeeded`). A policy that names the next CA a workstation holds has it pin
    that CA alone, from the policy's own fingerprint: nothing the policy names vouches for the CA it pinned until then.
  - WebView2, which shows the staff app in HC360 Desktop, hands the Desktop a server certificate only when Windows
    rejects it. A certificate Windows trusts would pass unchecked: one from a company's TLS-inspection proxy, say.
    So the Desktop checks the connection with its own pinned client before it loads the staff app, and every 10
    seconds after. When it is offered a certificate that is not from the hospital CA, it unloads the staff app and
    shows "HC360 stopped: the server could not be verified" until a check passes. Between two checks (10 seconds at
    most) the staff app could still use such a connection.
- Browsers keep to HTTPS for a year after their first visit (HSTS).
- The firewall opens only the HTTPS ports of the staff app (7360) and the patient portal (7361), and mDNS, and only on
  Private/Domain networks. PostgreSQL listens on localhost only, as do the API reference (7362) and the executive
  dashboard outside the hospital (7363), both off until IT turns them on. Network lab analysers need their own ports,
  which the installer opens only when asked (`-LabPorts`), limited to the analysers' addresses.
- **A warm standby** (SRS DED-20, optional) is the one machine let in to PostgreSQL from the network, and only once
  `Enable-HC360Replication.ps1` names its address: `pg_hba.conf` and the firewall take the account `hc360_replicator`
  from that address alone, over TLS (`hostssl`), with a SCRAM password; the account can stream the database and open
  none of it. The standby trusts exactly the primary's own PostgreSQL certificate (`sslmode=verify-ca`). Its PostgreSQL
  listens on localhost only, and HC360 there is disabled and refuses to start on a database in recovery. The standby
  holds every patient record, so it needs the primary's physical security (Disk encryption).
- **PostgreSQL on another machine only over TLS that checks the server** (ASVS V9.2.2): a PostgreSQL connection string
  to a host that is not this machine (localhost, 127.0.0.0/8, ::1 or a Unix socket) must say `SSL Mode=VerifyFull`, or
  `Require`/`VerifyCA` with a pinned `Root Certificate`, or the server does not start and names the setting
  (`DatabaseTls`). Npgsql's default, `Prefer`, would send patients' records and the password in clear to a server that
  offers no TLS, or to anyone in the way. `HealthCare360:Database:AllowUnverifiedRemoteConnection` lets a lab start
  without it, and System health warns while it is on (`database.tls_unverified`). Tests: `DatabaseTlsTests`.
- **Network lab analysers** cannot sign in: HL7 (MLLP) and ASTM have no authentication. Each one's address is
  therefore its check (ASVS V13.2.1): its connection must list its fixed IP address, and its port closes a connection
  from any other address before reading a byte. A connection set up before the address was required takes any address:
  the server logs a warning when it starts listening on it, and Lab setup › Analysers and System health
  (`lab.analyser_any_address`) show it as open to any device until its address is added. A connection from any other
  address is refused, not silently dropped: each refused address is listed with the analyser's status (times, first and
  last) in Lab setup, and on System health for a day (`lab.analyser_address_refused`), so a re-addressed analyser or a
  device pretending to be one is seen. Serial analysers relayed by an enrolled lab agent are unchanged.
- **The DICOM modality worklist** (off by default) listens on its own TCP port, 11112 unless changed, for the CT, MR,
  X-ray and ultrasound consoles. DICOM there has no encryption or passwords, as on most modality networks, so other
  controls apply:
  - Only modalities on the allow-list may speak, identified by their AE title and their IP address together. A
    connection from any other address is closed before a byte is read; a wrong AE title is refused.
  - Each modality sees only its own facility's studies, of the kinds it does, within a few days of today. It is checked
    again against the settings on every query, so removing it takes effect at once, even on an open connection.
  - It answers only the worklist query and the echo test: no images, no retrieval, no storage.
  - Connections, their idle time and the size of an answer are limited.
  - Every answer writes one PHI access audit entry (which modality, from where, how many patients) before anything is
    sent; if the audit cannot be written, nothing is sent. The integration log masks the patient keys of each query,
    and DICOM data is never written to the service log.
  - Refused connections are counted, and logged at most once per ten minutes per network, so a scan cannot flood the
    logs.

  The installer does not open this port. The hospital opens it for the modalities' addresses only (DEPLOYMENT.md §6),
  and should keep it on the imaging network.

### Identity and sessions
- Passwords:
  - At least 12 characters.
  - Refused when they are on public breach lists, on the common-password list, or hold the user's own name, a
    facility's name or HC360's (SRS SEC-01). The breach set is built into the server, so nothing about a password
    leaves the hospital: about 800,000 passwords from the 10 million most common in public breach compilations
    (SecLists, MIT licence), rebuilt with `dotnet run tools/build-breached-passwords.cs`.
  - A staff sign-in with a password found there, set before the check existed, must change it before anything else.
    The sign-in is audited as `auth.password_breached`, and the screen says why.
  - Stored with PBKDF2-SHA512 (210 000 iterations).
- **Wrong passwords and codes** (ASVS V6.1.1, V6.3.1):
  - Each address may try to sign in, or give an authenticator code, 10 times a minute. A phone number may be sent 3
    portal codes in 15 minutes, and an address may ask for 5.
  - An account locks for 15 minutes after 5 wrong passwords or authenticator codes in a row. Each further 5 double the
    lock, up to 24 hours. A wrong code counts like a wrong password, whichever sign-in attempt it comes in, because
    whoever is guessing codes knows the password. So does a wrong password given again to confirm an action (changing
    the password, setting a PIN, two-step verification, signing out sessions, key and backup actions), because whoever
    guesses there holds a session, say on a workstation left signed in, but not the password. While the account is
    locked, no password is accepted there either.
  - Attempts sent at once, from many machines, are judged one at a time under a lock on the account, so each guess
    counts and none gets in once the account is locked. The same holds for each portal code's five tries, a session's
    five PIN tries, the three portal codes a number may be sent in 15 minutes, and the single use of an enrolment
    code.
  - Failures are forgotten after 24 hours without another, so the occasional mistyped password does not add up to ever
    longer locks.
  - A locked account gets the same answer, after the same work, as a wrong password, so a response never confirms that
    an account exists or is locked. A lock only delays its owner: it ends by itself, and an administrator can unlock
    the account from Administration › Users.
  - Settings: `HealthCare360:Security:MaxFailedLogins`, `LockoutMinutes` and `FailedLoginResetHours`.
- **Two-step verification (TOTP)** (ASVS V6.3.3):
  - Required of the SuperAdmin, HospitalAdmin, Accountant and HrManager roles, who run the hospital, its accounts and
    its payroll. Roles listed in `HealthCare360:Security:MfaRequiredRoles` are required as well; the setting adds to
    these four and cannot remove them.
  - Required of anyone holding an administrative permission (all-access, or any `admin.` permission), whatever their
    roles are called (`MfaForAdministration`), so a custom role with administrative rights needs it too.
  - Required of anyone given the executive dashboard outside the hospital (`analytics.executive.remote`): every sign-in
    there asks for a code.
  - Until it is set up, such an account can do nothing else after signing in, and it cannot be turned off.
- **Temporary passwords** (account recovery: there is no self-service reset) are 12 random characters, or the
  administrator's choice when creating an account. They must be replaced at first sign-in, and stop working after 72
  hours (`TemporaryPasswordHours`); a new reset then gives out another. The first administrator's one-time password is
  written to a file only administrators can read, and the file is deleted once the password is changed.
  - **A reset goes to the account's holder, not the administrator** (MAKER-CHECKER.md, slice 4): an administrator shown
    a colleague's temporary password could sign in as them, and doctors and nurses need no second step by default. The
    reset sends it to the account's own mobile number by SMS and to its e-mail address (`auth.temporary_password`; the
    outbox drops a message not sent before the password expires), and tells the administrator only where it went,
    masked ("mobile +91******3210").
  - For an account with neither, the administrator enters the holder's own mobile number or e-mail address with the
    reset, and it waits for a second administrator who holds `admin.grants.approve` (`identity.password_reset`), who
    sees them in full to check they are the holder's; nothing changes until then. Approving makes them the account's
    and sends the password there the same way. Nobody is shown it, the approver included: the answer to the approval and
    its outcome say only where it went, masked. The audit names both administrators. A hospital still setting up, with
    one administrator who may approve, makes it at once, as other account changes.
  - Either way the sessions end, the PIN and the quick-unlock devices go, and the password must be changed at the next
    sign-in. Enter a mobile number for every member of staff, so a reset does not wait.
- **Notices** (ASVS V6.4.3): when a password is changed or reset, or two-step verification is turned on, off or reset,
  the account's holder is told in the app and, when the account has an e-mail address, by e-mail
  (`auth.credentials_changed`). When the account's mobile number or e-mail address changes, the number and address it
  had before are told, by SMS and e-mail, naming the new ones masked (`auth.contact_changed`). Someone who did not make
  the change can tell IT at once.
- **No fixed first password outside development** (ASVS V6.3.2): `HealthCare360:Bootstrap:AdminPassword` and
  `RequirePasswordChange`, and the demonstration accounts that share that password, work on development machines only.
  Elsewhere they are ignored and the server logs a warning.
- Access tokens:
  - ES256-signed, valid for 10 minutes, held only in memory.
  - Refresh tokens are opaque and rotate on every use, in an HttpOnly, Secure, SameSite=Strict cookie.
  - The staff app, the patient portal and the executive dashboard outside the hospital have addresses of their own
    ("Separate addresses" below) and separate refresh cookies (`hc360_rt`, `hc360_prt` and `hc360_ert`), so signing in to
    one never replaces another's session. Browsers send a host's cookies to every port of it, so each address reads only
    its own app's cookie: the portal's address renews only portal sessions, and nothing there can renew a staff session.
    The executive dashboard's address renews only its own sessions, whose access tokens are marked as such (`cli`): they
    are refused at every other address, and no other token works there.
  - A refresh token presented after it was spent ends the whole session, and is audited as critical. A retry within
    60 seconds (a response lost on the WiFi link) is re-issued a token once. The token it replaces is retired, so if a
    copy was being replayed, the real client's next refresh ends the session for both. The app's windows on one
    computer share the cookie, so they take turns to refresh (a Web Lock only that address's windows share): two
    refreshing at once, as all do when the screen is unlocked in one, would present the same token, and the browser
    could keep the retired one and sign everyone out.
- **Sessions** (ASVS V7):
  - **How long:** a session ends 12 hours after sign-in (one clinical shift), or after 2 hours nobody has used it. A
    patient portal session ends after 20 minutes unused, because portals run on shared and family phones, and one of the
    executive dashboard outside the hospital, which has no lock screen, after 15
    (`HealthCare360:ExecutiveDashboard:SessionIdleMinutes`, at most 60). Together with the lock below, these meet NIST SP
    800-63B at AAL2: sign in again within 12 hours, and give a secret again
    after 30 minutes unused. The server will not start with `HealthCare360:Security:SessionHours` above 12 or
    `AccessTokenMinutes` above 15 (SRS SEC-02); it names the setting to change (`PlatformOptionsValidator`).
  - **What counts as use:** a key press, click, touch or scroll in the app, which the app reports with each token
    refresh. The refresh itself does not count, since the app refreshes every few minutes in the background. A video
    consultation in progress counts as use on the portal. A phone or computer that slept was not in use: on waking, the
    app looks how long that was before it counts the first touch. The executive dashboard's pages run on devices outside
    the hospital, so there the server keeps the time itself as well: a session not refreshed for the idle limit and an
    access token's life (10 minutes) ends, whatever use the page then reports.
  - **Idle lock:** staff screens lock after 10 minutes unused (the `ui.idleLockMinutes` setting; 0 turns it off), and
    staff unlock with a PIN or their password. HC360 Desktop also comes back locked each time it is opened, and locks
    when Windows is locked or the terminal's session is disconnected, so where staff share a Windows account the next
    person never finds a colleague's session open (kiosks excepted; with the idle lock off it opens unlocked). The
    server keeps the lock: until the session is unlocked, its requests
    are refused (423) and live updates stop, so hiding the lock screen opens nothing. The server also locks a session
    the app did not lock, at the next refresh that reports 10 minutes unused. Five wrong PINs or passwords end the
    session. A PIN is 4 to 6 digits, not all the same or in sequence, and setting one needs the password; an
    administrator's password reset clears it, since whoever knew the old password may know it. Locking and unlocking
    are audited. Each facility can have its own lock time (`ui.idleLockMinutes` set for the facility). The screens
    stay as they were behind the lock, with whatever was typed and not yet saved: what they ask the server for while
    locked waits, and is answered once unlocked. The app's windows on one computer (browser tabs, HC360 Desktop's
    second windows) share the session: use in any of them keeps all unlocked, and locking or unlocking one does the
    same to the others.
  - **The offline copy from a locked screen** (docs/modules/downtime.md): during an outage nothing can unlock the
    screen, so it opens the read-only offline copy over the lock, which stays, after checking the PIN or password on the
    computer. What it checks against is kept at the user's last sign-in or unlock there that the server accepted, never
    the secret: PBKDF2-HMAC-SHA512 (210,000 rounds, as the server hashes PINs, with a random 16-byte salt each time),
    sealed with HMAC-SHA-256 under a key derived (HKDF) from the user's session key (`AuthResult.draftKey`), which is held
    in memory only. So what is on the disk cannot be tried against guesses away from a live session of its user; only
    salted and hashed, a PIN of 4 to 6 digits would fall to them in seconds. One user's verifiers are kept at a time:
    another user's sign-in wipes them, as do signing out, a session ending while the server can be reached, and five
    wrong tries. Known limits: someone who opens the browser's developer tools on that computer during the session
    (HC360 Desktop keeps them off unless IT allows them) can take the session key from memory and guess a PIN offline,
    as they can read the copy itself; and after a PIN or password is changed on another computer, the old one still
    opens the copy on this one until its user next signs in or unlocks here.
  - **Quick unlock with Windows Hello or a fingerprint** (SRS UX-11): where the hospital has turned it on, staff can
    set up a device under My account › Lock screen and then unlock with its Windows Hello (face, fingerprint or the
    Windows Hello PIN), or Touch ID and the like elsewhere. It is WebAuthn with the device's built-in authenticator, checked by fido2-net-lib (MIT); no
    vendor or service is involved, and nothing about the face or finger leaves the device. The decisions:
    - It only resumes a session that is locked: it needs that session's token, and it never signs anyone in. A
      session that ended, or that nobody used for 2 hours, is not resumed by it, nor by the PIN or password.
    - The device must verify the person (user verification required), not only notice a touch.
    - Setting a device up needs the password, and is audited; so are removing one and each unlock. Staff can remove
      their devices; an administrator's password reset removes them all, with the PIN. An account may have 10.
    - A key works only for its owner, and only where the app is opened by the server name it was set up under (the
      WebAuthn relying party id: the host name in the address, one of the names on the server's certificate, the
      computer's name or `localhost`). WebAuthn cannot use an IP address, so opened by one the lock screen offers the
      PIN and password only. Pages must be on HTTPS (or `localhost`).
    - Each key's signature counter is kept: an answer whose counter goes back means a copied key, and is refused and
      audited as critical. Failed answers count with wrong PINs: five end the session.
    - It is off until an administrator sets `ui.biometricUnlock` to `true`, for the hospital or for one facility
      (`false` for a facility keeps it off there). The PIN and the password always work. Turn it on only where every
      staff member signs in to Windows with their own account: Windows Hello proves who owns the Windows login, not
      who owns the HC360 account. On a computer where staff share one Windows login, as at many nursing stations and
      counters, anyone who knows that login's Windows Hello PIN, or whose finger or face is set up on it, could unlock
      a colleague's locked screen. Administration › Settings says so beside the setting, and so does setting up a
      device.
    - Computers enrolled as kiosks or display boards, which everyone uses, never use it: setting up and unlocking
      there are refused (`auth.biometric_unlock_shared_device`). Where HC360 Desktop runs as a kiosk (its policy),
      setting up a device warns against it as well.
    - A known limitation: HC360 cannot tell a shared Windows login from a personal one. Tying each key to the Windows
      user name, which HC360 Desktop could report, would not help: colleagues on a shared login have the same user
      name, Windows Hello already keeps each Windows account's keys apart (a key set up under one account cannot
      answer under another), and the name would come from the page, not from the device's signature, so it would
      prove nothing. Where logins are shared, leave it off and use the PIN.
    - Refused answers are audited at once, in a transaction of their own, so the entry stays (a copied key's as
      critical) even when the unlock then finds the session ended.
  - **How many at once:** a staff account may have 3 sessions at once (the `security.maxSessionsPerUser` setting; 0
    for no limit). Signing in once more signs out the session used least recently, audited as `auth.session_limit`.
    A session of the executive dashboard outside the hospital counts among them. Patient portal accounts have no limit.
  - **Other devices:** under My account › Signed-in devices, staff see their sessions, when each was last used and
    whether it is locked. They can sign out one of the others, or all of them, after giving their password again.
  - **Everybody:** an administrator with `admin.system.manage` can sign out every session but their own, staff and
    portal, from Administration › Users, after giving their password. Use it for a suspected break-in or a leaked
    password list. It is audited as critical.
  - **Credential changes:** changing the password, or turning two-step verification on or off, signs out the
    account's other sessions. Setting up two-step verification asks for the password first.
  - **The executive dashboard outside the hospital** is checked again at each renewal, every 10 minutes at most: a
    session whose account was taken off it since, or no longer has two-step verification, or must change its password,
    ends (`auth.executive_session_ended`).
- **Administration needs an enrolled device** (SRS SEC-08). The administrative permissions (`admin.*` and all-access:
  users and roles, settings, devices, backups, integrations, the audit log, the server's own credentials) work only in
  HC360 Desktop on a workstation or tablet IT enrolled; a kiosk or queue display signs staff in, but administers
  nothing, like a browser. A browser keeps everything else its user holds:
  - The server refuses the request (403 `auth.device_required`, saying where administration works) when only an
    administrative permission allows it and the session was not signed in with an enrolled workstation's or tablet's
    credential. Any
    other permission the endpoint takes is enough anywhere. The app is given the permissions the session can use, so it
    shows no administration there, and says where it is.
  - **Approving administration obeys the same rule** (`PermissionGate`): the approvals inbox reads the permission a
    decision needs from the kind of change, and checks it as an endpoint needing it would. A kind only an administrative
    permission approves (access given, an account's password or two-step verification, contact details, a practitioner
    link, another desktop, a guarded setting, the audit trail's purge) is listed, opened and decided only on an enrolled
    workstation or tablet; elsewhere opening or deciding it is refused (403 `auth.device_required`), and a restricted
    session decides nothing.
  - Revoking a desktop ends its sessions at once; its credential then signs in as a browser does, without administration.
  - While no workstation or tablet is enrolled (a new installation, or one whose desktops are kiosks and queue displays
    only), a browser may still list the devices and make an enrolment code, and nothing else, so the first workstation
    can be enrolled.
  - **Another administration desktop is enrolled by two people** (MAKER-CHECKER.md, slice 4): whoever enrols a
    workstation or tablet decides where the hospital can be administered from. Once one is enrolled, a code for another
    waits for a second administrator who holds `admin.grants.approve` (`devices.enrollment`, 202). Approved, the code is
    made for the administrator who asked, who is at the computer: Administration › Devices shows it to them once
    (`POST /api/v1/admin/devices/enrollment-codes/requests/{id}/code`), it works once, and it expires the minutes asked
    after the approval (30 by default). It is chosen only when shown, so the approver never sees it and the server keeps
    only its hash. The first enrolment, at installation, and codes for kiosks, queue displays and lab agents, which
    administer nothing, are made at once as before.
  - The `security.administrationRequiresDesktop` setting (Administration › Settings, for the whole hospital) turns it
    off; without it, `HealthCare360:Security:AdministrationRequiresDesktop` in the server's settings file decides, on by
    default. Turned off, an administrator's password alone opens administration from any computer on the network.
- Selected roles can also be limited to **enrolled devices** for signing in at all:
  - Each HC360 Desktop has a device secret, protected with Windows DPAPI. It gets it by enrolling with a code an
    administrator makes, which is good for one device and for 30 minutes unless the administrator chose otherwise. The
    code is typed at the first start, or later in the window "Enrol this computer" opens (not on a kiosk or queue
    display). That window is HC360 Desktop's own: the staff app can ask for it (`device.enrol`), and neither gives it a
    code nor sees the secret, and a browser has no such call.
  - Administrators can revoke a device at any time.
  - Only HC360 Desktop kinds count (workstation, kiosk, queue display, tablet). An HC360 lab agent is also an enrolled
    device, but its secret sits on an unattended lab PC (protected with machine DPAPI, in a folder only SYSTEM,
    Administrators and the agent's service account can read), so it is refused for sign-in and for the desktop
    heartbeat. It can only relay the analysers assigned to it, which the server checks on every call and again every
    minute while a relay is open. Revoking it ends its relays within a minute.

#### Sign-in pathways
Every way in, for people, devices, providers and other systems, with what it takes and what stops guessing (ASVS
V6.1.3, V6.3.4). Every endpoint open to callers who have not signed in is also on the reviewed list in
`EndpointAuthorizationTests`, which fails when one is added, so a new pathway is a reviewed change to both.

What they all share:
- The keys, tokens and codes HC360 makes come from the system's secure random generator.
- What HC360 only has to check is stored as a hash: PBKDF2-SHA512 for passwords and PINs, SHA-256 for device keys,
  tokens and codes. What it must read back is encrypted with the data encryption key (Keys and certificates, below):
  authenticator (TOTP) seeds, and the webhook secrets and tokens the providers issue. A secret is compared in constant
  time, or found by its hash. The exceptions are codes printed or posted for anyone holding the paper to use, which are
  stored as they are: feedback form tokens, and report and prescription verification codes.
- An unknown account, device or code gets the same answer as a wrong one.
- Each secret allows a set number of tries, and tries sent at once are judged one at a time, so the limit holds
  however they arrive. Requests are limited as well: 10 failed staff sign-ins and 10 portal codes a minute per address,
  10 PINs and password prompts a minute per signed-in user, 5 portal code requests in 15 minutes and 60 patient links a
  minute per address, and an allowance per device for devices.
  Only failed sign-ins count, so that the staff at the terminals of one computer, who share its address, can sign in
  together. No more are judged at once than could all fail within the limit, and the others wait, so an address gets no
  more guesses than when every sign-in counted; with several servers every one still does.
  An IPv6 address from outside the hospital counts by its /64 (Rate limits, below).
- Every pathway but the analyser and modality connections is HTTPS only.

| Pathway | Proof, and its strength | What stops guessing |
|---|---|---|
| **Staff sign-in** (staff app, HC360 Desktop) | Username and password: at least 12 characters, none from breach lists. The SuperAdmin, HospitalAdmin, Accountant and HrManager roles, and anyone holding an administrative permission, also give a 6-digit authenticator code (TOTP): two factors (NIST AAL2) for them, one (AAL1) for other staff. Administration works only in HC360 Desktop on an enrolled computer. A role can be limited to enrolled HC360 Desktops for every sign-in; none is by default | The account locks after 5 wrong passwords or codes in a row, for 15 minutes, doubling up to 24 hours |
| **Executive dashboard outside the hospital** (off by default; DEPLOYMENT.md section 6) | Published through Cloudflare Tunnel, first Cloudflare Access: an identity it signs in, on the hospital's list of e-mail addresses. HC360 checks the token Access signs on every request, the pages' included (RS256, by the hospital's team, for this application, in date), and answers 403 without it. Through Tailscale, a device the hospital let into its tailnet. Then a username, password and 6-digit authenticator code, at every sign-in. Only an account given `analytics.executive.remote` by name, a Super Admin's included, with two-step verification on and no password waiting to be changed. The session opens the headline KPIs and the reports that name no patient (`analytics.executive.reports`), or the monthly report alone (`analytics.executive.monthly`), each given by name too | As staff sign-in, by the visitor's own address as the tunnel names it. For an account not given the dashboard the password is neither checked nor counted, so nobody outside can test it or lock the account; the answer is a wrong password's, after the same work (`auth.executive_refused` in the audit trail) |
| **Renewing a session** | The refresh cookie: 256 random bits, replaced on every use, sent with the `X-HC360-Client` header. A spent one presented again, past a minute's grace for a lost response, ends the session. Sessions end 12 hours after sign-in, or after 2 hours unused (portal: 20 minutes; executive dashboard outside the hospital: 15) | Too large to guess |
| **Lock screen** | The PIN (4 to 6 digits, not all the same or in sequence), the password, or, where the hospital turned it on, a device set up for it: a WebAuthn signature of a one-time challenge by the device's Windows Hello or fingerprint reader, which verifies the person first. It opens only the session it locked | 5 wrong ones (PINs, passwords and refused device answers together) end the session |
| **Password prompts** before sensitive actions | The password again, from a signed-in staff member | Wrong ones count toward the account lock |
| **Patient portal sign-in** | A 6-digit code sent by SMS to the registered number, valid 5 minutes: one factor (AAL1), as strong as the phone number | 5 tries per code; 3 codes per number in 15 minutes (the refusal, `auth.otp_throttled`, gives `retryAfterSeconds` until the next is allowed, and the portal counts down to it); a proof of work for asking for a code and for giving it (Anti-automation, below) |
| **Link to the portal** (staff send it to the patient's registered number) | Not a credential. A 128-bit token, stored as its SHA-256, valid 7 days, until a newer link is sent, and only while the record still has the number it went to (and is in use and in no protected category). It lets whoever opens it see the hospital and the number masked, and send the portal sign-in's code to that number; signing in then takes the code, as above | Too large to guess; any token that does not work gets one 404; asking for a code takes a proof of work and the sign-in's limits (5 code requests per address and 3 codes per number in 15 minutes); staff may send 3 links per patient in 24 hours |
| **Verifying a patient's registered number** (staff, at the desk, "Verify mobile") | Not a sign-in, but it decides what the number's portal account sees and whether documents go to the number. A 6-digit code goes to the number on the record (SMS, and WhatsApp once its template is switched on), entered by staff who edit patients as the patient reads it out; the record keeps its number, marked verified | As a number change's code, and sharing its 3 codes per number in 15 minutes |
| **Confirming records in the portal** (the account signed in with the number) | The patient's date of birth (as given, not one worked out from an age) or UHID, for each record on the number nobody has verified; a match shows the record and verifies its number | 5 wrong answers per number in 24 hours, counted under a lock on the number, then every try is refused until the oldest is a day old (`portal.confirm_throttled` with `retryAfterSeconds`); each try audited, nothing typed kept |
| **Changing a patient's registered number** (staff, at the desk) | Not a sign-in, but it decides where the portal's sign-in code goes. A new number becomes the patient's only with a 6-digit code sent by SMS to that number and entered by staff who edit patients (`patients.register` and `patients.contact.read`), as the patient reads it out; valid 10 minutes, stored salted and hashed. Nothing goes to the old number | 5 tries per code, judged one at a time; 3 codes per number in 15 minutes (`patient.phone_code_throttled` with `retryAfterSeconds`); made only while the record still has the number it had when the code was sent |
| **Video consultation guests** | The 256-bit token in the link sent to the patient, valid until 2 hours after the consultation's scheduled end. The link works for whoever it reaches (a forwarded SMS, a shared phone), so it only lets a person ask to join: every guest gives their own name (never filled in with the patient's) and waits until the doctor admits them, and the doctor sees each join as a person of their own, by that name and the time they joined, to admit or decline one by one; "Admit everyone" names each person first, and the warning that whoever waits joined separately comes from the server's list of who is admitted, so it stays when the patient's connection drops. Admit and Decline change a person only while they still wait, so the two never both apply, and each admission is audited with who admitted whom, by the name they gave (a warning). A guest admitted by mistake can set up video only with the doctor, never with the patient's browser: a patient-side connection's offers, answers and ICE candidates go only to the doctor's connections, and the patient's page takes signalling only from a clinician. Such a guest can be removed from the call: every connection of theirs leaves it and their credential stops working (audited, as declining is); one removed just as their browser comes back, or as their screen catches up, is told they are out of the call and given none of its chat. A patient-side connection is checked at every chat or signalling call, so one declined or removed can send nothing even if its client ignores being told, and the doctor's screen closes its video link to a guest it removes at once; with several servers and Redis away at that moment (SCAL-02), a removed connection the removal could not reach may still receive the room's chat until it catches up or disconnects. A guest whose connection dropped goes straight back into the running call only with the re-join credential its browser was given: 256 random bits, in the answer to its join, kept by the guest page for that tab and never in the link, stored as its SHA-256 for that consultation, and working only once the doctor has admitted that guest and while the call is in progress. A second person with the link, or the patient in a new tab, waits. The link reveals nothing of the patient: a guest sees only the name they gave. The link opens only the calls a guest's page makes: the joins for staff and portal users check the caller's sign-in and permissions, and admitting and declining check for the doctor's seat, so a guest is refused them whether or not they have joined (each hub method checks its caller itself: Authorisation and privacy, Live updates) | Too large to guess; 5 failed joins per link and 20 per client address, counted across connections and servers (the cluster store, which keeps neither the address nor the link), refuse every new guest join of that link, or from that address, for 15 minutes, logged without patient details or the address; a guest already admitted, coming back with its credential, is never refused by it (the credential is checked first, and the token only once it matched). A new link has a count of its own, but resending does not stop someone who holds the session id, which stays in the address bar and history of every forwarded link, from locking it again; the admitted patient is not kept out by that. A connection refused 5 times is closed |
| **Enrolling a workstation or lab PC** | A code an administrator makes: 8 characters from 31 (about 40 bits), good for one device, for 30 minutes by default (5 minutes to 24 hours) | Too many to try in its lifetime at 60 a minute per address |
| **HC360 Desktop and lab agents** | The device's id and its 256-bit secret, kept with DPAPI. Lab agents never sign anyone in, and relay only their own analysers. HC360 Desktop asks for and downloads its update with the same credential; what it gets is HyFib's signed package, which it checks itself (Release signing key, below). Revoking the device stops it | Too large to guess; the update allows 30 requests in 15 minutes per device |
| **Attendance terminals, JSON punch API** | The serial number and a 256-bit device key | Too large to guess |
| **Attendance terminals, ADMS** (ZKTeco, eSSL) | The serial number, which is printed on the terminal, and its fixed IP address when one is set: the ADMS protocol carries no key. This is the weakest pathway. Without an address, anyone on the network who knows a serial number can add punches in its name, so set the address of every terminal that pushes over ADMS in HR › Terminals (ASVS V6.3.4) | Only registered, active serials; refusals are logged |
| **Patient monitors and their gateways** | A device key of 256 random bits that names its device | Too large to guess |
| **Network lab analysers** | The analyser's fixed IP address, and, for a connection that asks for it, the device itself before a message is read: a shared secret's HMAC-SHA256 answer to a fresh 128-bit challenge (the secret never crosses the network; kept encrypted, as the gateway must check answers), or a client certificate whose SHA-256 fingerprint is approved for the connection (mutual TLS, TLS 1.2/1.3, the LAN certificate as the server's). A serial analyser's lab agent must be approved for its connection too. A device not approved is refused and listed (at most 20 unknown ones per connection); one person adds it and another approves it (`lab.device`); revoking is immediate. Connections saved before this keep `None` (the IP allow-list only) until the lab chooses, and say so | Wrong answers counted on the device's row and logged; 10 seconds to answer |
| **Modality worklist** (DICOM) | The modality's AE title and IP address together, from the allow-list | Other addresses are closed before a byte is read |
| **Payment gateway callbacks** | An HMAC-SHA256 signature of the body with the webhook secret | Too large to guess; refusals are logged |
| **SMS delivery receipts** | MSG91 and generic gateways: a shared token in the address (`?token=`), and the gateway's addresses if an allow-list is set. Twilio: its `X-Twilio-Signature` (HMAC-SHA1, Twilio's scheme) | As strong as the token; refusals are logged |
| **WhatsApp callbacks** (Meta) | An `X-Hub-Signature-256` (HMAC-SHA256 of the body with the app secret); the verify token for Meta's subscription check | Too large to guess; refusals are logged |
| **FHIR API** | SMART on FHIR (App Launch 2.0, Backend Services): an opaque access token of 256 random bits, 15 minutes, stored only as its SHA-256, from `POST /oauth2/token`. Apps: authorization code with PKCE (S256 only), the code single use for ten minutes, issued after a staff member who holds `fhir.read` authorizes the app in the staff app; a code presented twice revokes the token it bought. Backend services: client credentials with a JWT client assertion signed by a public key registered for the client (RS384, ES384, RS256, ES256; RSA 2048+ or EC P-256/P-384; at most 5 minutes; `aud` the token endpoint; each `jti` accepted once). Clients are registered by one administrator (`fhir.clients.manage`) and issued nothing until a second approves (`interop.smart_client`); suspension revokes every token at once. Tokens read only the FHIR API, as the account they were issued for, so its permissions, its facility and each patient's consent still apply, and their scopes narrow it further. Partners not yet moved keep a staff sign-in whose roles hold `fhir.read`; a client registered to replace an account's password sign-in makes the FHIR API refuse that account's sessions (`smart-required`) | Assertions: signature, one use; codes: PKCE verifier, one use; refusals audited (`smart.token_refused`) |
| **Patient links** | Feedback forms: a 128-bit token on the hospital's QR poster, which any patient may answer. Feedback invitations: 128 bits, 14 days, one answer. Unsubscribe links: 128 bits; they only stop campaign messages. Prescription checks: 144 bits; the doctor, facility, date and prescription number, and the doctor's DSC signature (signer, certificate, SHA-256 of the signed bytes, re-checked for each answer, and its .p7s), no patient details. Report checks: 100 bits; the patient's initials and the test names, never results. Food-ordering cards at the beds (CAN-05): 128 bits, until the bed's card is renewed or retired; the menu with the ward, room and bed, never the patient; what is ordered is charged to the stay of whoever is admitted in the bed, and only once the canteen hands it over there | Too large to guess; 60 a minute per address; sending feedback, and placing a food order from a bed, also take a proof of work (Anti-automation, below); a bed has at most 3 orders open, and a stay's orders from the bed stop at `supportservices.roomOrders.dailyLimit` a day (₹2,000 by default) |
| **Server command line and database** | A Windows administrator's sign-in on the Server Node: the data folder is readable only by them, the service and SYSTEM. PostgreSQL accepts only the service's Windows account, from that machine, unless it runs elsewhere (Keys and certificates, below) | Windows |

The webhook secrets and tokens are made at each provider and saved in Administration › Integrations. HC360 does not check
their length, so use the long random values the providers generate. The rest of what anyone may call (the server's
name and certificate, the public doctor directory, the privacy notice and health checks) reveals nothing about a person
and grants nothing.

### Authorisation and privacy
- Permission-based access: every API endpoint requires a named permission, and screens hide what a role cannot use.
- **Access is denied by default.** Every endpoint states who may call it. The exceptions to a named permission are:
  - a short list open to any signed-in user, for their own account and notifications only;
  - a short list open to anyone: sign-in, patient links, and provider and device callbacks, each checked by its own
    token, signature or key.

  An architecture test checks every endpoint and holds both lists, so a new exception is a reviewed change. A request
  whose endpoint states nothing still requires sign-in.
- **Administrators cannot hand themselves more power.** Administrative permissions (`admin.*`, and the Super
  Administrator's all-access) are:
  - given only by someone who holds them;
  - protected on accounts that hold them: only an administrator with the same administrative permissions may edit such
    an account, reset its password or two-step verification, unlock it or end its sessions. A hospital administrator
    cannot take over a Super Administrator.

  The Patient role cannot be edited, so no staff permission can reach every portal account.
- **An administrator gives access alone, except to themselves** (`GrantApprovals.DecideAccess`). Someone who holds
  `admin.grants.approve` (hospital administrators by default; the Super Administrator holds everything) gives, as soon as
  they save and with nobody else asked:
  - roles or facilities added to a user, a new user's included, and a user reactivated;
  - the practitioner a new account is linked to, given with the account;
  - permissions added to a role, a new role's included;
  - a role turned off, turned back on.

  **What the hospital accepts by this** (decided 24 December 2026; before, every grant waited for a second person). Nobody
  checks a grant before it applies. One administrator could make an account with a mobile number of their own, link it to
  a doctor, and sign in as them. What is left is the record: each grant is audited as `access.granted_alone`, a warning
  with who gave it, to whom, what and why, so someone other than the administrators should read those entries regularly
  (Administration › Audit trail).

  It still waits for a second person who holds `admin.grants.approve`:
  - when someone who does not hold it gives the access, having `admin.users.manage` or `admin.roles.manage` only
    (`identity.user_grant`, `identity.role_grant`, `identity.role_activation`);
  - when an administrator gives it to themselves: to their own account, or to a role they hold, so a hospital
    administrator who widens the HospitalAdmin role waits for the Super Administrator.

  - **What waits is given when an administrator saves it.** The user or role page shows what waits as given. When an
    administrator who gives access alone saves the page, the person who asked included, it is given, and the request
    leaves the queue as withdrawn, saying who gave it (`approval.overtaken`); the one who asked is told. Requests that
    waited before this rule are closed the same way, or approved, or lapse after seven days: none is given by itself.

  What narrows access applies at once: roles, facilities or permissions taken away, a user deactivated, a role deleted, a role
  turned off (`role.deactivated`, by a holder of `admin.roles.manage`: the Super Administrator and, by default,
  hospital administrators).
  - **A grant that waits, waits only for someone who can approve it.** Nobody approves a change to their own account or a permission
    added to a role they hold, so those people are not waited for: when the only other approvers are the account a grant
    changes, or hold the role it changes, the grant is refused at once (`access.approvers_conflicted`), never given alone
    and never a break-glass. Before, it waited seven days for nobody. Each request names who may approve it, the most
    recently signed in first, with when each last signed in (`Who may approve it`), and says when none has signed in for 30
    days. A live server's System health warns when fewer than two of the people who may approve grants have signed in
    during the last 30 days (`access.approvers_away`). Who may approve is unchanged.
  - **A facility taken away applies to the sessions open in it.** A session is signed in to one facility, and its tokens
    carry it. Taking a facility from a user, or all facilities back to some, ends at once their sessions in a facility
    they no longer work in (`facility_removed`), as deactivating a user ends them all; their sessions elsewhere go on.
    Taking a facility out of use ends the sessions in it (`facility_inactive`, audited as `facility.sessions_ended`). A
    session is renewed only in a facility its user may sign in to now, so one left open, whatever changed, ends at its
    next refresh (`auth.session_facility_ended`). Before, such a session went on working in the facility for up to 12
    hours, or until 2 hours unused. A session signed in to no facility reads every facility's records, and signing in
    gives one only to a Super Administrator of a hospital with no facility in use: it ends when its user loses the role,
    at once or at its next refresh (`facility_required`), whatever facilities they keep, all of them included.
  - A role turned off gives nothing, wherever a role becomes access: no permission for any endpoint or hub, no notification
    or work sent to its holders (`PermissionHolders`), no part in approving grants. It stays assigned, and what it
    requires of its holders (two-step verification, an enrolled workstation, its idle lock, the protection of accounts
    that hold it) still applies. The Super Administrator and Patient roles are never off, and nobody turns off a role they
    hold ([ROLES.md](ROLES.md)).
  - **All facilities is a grant of its own** (`User.AllFacilities`). A user works in every facility, those added later
    included, only when given all facilities, which is access given like any widening; an empty list of facilities is
    none. Taking every facility away applies at once, and the user then cannot sign in (403
    `auth.no_facility`): a session without a facility is not limited to one. Taking all facilities back to some keeps
    those, at once. Before, an empty list meant every facility, so removing a user's last facility gave them all of
    them with nobody's approval; the upgrade gives all facilities to the users whose list was empty, so nobody loses
    access then (migration `UserAllFacilities`).
  - Only someone who holds an administrative permission gives it, alone or by approving a grant of it.
  - Nobody approves their own request (`approval.self`), nor access given to themselves (`access.self_grant`): roles or
    facilities given to their own account, or permissions added to or the turning back on of a role they hold. A grant to
    yourself, your own account or a role you hold, waits for someone else, and is refused when nobody else may approve it.
  - The approver gives what was asked, if it may still be given: the user still active (unless the grant reactivates
    them), the roles and facilities still there, and the approver allowed to manage the user and to give those roles.
  - The user and role pages show a grant that waits, with a link to its request; the one who asked can withdraw it there.
  - A hospital setting up has one person who may approve grants: until it has had two, what needs a second person is
    done at once and audited as `access.granted_alone`. From the first time it has two (`access.two_approvers` in the
    audit trail, never undone), what nobody else may approve is refused (`access.no_second_approver`). The exception is a
    Super Administrator's, done at once as a break-glass: audited as critical, and System health is critical for a day after.
    A live server with fewer than two people who may approve grants says so (`access.one_approver`).
- **Nobody takes over a colleague's account alone** (MAKER-CHECKER.md, slice 4; `AccountApprovals`). One holder of
  `admin.users.manage` could change a nurse's e-mail address, reset her password and two-step verification, and sign in
  as her; or link an account to a consultant's practitioner record and sign his notes, prescriptions, discharge
  summaries and ABDM records. Now:
  - a temporary password goes to the account's own mobile number and e-mail address (Temporary passwords, above);
  - a two-step verification reset waits for a second administrator (`identity.mfa_reset`); nothing changes until it is
    approved, and then the sessions end and the holder is told, as before;
  - another user's e-mail address or mobile number waits (`identity.contact_change`), and once it changes the old ones
    are told. A user's own contact details, saved from Administration › Users (there is no self-service screen), change
    at once, and the old ones are told too;
  - linking or re-linking an account to a practitioner waits (`identity.practitioner_link`), the new account's link
    included unless an administrator who gives access alone makes the account; taking a link away applies at once. The approver reads the practitioner linked now and the one asked, by
    name, code, kind and registration, and any other account linked to it;
  - a linked practitioner's registration number, HPR ID or signature image waits (`masters.practitioner_identity`,
    masters.md); a practitioner with no account is edited at once.

  The checker holds `admin.grants.approve` (hospital administrators by default, and the Super Administrator) and, for
  an account with administrative permissions, all of them. Unlike access given, a change to an existing account waits
  whoever makes it (`GrantApprovals.Decide`): a
  hospital that has never had two people who may approve makes it at once, audited as `access.granted_alone`; once it
  has had two, a change nobody else may approve is refused, but for a Super Administrator's break-glass. A change to
  one's own account waits for someone else, and nobody approves a change to their own account (`approval.own_account`).
  A change is made only over the account as it was asked for (`approval.stale`): over the fields it is about (the
  password and contact details, the two-step verification, the contact details, the link), not the row's version, which
  a locked-out user's sign-in attempts change too. One request of each kind waits per account (409
  `approval.already_requested`). Each is audited with both names (`user.password_reset`, `user.mfa_reset`,
  `user.contact_changed`, `user.practitioner_linked`). The user's page lists what waits, with links to the requests.
- **Restricted records** (VIP, staff, high-profile patients):
  - They need an extra permission or **break-the-glass** access.
  - Break-the-glass requires a written reason, expires, and is flagged for review. The grant is a row in the database
    (`patients.break_glass_grants`), so it holds, and expires, on every server alike.
  - Lists don't name them unless the user may open restricted records, or has break-the-glass access to that one. Patient
    search, the visit list and its search, the OPD queue and the board of patients in the hospital show the initials,
    "R. K. S. (restricted)", so the desk can tell two results apart; the waiting-area display shows the initials alone.
    The bed board, the doctor's worklist and the ward round show "Restricted patient". The worklist and the OPD queue
    also leave out the complaint (the worklist the booking reason, note title, result name and deficiency too), and the
    round leaves out the diagnosis and vital-sign details. The token, bed, UHID and safety flags stay, so the patient is
    still seen to. The message that tells every nurse in charge of a transfer asked for leaves out the reason for a
    restricted record, and for one in a sensitive category, as the transfer list leaves it out for those who may not open
    it; the UHID, the wards and the bed stay.
  - Their stored files (documents, photos, reports) follow the same rules: opening a file, or its details, by its id
    is refused (403 `patient.restricted`) until the user may open the record, so knowing a file's id is not a way in.
    So do a visit opened by its id, and the patient's visit history and payer: each opening is also recorded as access
    to the record.
  - A patient's documents (the list, attaching and removing one, and the files by id) follow the chart's rule: for a record
    in a sensitive category (HIV, mental health, MTP, sexual violence) the user does not hold, or a restricted one, they are
    refused with 403 `patient.restricted` and show nothing of the documents (name, type, date). Only doctors and nurses (by
    default) may break the glass (`patients.break_glass`), audited as critical; the front office and the insurance desk
    cannot, so for them such documents stay hidden. The refusal reads "This record is restricted: only staff allowed to open
    it can see this." and names no category, document or role (the desk is not told why the record is closed); the
    break-the-glass sentence is added, and `breakGlassAvailable` is true, only for a user who may break the glass.
    A file by id is guarded by the record kept when its patient was merged. The upload of the Documents tab (`POST /api/v1/files`
    with category `patient-document` and a patient the user may not open) is refused before anything is stored; uploads of
    other categories (the lab's outside reports, cardiology studies, insurance attachments, signed consent and LAMA forms)
    are not checked there, as those screens are served under their own rules, so the departments keep serving such patients
    (see [patients.md](../modules/patients.md)). The DPDP data summary of a
    privacy request (`GET /api/v1/privacy/requests/{id}/summary`) follows the same rule, as it counts documents and
    clinical records.
  - Visitor passes, the privacy-request register (DPDP data-principal requests) and its erasure holds, and the breach
    register (the people affected) show a restricted patient's name as
    initials ("R. K. S. (restricted)") to users who may not open the record, as patient search does. The UHID stays, as in
    patient search and the visit list; so do the masked phone and the has-email flag of the breach list. The approval to take
    people off a breach list, and the `breach_already_notified` message, show initials to everyone who sees them. A pass,
    request (its detail and data summary included) or breach entry of a patient since merged into a restricted record is
    judged by the record kept, following the merge links to the end of the chain.
  - A merge keeps the restriction. A restricted duplicate merged into another record leaves the record kept restricted,
    audited as `patient.restriction_carried`: a merge needs only `patients.merge`, and lifting a restriction waits for
    someone who may open restricted records. A merge with a restricted record is asked for, and approved, only by
    someone who may open it (403 `patient.restricted`); an approver who may not leaves the request waiting for one who
    may. A duplicate merged into a restricted record is restricted too, wherever the guard decides
    (`PatientAccessGuard`), judged by the record kept at the end of the merge links: Diagnostics keeps a duplicate's
    tubes, results and reports under its own id, so a result held there is entered or verified only by one who may open
    the record kept, or who breaks the glass on it or on the duplicate.
  - A staff endpoint that opens or changes a patient's record, by the patient's id or the record's, checks that the user
    may open it (`PatientAccessGuard`), in its handler or in an endpoint filter around it, before it answers or changes
    anything: a lab result is entered, verified, reopened or called about only by a user its result sheet opens for, and a
    data-principal request is started, verified, assigned, noted, corrected or closed only by one who may open its patient's
    record. `PatientAccessGuardTests` reads each staff endpoint's compiled code, with the endpoint filters around it (a
    filter class made for each request, or a filter factory, included), and fails one that addresses a patient's record
    without the check, unless `PatientAccessGuardTests.Lists.cs` lists it with why it need not and the code that makes it
    safe: it answers with ids or counts only, shows only the caller's own data, shows a restricted patient by the initials
    by its own check, or meets the record only on the way to what it changes. The 280 endpoints that did neither when the
    test reached main (5 December 2026) were each reviewed on 6 December
    ([FIXES-2026-12-06-guard.md](../reviews/FIXES-2026-12-06-guard.md)): 82 now check, 6 show a restricted patient by the
    initials, 11 were found not to address a record, 113 need no check, and 68 are left to the hospital (below). Since
    9 December 2026 the test also sees a patient or a record named by id in the query string (`?patientId=`), which it
    did not before (that report, "Still open"). Of the 28 pages it then found, the day's narcotic account (Form 3H) now
    shows a restricted patient by the initials on screen, as the registers beside it do; 23 need no check; and four are
    left to the hospital (below): the list of a patient's insurance policies, and the exports of the pharmacy's three
    statutory registers. A search by a number that is not an id, as by an insurance policy's number, is still out of its
    reach.
  - A change asked for at an endpoint and made when a second person approves it in the approvals inbox checks, when it is
    made, that the approver may open the record, as asking checked the one who asked: a lab report's correction, a
    discharge as absconded or as expired pending post-mortem, a medico-legal flag cleared, a charge cancelled, a credit
    note, write-off or debit note, a bill's or stay's package, a visit's or stay's payer changed, a receipt or refund
    reversed, a return's credit, an insurance write-off or pre-authorised amount, an ambulance charge waived, DNR lifted,
    an allergy taken out of the prescribing checks, another doctor's amendment, a positive dialysis infection status
    taken off, an implant record corrected, a patient's identity changed, death marked at the desk or sensitive category
    taken off, a pharmacy invoice cancelled or taken back. An approver the record refuses gets 403 `patient.restricted`,
    nothing changes, and the request waits for one who may (or for the approver to break the glass, where they may).
    `PatientAccessGuardTests` reads each approval's action as it reads an endpoint, and fails one that reads or changes
    a patient's record without the check, unless `ApprovalsNeedNoCheck` lists it with why it need not. Until 9 December
    2026 these 28 kinds made the change without the check (FIXES-2026-12-06-guard.md, "Still open"). Two of the seven
    listed, lowering a transfusion reaction and cancelling a visit the doctor has started, are asked from endpoints left
    to the hospital (below), and wait on the same decision.
  - **Left to the hospital.** Each endpoint below acts for a restricted patient, or names them, without the check, for
    staff who work on every patient from a list or a search, which mostly shows such a patient by the initials (the
    token, bed, UHID and safety flags stay, so the patient is still seen to). Serving such a patient there may be by
    design, so whether each should check is the hospital's decision (section 3, item 16); until then each works as
    before. Where the roles named may neither open a restricted record nor break the glass, a check would stop them from
    doing it for a restricted patient at all. `PatientAccessGuardTests.Lists.cs` marks each `Undecided`, with the code
    that makes it so.
    - Front office: checking a patient in (`POST /api/v1/visits/`); cancelling and completing a visit from the visit list
      (`POST /api/v1/visits/{id:guid}/cancel`, `POST /api/v1/visits/{id:guid}/complete`); admitting a patient picked in the
      patient search (`POST /api/v1/inpatient/admissions/`); reserving a bed (`POST /api/v1/beds/{id:guid}/reserve`);
      issuing a visitor's or attendant's pass (`POST /api/v1/front-office/visitor-passes`).
    - The OPD queue, which the front office and the doctors work from the queue that shows initials: calling the next
      token or one token, skipping, requeuing, starting and completing it (`POST /api/v1/queue/call-next`,
      `POST /api/v1/queue/{id:guid}/call`, `POST /api/v1/queue/{id:guid}/skip`, `POST /api/v1/queue/{id:guid}/requeue`,
      `POST /api/v1/queue/{id:guid}/start`, `POST /api/v1/queue/{id:guid}/complete`).
    - Wards: accepting, declining and cancelling a transfer from the transfer list, which masks the name and leaves out
      the reason and the summary (`POST /api/v1/inpatient/transfer-requests/{id:guid}/accept`,
      `POST /api/v1/inpatient/transfer-requests/{id:guid}/decline`, `POST /api/v1/inpatient/transfer-requests/{id:guid}/cancel`).
      Accepting and declining are for a decider (`nursing.in_charge`, or the transfer permission with a linked
      practitioner), each of whom has a way in by default; cancelling is for any holder of the transfer permission, the
      front office among them.
    - The laboratory, worked by the front office, the lab technicians and the pathologists: registering an order at the
      counter for a patient picked in the patient search (`POST /api/v1/lab/orders/`); drawing tubes from the masked
      collection list, and printing or reprinting their labels, which name the patient
      (`POST /api/v1/lab/orders/{id:guid}/collect`, `GET /api/v1/lab/orders/{id:guid}/labels`); rejecting a tube on receipt
      or ordering a new one (`POST /api/v1/lab/samples/{id:guid}/reject`, `POST /api/v1/lab/samples/{id:guid}/recollect`).
    - The operation theatre, worked by the OT coordinator from the masked OT schedule: booking, scheduling, postponing,
      cancelling and receiving a patient (`POST /api/v1/ot/bookings/`, `POST /api/v1/ot/bookings/{id:guid}/schedule`,
      `POST /api/v1/ot/bookings/{id:guid}/postpone`, `POST /api/v1/ot/bookings/{id:guid}/cancel`,
      `POST /api/v1/ot/bookings/{id:guid}/receive`).
    - Physiotherapy, worked by the physiotherapists, who alone hold `physio.treatment.manage`: referring a patient picked
      in the patient search (`POST /api/v1/physio/referrals`); moving, recording and closing a session from the masked
      worklist (`PUT /api/v1/physio/sessions/{id:guid}`, `POST /api/v1/physio/sessions/{id:guid}/attend`,
      `POST /api/v1/physio/sessions/{id:guid}/close`).
    - The mortuary: saving the cold-storage slots, whose answer names the body in each (`PUT /api/v1/mortuary/slots`). Only
      the hospital administrator, who may open restricted records, holds `mortuary.configure` by default.
    - Billing, worked by the cashiers, billing and the front office, who pick a bill or stay from lists that show
      initials, and by the accountant, who works chargebacks and exceptions from lists that name no patient: sending the
      patient a payment link, which gives the gateway their name, phone and e-mail (`POST /api/v1/billing/payment-links/`);
      accepting the loss of a chargeback, which reverses the receipt so the patient's bill owes it again
      (`POST /api/v1/billing/disputes/{id:guid}/accept-loss`); recording money the gateway took on the patient's bill, stay
      or advance (`POST /api/v1/billing/gateway/exceptions/{id:guid}/record-receipt`).
    - ABHA scan and share, worked by the front office from the share queue, which shows initials: marking a share done as
      the patient chosen or just registered (`POST /api/v1/abdm/shares/{id:guid}/registered`).
    - CSSD, worked by the OT coordinator and the CSSD technician: recording the patient a pack was used on, picked in the
      patient search, for recall tracing (`POST /api/v1/cssd/issues/{id:guid}/use`).
    - Dietary, worked by the dietitian and the canteen manager from the orders worklist, the admission picker and the
      ward's meal plan, which show initials with the bed, diet and allergies: ordering, reviewing and stopping a diet
      (`POST /api/v1/dietary/orders`, `POST /api/v1/dietary/orders/{id:guid}/review`,
      `POST /api/v1/dietary/orders/{id:guid}/stop`); recording a meal delivered, not taken or returned
      (`POST /api/v1/dietary/meals/{id:guid}/delivery`).
    - Food ordered from a bed's QR code, worked by the canteen manager from the orders board, which shows initials with the
      bed and the diet: taking an order on, sending it, handing it over at the bed (which charges the stay) and cancelling
      it (`POST /api/v1/canteen/room-orders/{id:guid}/accept`, `POST /api/v1/canteen/room-orders/{id:guid}/dispatch`,
      `POST /api/v1/canteen/room-orders/{id:guid}/deliver`, `POST /api/v1/canteen/room-orders/{id:guid}/cancel`).
    - Medical records, worked by the medical records officer from the patient search and the request list, which show
      initials and leave out the details: asking for, cancelling and returning a patient's paper chart
      (`POST /api/v1/mrd/record-requests`, `POST /api/v1/mrd/record-requests/{id:guid}/cancel`,
      `POST /api/v1/mrd/record-requests/{id:guid}/return`).
    - CRM, worked by the CRM executive and the front office from the patient search: adding a follow-up call
      (`POST /api/v1/crm/follow-ups/`); linking a lead to a patient, or registering one
      (`POST /api/v1/crm/leads/{id:guid}/convert`); recording that a patient withdrew their marketing consent, which any
      staff who work with patients may do so that it never waits
      (`POST /api/v1/crm/patients/{patientId:guid}/marketing-opt-out`).
    - Complaints and feedback, worked by the quality manager and the CRM executive, who work every complaint: opening a
      complaint, with its text and the contact name and number left with it (`GET /api/v1/feedback/complaints/{id:guid}`);
      registering a complaint, or the feedback a patient gave by phone, for a patient picked in the patient search
      (`POST /api/v1/feedback/complaints/`, `POST /api/v1/feedback/responses`).
    - The blood bank, worked by the blood bank officer, who may not break the glass, and by the doctors and nurses: asking
      for blood for a patient picked in the patient search (`POST /api/v1/blood-bank/requests`); releasing uncross-matched
      blood, issuing a unit, reporting a reaction to it and taking it back, which the tests have the doctor and the officer
      do for a restricted patient without opening the record
      (`POST /api/v1/blood-bank/requests/{id:guid}/emergency-release`, `POST /api/v1/blood-bank/requests/{id:guid}/issues`,
      `POST /api/v1/blood-bank/issues/{id:guid}/reactions`, `POST /api/v1/blood-bank/issues/{id:guid}/return`); classifying
      and closing a reaction from the reactions list, which shows "Restricted patient"
      (`PUT /api/v1/blood-bank/reactions/{id:guid}/classification`, `POST /api/v1/blood-bank/reactions/{id:guid}/close`).
      Grouping and cross-matching a sample, authorising a single sample and cancelling a request now check, as opening the
      request does; if the blood bank is to serve a restricted patient end to end, those and the request's page must give
      way too.
    - Dialysis: booking a session from the board's list of patients due, which shows "Restricted patient", or from the
      patient search (`POST /api/v1/dialysis/sessions`). The dialysis technician may not break the glass.
    - Insurance, worked by billing and the insurance desk from the policies page, which opens a patient picked in the
      patient search, or found by the number on their card: listing the patient's policies, with the payer, member id,
      holder's name, validity, sum insured and verification notes, the number masked
      (`GET /api/v1/insurance/policies/`), which the front office, the cashiers and the accountant may read too; revealing
      a policy's full number (`GET /api/v1/insurance/policies/{id:guid}/policy-number`); recording, changing and verifying
      a policy (`POST /api/v1/insurance/policies/`, `PUT /api/v1/insurance/policies/{id:guid}`,
      `POST /api/v1/insurance/policies/{id:guid}/verify`). Only the hospital administrator, of the roles that read or
      manage policies, may open a restricted record, so a check on the list would stop the others from seeing such a
      patient's policies at all. The search by the number on the card finds the same policies, and goes with the list.
    - The pharmacy, worked by the pharmacists, who may neither open a restricted record nor break the glass: exporting
      the statutory registers as the drug inspector is given them, which name every patient in full (the controlled-drug
      and Schedule H registers with the address the law asks for), though on screen the registers and the day's narcotic
      account show a restricted patient by the initials (`GET /api/v1/pharmacy/registers/controlled/export`,
      `GET /api/v1/pharmacy/registers/schedule-h/export`, `GET /api/v1/pharmacy/ndps/daily/export`). A check would stop
      them from exporting a register at all.
    - Video consultations, worked by the front desk from the patient search and the consultation list, which shows
      "Restricted patient": booking, calling off and sending the link again (`POST /api/v1/telehealth/sessions`,
      `POST /api/v1/telehealth/sessions/{id:guid}/cancel`, `POST /api/v1/telehealth/sessions/{id:guid}/resend-link`); and
      ending a call in progress, which a doctor whose break-the-glass ran out during the call may do
      (`POST /api/v1/telehealth/sessions/{id:guid}/end`).
    - Remote monitoring, worked by the doctors and nurses, who may break the glass: enrolling a patient picked in the
      patient search (`POST /api/v1/rpm/enrollments`); entering a reading on a follow-up call
      (`POST /api/v1/rpm/enrollments/{id:guid}/readings`); acknowledging and resolving an alert from the alert queue, which
      shows "Restricted patient" with the UHID, severity and status, so that the work is still done
      (`POST /api/v1/rpm/alerts/{id:guid}/acknowledge`, `POST /api/v1/rpm/alerts/{id:guid}/resolve`). A check here would
      ask them to break the glass first, not stop them.
- **Sensitive categories** (HIV, mental health, termination of pregnancy, sexual violence; HIV/AIDS Act 2017, Mental
  Healthcare Act 2017, MTP Act s.5A, Bharatiya Nyaya Sanhita 2023 s.72 and POCSO Act 2012 s.23):
  - An HIV (B20–B24, Z21), mental-illness (F20–F69), medical-abortion (O04) or sexual-abuse (T74.2, T76.2, Y05, Z04.4)
    diagnosis puts the record in the category, and so does a released HIV test result outside its normal answers
    (reactive or indeterminate), or one corrected to it (a result reported under an HIV panel, such as a band of an HIV
    confirmation, is one), a sexual assault entered in the MLC register, and a procedure that ends a pregnancy
    (ICD-10-PCS 10A) or is electroconvulsive therapy (GZB), recorded on the chart or completed in theatre;
    a doctor (`patients.sensitive.manage`) can add or remove one with a reason, audited as a security event.
  - The clinical record (notes, diagnoses, encounters, prescriptions written, nursing and MAR, OT, dialysis, teleconsults,
    emergency cases with their MLC, files) then opens only to staff holding the category: `patients.sensitive.hiv`, `.mental_health` and
    `.sexual_violence` (doctors, nurses, medical records), `patients.sensitive.mtp` (medical records; grant it to
    gynaecologists), to those who may open restricted records, or through break-the-glass, which is audited as for VIP
    records.
  - The patient's details, bills, pharmacy, lab and radiology orders, appointments, allergies and alerts are not closed,
    so the desk and the departments keep serving the patient; the categories themselves show only to doctors, and a refusal of the documents does not name them. The
    patient's journey (where they are in their visit, stay and lab orders) stays open too, without their operations.
  - The OPD queue and a visit's details still name the patient. For staff who do not hold the category they leave out
    the complaint, and a visit's notes and MLC number, as the doctor's worklist leaves out the clinical text. Nothing
    says why, so the desk is not told the category.
  - The FHIR API does not list these patients to clients that may not open restricted records.
  - **A shared number.** Families often share one mobile number, and whoever holds it signs in to the patient portal
    and reads what is sent to it. So a record in a category is reached through a number only when the number is the
    patient's alone (`SharedNumbers`): when another active patient is registered with the same number, the portal leaves
    the record out for that number, and the report-ready, prescription and bill messages are not sent to it by SMS or
    WhatsApp (a report still goes by e-mail to the patient's own address). A family member's account on another number
    never sees it. The patient gets these at the hospital; on a number that is theirs alone nothing changes. The billing
    desk is told only that the bill can't be sent to that number, not why.
  - The upgrade puts records that already carry such a diagnosis into its category; a merge carries the duplicate's
    categories to the surviving record. A doctor manages the categories without being able to open the chart.
- **Terminations of pregnancy** (MTP Act s.5A): an MTP case opens only to `mtp.read` and `mtp.certify` (medical records
  reads; certifying is granted to the gynaecologists), the register and the monthly report only to `mtp.register`.
  Opening a case puts the record in the MTP category; every view of a case, the list and the register, every print and
  every export is audited. A restricted (VIP) patient's row in the list and the register shows her initials only to
  staff who may not open her record, and the data summary does not count MTP cases.
- **Who may look patients up.** Patient search and visits are for staff who see patients: the canteen, CSSD,
  biomedical, HR, store, purchase and MIS roles do not get `patients.read` or `visits.read` by default. An upgrade takes
  a default grant back from a role that no longer has it (`identity.seeded_grants` records what the seeder gave), and
  leaves alone any grant an administrator gave by hand.
- **Maker-checker.** Some changes are made only when a second person approves them (`ApprovalRequest`,
  `/api/v1/approvals`): what is still done on one person's word, and the order it is being closed in, is in
  [MAKER-CHECKER.md](MAKER-CHECKER.md). They are:
  - credit notes and write-offs on a finalized bill (audit finding S6): a cashier or the billing desk asks
    (`billing.refunds.request`), an approver issues (`billing.refunds.approve`);
  - money recorded that did not move: a receipt whose money never arrived (a cheque returned, a payment the bank never
    settled, one a training simulator made up), and a refund recorded as paid out that never reached the patient. The
    same two permissions; the approver sees what changes, and the reversal is made only if it would still do exactly
    that. Cash is never reversed: a shortfall is the shift's (billing.md, Money that did not move);
  - withdrawing a card and UPI settlement report imported in error (`billing.pos_import_withdrawal`): whoever reconciles
    the card and UPI payouts (`billing.gateway.reconcile`) asks with the reason, and another who holds
    `billing.refunds.approve` approves, shown what the report brought and matched. Its transactions are reversed in the
    books of the day it is approved, never removed (billing.md, Card and UPI reconciliation);
  - merging a duplicate patient record into another: one holder of `patients.merge` asks, another approves; when either
    record is restricted, only someone who may open it does either (see "Restricted records" above);
  - a third party paying for a visit or a stay (an insurer, a company, a government scheme): the desk names it, and it
    is accepted only on the patient's policy or membership, in date and verified with the payer by someone other than
    whoever recorded its terms or last changed them (`PayerChoice`; `insurance.policy_self_verify`). Changing what a
    verification vouches for withdraws it (billing.md, A third party pays only on a second person's word);
  - access given to a user or a role by someone who does not hold `admin.grants.approve`, or by an administrator to
    themselves (see "An administrator gives access alone, except to themselves" above): they ask, and someone else who
    holds `admin.grants.approve`, and any administrative permission it gives, approves;
  - changes that would let one administrator take over an account (see "Nobody takes over a colleague's account alone"
    above): a temporary password for an account with nowhere to send it (`identity.password_reset`, sent to the
    contact details given for its holder, shown to nobody), a two-step verification reset (`identity.mfa_reset`), another user's e-mail address or mobile number
    (`identity.contact_change`), an account linked to a practitioner (`identity.practitioner_link`) and a linked
    practitioner's registration number, HPR ID or signature (`masters.practitioner_identity`): one administrator asks,
    another who holds `admin.grants.approve` approves, on an enrolled desktop. A temporary password otherwise goes to the
    account's own mobile number and e-mail address, never to an administrator;
  - another workstation or tablet enrolled once one is (`devices.enrollment`, see "Administration needs an enrolled
    device"): one administrator asks, another who holds `admin.grants.approve` approves, and the code is shown once to
    the one who asked;
  - a service's own price and GST rate, which a self-pay patient pays (`masters.service_price`): one person saves the
    service, another who holds `masters.prices.approve` (accountants and hospital administrators by default) approves.
  - a drug handled less strictly in the item master (`inventory.drug_class`): no longer controlled (NDPS), no longer
    high-alert, or on a lower schedule. Whoever keeps the item master (`inventory.items.manage`: store keepers, purchase
    officers) asks with the reason, and someone else who holds `inventory.drug_class.approve` (pharmacists and hospital
    administrators by default) approves. The approver is told what the change switches off: the statutory register, the
    witness at the bedside, the prescription. The rest of the item is saved at once, and the drug keeps its class until
    approved. An approval is refused (`approval.stale`) when the class changed after it was asked for. Made stricter, a
    class applies at once.
  - an item's NPPA ceiling price raised or removed, or its GST rate changed (`inventory.item_price`): whoever keeps the
    item master asks with the reason, and someone else who holds `masters.prices.approve` (accountants and hospital
    administrators by default) approves, reading before and after in words and what it lets through. The item keeps its
    pricing until then; a ceiling set or lowered applies at once. A scheduled medicine is not received with a printed MRP
    above its ceiling (`grn.mrp_above_ceiling`, checked again at posting) nor sold or issued above it
    (`pharmacy.price_above_ceiling`, DPCO 2013).
  - a prescription line signed over a blocking safety alert is not dispensed or issued until a pharmacist acknowledges
    it from their own sign-in (`pharmacy.override_unacknowledged`), never the account that signed it
    (`pharmacy.override_own_prescription`); the acknowledgement is audited at Warning with the alert and the doctor's
    reason (`pharmacy.safety_override_acknowledged`).
  - a ward medication order gets the same prescribing safety check: a blocking alert refuses it
    (`medication.safety_block`) unless it carries the clinical reason, at least 10 characters, audited at Critical with
    every alert found (`medication.safety_override`).
  - a restricted antibiotic (WHO AWaRe, `ams.restricted.extra`) gets antimicrobial stewardship on the ward as on a prescription:
    a ward order raises the stewardship request, audited at Warning (`medication.stewardship_requested`). Its first doses
    go within 24 hours of the order; then, once the team rejects it, or once its approval is over (days passed, or stopped
    at review), the dose is not charted as given and the pharmacy issues none (422 `ams.approval_required`), judged on the
    patient and the antibiotic (an approved request in force, or a pending one inside its first 24 hours, from a
    prescription line or a ward order of the same admission: an approval of an earlier stay covers nothing after a
    readmission), so a line the pharmacy made, a dose with no order and an issue with no ward order are refused too. The refusal is read at a time the server bounds, not the one the client names: a slot's dose at the
    later of the time given and the slot less the grace period (and not before the order), an extra dose when it is
    recorded as given, so a dose cannot be dated back to get round it, not even by putting it on the chart for later.
    These bounds apply only to a restricted antibiotic; other medicines are charted as before. A request still waiting
    when its order stops, its prescription is cancelled or the stay ends is withdrawn, audited (`ams.request_withdrawn`).
    A request for the same patient and antibiotic in the same stay within 7 days of a rejection starts with no first-dose
    window, and a second one keeps the first one's 24 hours; a request of another stay, older than 7 days or withdrawn
    carries nothing over. The ordering doctor justifies it and never decides on it (the request records the practitioner).
    There is no emergency override; the prescription has none either.
  - the store (MAKER-CHECKER slice 13): an indent is approved and issued by someone other than whoever raised it
    (`indent.approve_own`, `indent.issue_own`); a transfer is received by someone other than whoever dispatched it
    (`transfer.receive_own`), and a line counted short books nothing until someone who holds
    `inventory.adjustments.approve`, neither the receiver nor the dispatcher (`transfer.shortfall_own`), approves the
    write-off (`inventory.transfer_shortfall`); a batch held on a recall is released only by someone else who holds
    `inventory.recall.release` (`inventory.recall_release`); a batch held after a cold-chain temperature excursion goes
    back into use only once every excursion's hold on it is decided: released as usable, once the excursion has ended (a
    reading back in range, or its failed unit taken out of use with a reason of at least 10 characters, audited at Critical
    and shown to the approver) and with evidence of at least 10 characters, only when someone else who holds
    `inventory.recall.release` approves (`inventory.cold_chain_release`, audited at Critical), over the excursion as it
    was asked on (a reading sent late since makes it stale), or discarded at once with its write-off raised for approval; a
    quality hold or recall over it is not released meanwhile (`stock.cold_chain_hold`); a purchase return (`purchase.debit_note`, by
    `purchase.grn.approve`) and a supplier payable adjustment (`purchase.payable_adjustment`, by `purchase.approve`) post,
    and reach Tally, only when someone other than whoever raised them approves; a goods receipt against a purchase order
    is checked against the order's lines and net unit cost (rate less discount and free quantity), and one costing more
    than the order beyond the facility's tolerance (`supplychain.grn.rate_tolerance_percent`, 0% by default, raising it
    waits for a second administrator) is entered only on a second person's approval, with a reason of at least 10
    characters (`purchase.grn_rate_variance`, by `purchase.approve`, never the one who asked nor the one who raised the
    order), bound to that receipt's quantities and rates and used up by it, audited at Warning with the approval and both
    names (`grn.rate_variance_accepted`). A store's own reorder levels change at once,
    audited before and after: they only decide when to reorder. The recall trace, which lists the names and phone numbers of
    every patient who had a batch, needs `pharmacy.registers` and is audited as PHI access with who ran it
    (`pharmacy.recall_trace`).
    A new price or GST rate, a price the counter may type, discounts allowed and a service put in use wait; what only
    narrows them (no counter price, no discounts, out of use) applies at once. While a change waits, any other change to
    the price is refused (`approval.already_requested`), the price in use put back included. A new service is made out
    of use at ₹0 and goes live at the price approved. The approver sets the terms only over those the request replaced
    (`prices.changed`), so a change made after it was asked for is never overwritten. The service's form shows a price
    that waits, with its request;
  - a tariff plan's prices and terms (`billing.tariff_prices`, `billing.tariff_plan`): the billing desk asks, someone
    else who holds `masters.prices.approve` approves. Every change waits, as for a plan nothing only narrows (taken out of
    use, its patients are charged by another plan); a bulk revision is one request, and a new plan is made out of use
    until its terms are approved. Approving is made only over the very rows and terms it replaces (`prices.changed`);
  - a payer's terms (`insurance.payer_terms`): the insurance desk asks, someone else who holds `masters.prices.approve`
    approves its category, tariff plan, co-pay and putting it in use; taking it out of use is made at once, and a new
    payer is added out of use until its terms are approved. Approving is made only over the terms it replaces;
  - a stay billed on another plan than its payer's (`billing.ip_plan`): the billing desk asks, with the payer and policy
    asked with it, and someone else who holds `billing.discounts.approve` approves; the request reads what the stay's
    unbilled services come to on the payer's plan and on the plan asked. A stay keeps an approved plan while its payer
    stays, and a new payer brings its own plan at once;
  - a billing package's price and cover (`billing.package`): the billing desk asks, someone else who holds
    `masters.prices.approve` approves its price, the service it is billed as, what it covers, the plan it is priced for,
    the bills it may price and putting it in use; the request says how many stays in progress are on it, as their final
    bills take the package as approved. Taking it out of use is made at once, and a new package is made out of use at ₹0
    covering nothing until its terms are approved. Approving is made only over the terms it replaces;
  - a health check-up package's price: its service's price (`masters.service_price`), asked for from the package's form
    as from the services master; a new check-up is made out of use, and is not booked, until its price is approved, and
    the package follows its service's price and use whichever screen set them;
  - an import of AB PM-JAY's HBP master (`billing.hbp_master`): the tariff keeper (`billing.tariffs.manage`) stages NHA's
    file, and another who holds `masters.prices.approve` puts it in force after reading what it changes (the file's
    SHA-256, procedures new, changed and retired, scheme rates, and the hospital's packages mapped to procedures it
    retires, reserves for public hospitals or rates otherwise). The rows staged are applied only while they match their
    SHA-256, and only over the master they were read against; one import waits at a time;
  - a doctor's sharing rule (`doctorfees.rule`): whoever keeps the rules (`doctorfees.rules.manage`) asks, and another
    who holds `masters.prices.approve` approves every change of its terms, taking it out of use included (its lines fall
    back to a broader rule, which may share more); a new rule is made out of use until approved, and a rule in use is not
    deleted. The approver is shown the share before and after, backdating, and what the change would have done to the
    last 90 days' bill lines;
  - the non-payable list (`insurance.non_payable`): adding an item (the patient then pays for it on insured bills) and
    taking one off (the payer is charged again) are both asked for by whoever keeps the payers and approved by another
    who holds `masters.prices.approve`, shown the insured patients' charges not yet billed that the change would move;
  - correcting a released lab report where the lab sets `lab.separateVerifier`: one pathologist asks, another releases
    the correction by approving it (`lab.results.verify`). Until then nothing on the report changes, and every copy says
    a correction is waiting. The amendment names both, and the corrected results are verified by the one who approved.
    A corrected critical value is asked for with the documented call, registered when the correction is made.
  - the lab's own safety settings where the lab sets `lab.separateVerifier` (maker-checker slice 15): an override of
    failed QC for the day (`lab.qc_override`) and a loosening of a test's critical limits or automatic verification
    switched on for a test or an analyser (`lab.safety_limits`) are asked for by one holder of `lab.results.verify` or
    `lab.masters.manage` and approved by another holder of `lab.results.verify`, over the QC runs or the record as asked
    (`approval.stale`). The override given at verification covers only the results verified with it. Narrowing a limit or
    switching automatic verification off is made at once. A critical lab result is acknowledged only by its ordering
    doctor, or by another doctor recording that they cover the patient and why (audited at Warning).
  - a death certificate (MCCD, Form 4; `mrd.death_certificate`): the doctor who certifies it asks, and a second doctor
    (`mrd.deaths.confirm`) confirms the certificate as it stands before it is reported to the Registrar. The confirming
    doctor must be able to open the patient's record, and is printed on the certificate with the registration number of
    their practitioner record. A correction takes the confirmation away and asks again; the certificate is not changed
    while a request waits. The death itself (the patient deceased) is recorded at once. On unless the facility sets
    `mrd.deathCertificateConfirmation` to `false`, as one with a single doctor does.
  - a goods receipt posted into stock (`purchase.grn`): the store enters the receipt and sends it for approval, and
    someone who holds `purchase.grn.approve` (purchase officers and hospital administrators by default) checks it against
    the supplier's invoice and approves it, which posts it. The request shows the invoice's total as printed beside the
    total worked out from the lines. Whoever entered the receipt never posts it either (`grn.post_own`), even when
    someone else sent it, and a receipt cancelled after it was sent posts nothing (`approval.stale`).
  - how long the audit trail is kept (`audit.retention`) and a purge of the months it no longer keeps (`audit.purge`):
    one holder of `admin.system.manage` asks, another approves (see Integrity and audit).
  - a setting that loosens a control, or changes where money, patients' data or alerts go (`settings.change`,
    `SettingGuard`): one holder of `admin.settings.manage` asks with the reason (`PUT /api/v1/admin/settings/{key}`
    answers 202, and 400 on `reason` without one), and another approves, shown the setting, what it controls, where it
    applies, the value in force and the one asked ("Second pathologist for lab corrections: on → off"). That is
    switching off the second pathologist (`lab.separateVerifier`), the second doctor on death certificates
    (`mrd.deathCertificateConfirmation`), the second blood bank officer (`bloodbank.separateVerifier`), the second
    sample of a patient's first blood group (`bloodbank.twoSampleRule`), administration
    only on enrolled desktops (`security.administrationRequiresDesktop`), payment before a lab sample
    (`lab.requirePaymentBeforeCollection`) or the cash counter shift (`billing.shift.required`); switching on Windows
    Hello unlock (`ui.biometricUnlock`), AI (`ai.enabled`), the facility's AI processing agreement
    (`ai.processingAgreement`) or cloud AI with no patient open (`ai.cloudWithoutPatient`); raising an own-authority
    discount limit (`billing.discount.defaultMaxPercent`, `pharmacy.discount.max_percent`), what the billing desk cancels or a cash
    shortage it closes without a second person (`billing.chargeCancel.approvalAbove`, `billing.shift.shortageTolerance`),
    how far above its purchase order a goods receipt's cost goes in without one (`supplychain.grn.rate_tolerance_percent`),
    the canteen's staff credit, the sessions
    per account, the screen-lock or MAR grace time or a delta check's threshold (0 for none counts as the highest), or
    shortening its look-back; clearing any of them, so the default decides; and any change to the portal's address in
    every SMS and QR code (`portal.baseUrl`), the TDS on doctors' fees, the critical alerts' numbers, times and
    heartbeat (`alerts.*`), an integration (`integrations.*`), the ABDM gateway, the AI provider and its addresses, and
    any credential (a `*.secret` key, or a value saved as secret). The stricter direction is saved at once, and every
    other setting as before. A credential asked is held with the request only as the settings store holds it, encrypted
    with the data key, shown as "a new secret value (not shown)", and decrypted only to be saved. Approved, the change
    is saved through the settings store only over the value it was asked against (`approval.stale`), one waits per
    setting and facility (`approval.already_requested`), and it is audited as `setting.changed` at Warning with who
    asked and who approved. The Features screen's switches are not guarded: one switched off stops a service, never a
    control. Lab setup's analyser list (`integrations.lab.instruments`) keeps its own screen and permission: it saves
    only analysers Lab setup has, each bound to its allowed addresses and audited, while the same key through the
    settings API waits.
  - money out of the pharmacy (`pharmacy.sale_cancel`, `pharmacy.sale_return`): a same-day invoice cancelled, and a
    return that pays money out or writes stock off, are asked for by a pharmacist (`pharmacy.returns`) who neither sold
    the invoice nor took its payment, and approved by someone else who approves every other refund
    (`billing.refunds.approve`: accountants and hospital administrators by default), never by whoever sold it either.
    The endpoint answers 202 with the request, and nothing moves until it is approved: no refund, no stock back, no
    register entry. The approver reads the invoice, the patient, the items and quantities, the amount, how the money
    goes back ("₹400.00 in cash, ₹600.00 back to the card (RRN …)"), whether the stock goes back, and the reason. Money
    goes back the way it came: each refund names the payment it pays back (`refund_of_payment_id`), in that payment's
    mode and under its reference, so a card or UPI payment is never paid out of the till and the card and UPI settlement
    matches the refund; a partial return is shared among the payments in proportion. A cancellation is approved only on
    the invoice's own day, and a request is made only over the invoice as it was asked (`approval.stale` after a
    payment, a return, an IRN, a line expiring or midnight). A return not restocked is a write-off: it comes back into
    its batch and goes out again as a write-off, in the stock ledger and, for a controlled drug, the register. A return
    restocked and set wholly against the balance due is made at once (pharmacy.md, Refunds and write-offs wait for a
    second person);
  - a ward return not restocked (`pharmacy.ward_return`): one pharmacist who issues to the wards asks, and another
    (`pharmacy.ip.issue`) approves, after opening the patient's record; nothing is credited or written off until then. A
    controlled drug is entered in the register as returned from the ward and written off, recorded by the approving
    pharmacist with the one who asked. A ward return restocked is made at once.
  - blood released from quarantine (MAKER-CHECKER.md, slice 3; a second officer verifies, with no approval request): a
    donation's grouping and TTI results that clear it leave its units in quarantine, "awaiting verification", not
    reserved or issued. Another blood bank officer who holds `bloodbank.inventory.manage` (the permission that enters
    results and prepares and discards stock: blood bank officers by default) verifies them as they were shown
    (`POST /api/v1/blood-bank/donations/{id}/lab-results/verify`, with the donation's version), and only then do the
    units go to stock. The donation names who entered and who verified, by account, and the verification is audited with
    both names (`bloodbank.results_verified`). Until then only the officer who entered complete results corrects them
    (`bloodbank.results_entered_by_other`), and once verified nobody does (`bloodbank.results_final`). A reactive result
    discards the units and defers the donor at once, as before. A facility with one officer on duty sets
    `bloodbank.separateVerifier` to `false` (on by default: the Drugs and Cosmetics Rules, Schedule F Part XII-B, and
    the NBTC standards expect the medical officer's check), which waits for a second administrator: that officer then
    verifies their own results, audited at Warning, and the donation is flagged and listed for the medical officer's
    review (`GET …/donations?oneOfficer=true`);
  - uncross-matched blood (slice 3): released only on an emergency request a doctor has authorised from their own
    sign-in (`POST /api/v1/blood-bank/requests/{id}/emergency-release`): a holder of `bloodbank.requests.create` whose
    account is linked to a doctor in the practitioner list (consultant, resident or visiting), never a name the blood
    bank types (`bloodbank.doctor_required`, 403). The request keeps the doctor's account, practitioner record and the
    time; the authorisation and each unit issued on it are audited at Warning, naming the doctor and the issuing
    officer. The doctor's authorisation is the second person: no approval inbox stands in the way of blood in an
    emergency. A patient with no blood group on record has it confirmed on a second, separately drawn sample, grouped by
    another officer, before group-specific red cells or plasma go (the two-sample rule, `bloodbank.twoSampleRule`);
    group-specific blood on the one sample is the same doctor's emergency authorisation from their own sign-in, on an
    emergency request only (`bloodbank.not_emergency`), with a clinical reason
    (`POST …/requests/{id}/single-sample-override`), audited at Critical with each unit issued on it. Any other sample of
    the patient that disagrees, on that request or another, ends it and holds every request of the patient resting on one
    sample (`bloodbank.grouping_discrepancy`), and a unit already issued on it is not started at the bedside unless it
    suits every group found.
  - the prescribing-safety tables loosened (MAKER-CHECKER.md, slice 5; `clinical.drug_interaction`,
    `clinical.dose_limit`): a drug interaction switched off, made less severe or moved to another pair of drugs, and a
    maximum daily dose switched off, raised, or moved to another drug or a narrower route, are asked for, with the
    reason, by whoever keeps the tables (`clinical.templates.manage`: doctors and hospital administrators;
    `PUT /api/v1/clinical/drug-interactions/{id}` and `…/dose-limits/{id}` answer 202, and 400 on `reason` without
    one), and approved by someone else who holds `clinical.drug_safety.approve` (the pharmacy and therapeutics committee:
    pharmacists and hospital administrators by default). The approver reads the row now and as asked ("aspirin +
    warfarin: Major, blocks signing" → "Moderate, a warning") and what it switches off for every prescriber in the
    hospital. The row is unchanged until then, the tables show the change waiting, and it is changed only if it is still
    as it was asked against (`approval.stale`), audited at Warning with both names (`clinical.drug_interaction_changed`,
    `clinical.dose_limit_changed`). Adding or strengthening an alert (a new row, a higher severity, a lower maximum, every
    route, switching one on) and changing only its words are saved at once, audited (`clinical.drug_interaction_saved`,
    `clinical.dose_limit_saved`). A row already switched off alerts nobody, so changing it waits for nothing.
  - a ward medication order written in a doctor's name by anyone else (slice 5; the doctor is the second person, with
    no approval inbox): only a prescriber (`clinical.prescriptions.sign`) writing in their own name, signed in as the
    practitioner it names, signs a ward order at once (`POST /api/v1/nursing/admissions/{id}/medication-orders`). A
    nurse, or a doctor writing another doctor's order, records that doctor's verbal or telephone order: the doctor (an
    active doctor of the practitioner list), whether it was given face to face or on the telephone, and that it was read
    back are required (`medication.verbal_order_required`, `medication.read_back_required`). It stays awaiting
    countersignature, and only the doctor named countersigns it, from the account linked to their practitioner record
    and holding `clinical.prescriptions.sign` (`POST …/medication-orders/{id}/countersign`, with the order's version;
    `medication.countersign_not_prescriber`, 403, for anyone else, the nurse who wrote it and another doctor included).
    A high-alert, controlled or chemotherapy medicine ordered so gives no dose until countersigned: nothing goes on the
    round, and no extra dose is recorded against it (`medication.awaiting_countersignature`), unless the nurse wrote it
    as an emergency verbal order, read back, when doses are given, each witnessed as below, and the order stays flagged.
    The doctor has the hospital's time to countersign (`inpatient.verbalOrderCountersignHours`, 24 hours by default, 1 to
    72; lengthening it waits for a second administrator); past it, the order is flagged, listed (`GET
    …/medication-orders/awaiting-countersignature?wardId=&mine=&overdueOnly=`), and the doctor and the facility's nurses
    in charge (`nursing.in_charge`) are told once, audited at Warning (`medication.countersign_overdue`). Each verbal
    order is audited at Warning as written (`medication.verbal_order`), and its countersignature with the doctor's name.
  - stopping a ward medication order (slice 5): a prescriber (`clinical.prescriptions.sign`) stops it at once. Anyone
    else's stop is recorded as asked for, the order stays on the chart with every dose held (no dose given:
    `medication.stop_pending`), and the doctor named on the order (the patient's consultant for one that names none)
    confirms it (`POST …/medication-orders/{id}/stop/countersign`), when every dose still due is cancelled, or declines
    it (`…/stop/decline`, with the reason, told to the nurse), when the doses are given again. Holding the doses is the
    safe direction while it waits; the same time and overdue notice apply. A stop, and a cancelled prescription, cancel
    every dose of the line still due, an overdue one too, and no dose of a stopped line is given or added
    (`medication.not_active`; a cancelled dose is not recorded, `mar.cancelled`).
  - a refill (`POST /api/v1/clinical/prescriptions/{id}/refill`, slice 5): it carries the original doctor's name and
    registration as before, and records who refilled it (`refilledByName`, `signedByUserId`; audited
    `prescription.refilled`), so a pharmacist's refill never reads as the doctor's signature. A prescription with a
    controlled drug (Schedule H1 or X, or NDPS, as the drug master says at refill) is not refilled
    (`prescription.refill_controlled`). A blocking safety alert found at refill (an allergy recorded since, a new
    interacting medicine) is overridden only by the doctor who wrote the prescription, signed in as themselves: anyone
    else's refill is refused (`prescription.refill_needs_prescriber`, nothing used up), the doctor is told, and the
    refusal is audited (`prescription.refill_blocked`). Another doctor repeats the prescription as their own and signs it.
  - the billing desk's money decisions (MAKER-CHECKER.md, slice 6):
    - a discount above the giver's own limit waits for someone else who holds `billing.discounts.approve`, whoever gives
      it: holding the approval permission no longer lets anyone discount without a limit, and an approver's own discount
      is approved by another approver (`billing.discount_self_approval`), who is recorded on the bill as its approver.
      Within their own limit (their `DiscountLimit`, or `billing.discount.defaultMaxPercent`) a discount is made at once,
      and nobody is recorded as approving it. Free treatment by law (BNSS s.397) is unaffected: nothing is discounted;
    - an own-authority discount limit raised (`billing.discount_limit`: a higher percentage, a rupee cap raised or taken
      away, or a limit removed so a higher default applies): one holder of `billing.discounts.approve` asks
      (`PUT /api/v1/billing/discount-limits` and `DELETE …/{id}` answer 202), another approves, never the user whose limit
      it is (`billing.discount_limit_own`, 403, which also refuses asking to raise one's own), shown the limit before and
      after in words. Made only over the user's limit as it was asked against (`approval.stale`), audited
      `billing.discount_limit.raised` at Warning with both names. Lowering a limit is saved at once;
    - an unbilled charge cancelled at the billing desk (`billing.charge_cancel`): an OT (surgery), procedure, implant or
      bed-day charge always, and any other worth more than `billing.chargeCancel.approvalAbove` (₹1,000 by default; 0
      makes every cancellation wait), is asked for by the desk (`billing.charges.manage`;
      `POST /api/v1/billing/charges/{id}/cancel` answers 202) and approved by someone else who holds
      `billing.discounts.approve`, as a cancelled charge is a discount by another name. The charge stays billable
      meanwhile; it is cancelled only while still unbilled at the amount asked (`approval.stale` once it is billed),
      audited `billing.charge.cancelled` with both names. A credit (a return) cancelled makes the patient owe more and
      never waits. Charges a module cancels itself (an order withdrawn, a visit or stay cancelled, a package changed) are
      cancelled at once as before;
    - a cash shortage at a shift's close beyond `billing.shift.shortageTolerance` (₹0 by default: every shortage): the
      shift closes (no money moves in it, and the cashier may open another), with the cashier's reason required, but it
      stays "closed — shortage awaiting supervisor" in the shift list, the day-end report and the Tally records check
      until someone else who holds `billing.refunds.approve` accepts it (`billing.shift_shortage`; the close answers
      202), never the cashier whose shift it is (`billing.shift_shortage_own`) nor whoever asked. The acceptance is kept
      on the shift (who, when) and audited `billing.shift.shortage_accepted`. A rejected or expired request leaves the
      shortage awaiting, and is asked again (`POST /api/v1/billing/shifts/{id}/shortage`). An excess is recorded and
      flagged (`billing.shift.variance` at Warning) and needs no one: no money is missing;
    - a doctor's consultation fee (`masters.practitioner_fee`): it is charged to a self-pay patient instead of the
      consultation service's approved price (a payer's negotiated tariff still wins) and is the fee appointments are
      booked at, so it changes only as a service's price does: whoever saves the practitioner asks, someone else who holds
      `masters.prices.approve` approves, never the doctor whose fee it is (`masters.practitioner_fee_own`), shown the fees
      before and after in words. The rest of the record is saved at once and the fees in force are charged until then; a
      new doctor starts with none of their own (the service price) until theirs is approved. Another fee while one waits
      is refused (`approval.already_requested`), and a fee is set only over the fees it replaces (`approval.stale`),
      audited `practitioner.fee_changed` with both names;
    - an insurance write-off (`insurance.claim_writeoff`, MAKER-CHECKER.md slice 12): what the insurer deducts in a
      settlement, or the unpaid claim when it rejects it, is money never collected, so above
      `billing.claimWriteOff.approvalAbove` (per facility, ₹0 by default: every write-off) the insurance desk
      (`insurance.claims.manage`) asks and someone else who holds `insurance.claims.writeoff.approve` (the hospital
      administrator, the accountant) approves, never the asker (`approval.self`; the insurance desk itself may not:
      `approval.not_permitted`). `POST /api/v1/insurance/claims/{id}/settle` posts the money received at once (its payer
      receipt and UTR) and answers 202 for the deductions, which stay owed by the insurer meanwhile; `…/reject` answers
      202 and changes nothing until approved. Both take the claim's version (409 on a claim changed since it was read),
      and the approval is made only over the claim as it was asked about (`approval.stale`), audited
      `insurance.claim.written_off` at Warning with both names. Raising the amount waits for a second administrator
      (SettingGuard); lowering it is at once;
    - an amount the insurer approved on a pre-authorisation (`insurance.preauth_amount`): the approval, an enhancement
      approved and the final approval each set how much of the bill the insurer pays, so
      `POST /api/v1/insurance/preauths/{id}/approve`, `…/enhancements/{eid}/respond` (approved) and `…/final-approval`
      answer 202 and record nothing until another user who holds `insurance.preauth.manage` checks it against the
      insurer's letter, never whoever recorded it. Until then the insurer's cap stays where it was (none before the
      first approval), so the patient pays that part. The amount is tried on a copy first (a request the record would
      refuse is refused at once), taken with the pre-authorisation's version, made only over the pre-authorisation as it
      was (`approval.stale`) and audited `insurance.preauth.approved`, `.enhancement` or `.final_approval` at Warning with
      both names. A rejection or a refused enhancement is recorded at once: it leaves the bill with the patient;
  - a visit the doctor has started, cancelled at the desk (`patients.visit_cancel`, MAKER-CHECKER.md slice 15): once the
    consultation is under way (the token started or an encounter opened), or the visit has an encounter, a note, an order
    line or an e-prescription not cancelled, `POST /api/v1/visits/{id}/cancel` (`visits.manage`) answers 202 with the
    approval it waits for, with the asker's reason, the status before and after in words ("In consultation →
    cancelled"), the clinical work on the visit and what will follow. The work is read under the visit's lock (the one an
    order or encounter placed on the visit holds), so an order being placed is either seen, and the cancellation waits,
    or sees the visit cancelled. Someone else who holds `visits.cancel.approve` decides: the hospital administrator by
    default (grant it to a front-office supervisor's role), or a doctor, whose account approves only a visit it treats
    (the visit's doctor, or one who opened an encounter, ordered or prescribed on it: `approval.not_treating_doctor`, 403,
    which leaves the request waiting), never whoever asked (`approval.self`). Nothing changes until then: the token, the
    unbilled charges (Billing) and the lab tests not drawn and studies not done with their order lines (Diagnostics)
    follow the cancellation only once approved, in the approval's transaction, as when the desk cancels a visit not
    started; a visit completed or cancelled meanwhile is not touched (`approval.stale`). Audited
    `patients.visit.cancelled` at Warning with both names. A visit the doctor has not started is cancelled at once;
  - the patient's record (MAKER-CHECKER.md, slice 7). Each waits with the asker's reason, and until it is approved the
    record keeps its present value everywhere (banner, wristband, labels, search, ABDM and FHIR, break-the-glass, the
    prescribing checks, free treatment on bills); the record's read says what waits:
    - an existing patient's identity (`patients.identity`: name, title, sex, date of birth or the age it was estimated
      from, ABHA number or address, Aadhaar, another number ending in the same four digits included):
      `PUT /api/v1/patients/{id}` saves the rest at once and answers 202 (`changeReason` required), approved by someone
      else who holds the new `patients.identity.approve` (medical records officers and the hospital administrator by
      default; a hospital grants it to a front-office supervisor's role). The desk that registered the patient corrects
      a typo at once within 24 hours of entering the record and before any visit has begun (`identityCorrectableUntil`
      on the record). A first Aadhaar number, or the rest of one of which only the last four digits are on record, is saved
      at once: it does not say the patient is someone else; another number, or taking one off, waits.
      The ABHA number and Aadhaar wait in their stored form only (encrypted, indexed, last four digits),
      never in clear; both are checked again for another holder at approval. Audited `patient.identity_changed` (and
      `patient.abha_changed`) with both names;
    - a VIP restriction lifted (`patients.restriction_lift`), approved by someone else who opens restricted records
      (`patients.restricted.read`); restricting a record is at once;
    - the deceased status set or taken back from the registration screen (`patients.deceased`), approved by a holder of
      `patients.identity.approve`. A death certified in Medical Records, and an expired discharge, still mark it at once;
      a certified death (a certificate not entered in error) is not taken back here at all (`patient.death_certified`):
      its certificate is marked entered in error instead;
    - a record taken out of a sensitive category (`patients.sensitive_remove`), approved by another doctor who holds
      `patients.sensitive.manage`; adding one (by a doctor or from a diagnosis) is at once. The request is asked about
      the record's categories (`PatientSensitiveCategories`), not the patient, so neither it nor its decision shows in
      the patient's history or list of changes waiting to staff who may not manage the categories;
    - Do Not Resuscitate: put on at once, and only by a doctor (`clinical.encounters.sign`; a nurse is refused
      `alert.dnr_doctor_only`), with no end date; taken off only when a doctor asks and a second doctor agrees
      (`clinical.dnr_lift`, `POST /api/v1/emr/alerts/{id}/deactivate` answers 202), audited `alert.dnr_lifted`. Other
      alerts are cleared at once as before;
    - an active allergy made inactive, resolved or entered in error, or given a lower severity
      (`clinical.allergy_change`, `PUT /api/v1/emr/allergies/{id}` answers 202), approved by a prescriber
      (`clinical.prescriptions.sign`) who did not ask; recording one, a higher severity, making one active again and the
      reaction or notes are at once. Audited `allergy.changed_with_approval`;
    - a stay's medico-legal flag cleared, or the MLC number it is linked by changed or removed (`inpatient.mlc_clear`,
      `PUT /api/v1/inpatient/admissions/{id}` answers 202, `changeReason` required), approved by someone who keeps the
      MLC register (`mrd.mlc.register`); the stay, its visit and a victim's free treatment under BNSS s.397 stay as they
      are until then. Marking a stay medico-legal or giving it its number is at once. Audited `admission.mlc_cleared`;
    - another change of a kind that waits, while one waits, is refused (`approval.already_requested`); the same change
      saved again asks nothing more;
  - discharge and death (MAKER-CHECKER.md, slice 8). How a stay ended other than routinely is kept on the stay
    (`inpatient.discharge_declarations`, one per stay, shown on the admission as `declaration`), and what waits shows on
    it as `pendingDischarge`:
    - a stay closed as **expired** needs the patient's death certificate (MCCD) for this stay (or naming none) that a
      second doctor has confirmed (or that is reported, or at a facility that does not ask for confirmation,
      `mrd.deathCertificateConfirmation` off). Without one the discharge is refused, `discharge.death_certificate_required`;
      with one not yet confirmed, `discharge.death_certificate_unconfirmed` (with the certificate's number and since when
      its confirmation waits); a certificate naming another stay, `discharge.death_certificate_other_stay`. The ward reads
      why (`GET /api/v1/inpatient/admissions/{id}/discharge/death-certificate`). Billing clearance is still skipped (a
      body is not held for dues) and what was due is recorded on the declaration; the stay's remaining days are billed
      afterwards; the patient is marked deceased and the mortuary receives the body as before. A **medico-legal** death
      whose certificate cannot be issued while the post-mortem is pending (`certificatePendingPostMortem`, notes
      required) is asked for instead (202, `inpatient.expired_pending_postmortem`) and approved by a second doctor who
      confirms certificates (`mrd.deaths.confirm`), never the one who asked; refused for a stay that is not medico-legal
      (`discharge.postmortem_not_mlc`), and it fails (`approval.stale`) once a certificate has been certified meanwhile
      (the stay is then closed with it). The patient stays admitted, and not deceased, until it is approved; audited
      `discharge.expired_pending_postmortem` with both names;
    - a stay closed as **absconded** is asked for (202, `inpatient.absconded`) with the report (when last seen, who
      searched, whether the police and the relatives were told, each named), and approved by the nurse in charge
      (`nursing.in_charge`, the hospital administrator by default; HC360 has no medical superintendent role), never the
      one who asked. A medico-legal stay needs the police told, with the station and the reference
      (`discharge.police_intimation_required`). Until it is approved the patient stays admitted (if they come back, the
      request is withdrawn); billing clearance is skipped and the dues recorded, the remaining days billed with the
      approval. Audited `discharge.absconded` with both names;
    - **LAMA and DAMA** on the ward, and **LAMA from the emergency department**, record who signed the form (the patient,
      or a relative named with the relationship), or that nobody would ("refused to sign"); the doctor who explained the
      risks, who is the user signed in when they are a doctor (they sign encounters and have a practitioner record), or
      else confirms at the screen with their own credentials (purpose `against_advice.doctor`, `clinical.encounters.sign`;
      otherwise `against_advice.doctor_required`); and a witness, a different member of staff who confirms with their own
      user name and password at the screen (ADR-014: purpose `discharge.against_advice`, `nursing.chart`, on the ward;
      `er.lama`, `clinical.er.triage`, in the emergency department), never the doctor (`against_advice.witness_is_doctor`).
      Each confirmation is good once, for that patient and record. A scanned copy of the signed form can go with it (a file
      of the document store, for this patient). Audited `discharge.against_advice`; the ER case keeps it on the case;
    - an **emergency case closed as died** (wave 3) needs the patient's death certificate a second doctor confirmed
      (`er.death_certificate_required`, `er.death_certificate_unconfirmed`), with the declared time of death (within 10
      minutes of the certificate's, when there is one). Without one, a
      medico-legal death whose post-mortem is pending (202, `clinical.er_death_pending_postmortem`; no certificate at all),
      or any other through the emergency override with the doctor's clinical reason of at least 10 characters, audited at
      Critical (202, `clinical.er_death_without_certificate`), is approved by a second doctor who confirms certificates
      (`mrd.deaths.confirm`), never the one who asked. One **closed as absconded** is asked for (202, `clinical.er_absconded`)
      and approved by another doctor of the department (`clinical.er.disposition`). A medico-legal case needs the police
      told first, or the MLC register's intimation (`er.police_intimation_required`; told after the patient arrived). Until
      it is approved the patient stays on the board, and the case is closed no other way (409 `approval.already_requested`,
      under the case's lock); the approval closes only the case as it was asked for (`approval.stale` for one moved, triaged
      or seen since). Closed as died, the patient is marked deceased from the certificate's time of death, or else the
      declared one, and a certificate entered in error later does not take that back. Audited `er.died`,
      `er.died_pending_postmortem`, `er.died_override` and `er.absconded`, with both names;
    - a **death certificate a second doctor confirmed** is marked entered in error only when a second doctor agrees:
      its certifier asks (202, `mrd.death_certificate_void`, with the reason), and another holder of `mrd.deaths.confirm`
      (often the one who confirmed it) approves, never the one who asked. Until then the certificate and the patient's
      deceased status stand, and the certificate is neither corrected nor reported (`death.void_waiting`). Approved, it
      leaves the register, and the deceased mark it made is taken back only when no other certificate stands for the
      patient; audited `death.voided` with both names. A certificate not yet confirmed is still marked by its certifier
      at once; one reported to the Registrar is not voided here at all (`vital.reported`: a correction goes through the
      Registrar);
  - the operating theatre (MAKER-CHECKER.md, slice 10):
    - the side or procedure changed after the WHO Sign-in (`PUT /api/v1/ot/bookings/{id}`): only by the operating surgeon
      or the anaesthetist of the case, signed in as the practitioner the booking names (`surgery.site_change_team`, 403),
      with a reason (`changeReason`). The second look is the checklist itself, done again: the Sign-in and the Time-out
      done are voided (what they confirmed is kept on the booking, with who changed what, why, and when), the site is
      marked again, the change is audited at Warning (`surgery.site_changed_after_sign_in`) and the case's team is told.
      After the incision the side or procedure is not changed (`surgery.site_after_incision`); before the Sign-in the
      plan is edited as before;
    - site marking: with a side or a level booked, "site marked" is never "not applicable" on the pre-op checklist or at
      the Sign-in (`checklist.site_marking_required`), and the pre-op mark is recorded by a surgeon
      (`ot.surgery.perform`) from their own sign-in (`checklist.site_marked_by_surgeon`), so the record names who marked
      it; the Sign-in confirms a recorded mark only (`surgery.site_not_marked`);
    - the swab, needle and instrument counts (`POST /api/v1/ot/bookings/{id}/counts`): each made by the signed-in member
      of the team and witnessed at the same screen by a second (`POST /api/v1/auth/witness`, purpose `ot.count`,
      `ot.checklists.record`; never the same account, used once, for that patient). A final count that does not tally
      opens a discrepancy, audited at Warning, and the WHO Sign-out records nothing until it is settled
      (`surgery.count_discrepancy_open`): found, an X-ray with its result, or a retained item, which raises a never event
      in the Quality incident register (sentinel, the harm graded, the quality team alerted) in the same transaction,
      audited at Critical (`surgery.count_discrepancy_settled`). "Counts are correct" is confirmed only from the counts;
    - consent before surgery and anaesthesia: "consent signed" on the pre-op checklist, the WHO Sign-in and Time-out and
      the incision read the patient's consents as the front office recorded them, never a tick
      (`surgery.consent_required`). An emergency operation goes ahead without them only on the operating surgeon's word,
      from their own sign-in, with the clinical reason, and a second doctor who agrees at the surgeon's screen with their
      own user name and password (`POST /api/v1/auth/witness`, purpose `ot.consent_waiver`, `ot.surgery.perform`; never
      the surgeon, used once, for that patient), audited at Critical (`surgery.consent_waived`), and never against the
      patient's "no": a refusal (`surgery.consent_refused`) or a withdrawal (`surgery.consent_withdrawn`) recorded since
      the booking blocks the waiver, and one recorded after it ends it, whichever of the two was entered first. A
      withdrawal or refusal is the patient's latest word: an older consent still on record does not count after it, nor
      does one another operation's incision relied on, and a withdrawal since the booking counts whenever the consent
      withdrawn was given. The theatre shows who recorded each consent, and a signed form as attached only when the file
      is in the document store for that patient; a consent another branch's operation relied on is not named by that
      booking's number. A refusal recorded before the booking is shown on the panel, the waiver form and the waiver's
      audit, but does not block the waiver; whether it should is an open question for the hospital. After
      the Sign-in, the anaesthesia technique and the priority, which bear on consent, are changed only by the operating
      surgeon or the anaesthetist, with a reason, audited at Warning (`surgery.plan_changed_after_sign_in`);
    - an implant or consumable line once the operation has started: not removed (`surgery.material_locked`); a
      correction of its batch, serial, expiry or quantity (`POST …/materials/{id}/corrections` answers 202,
      `ot.material_correction`) is approved by the OT in-charge (the new `ot.materials.approve`: OT coordinators and the
      hospital administrator by default), never the one who asked. The original line is kept; its charge is withdrawn
      and its stock returned, and the corrected line is issued and charged, through the same stock and charge paths, only
      over the line as asked (`approval.stale`), audited `ot.material_corrected` with both names;
  - pay and leave (MAKER-CHECKER.md, slice 11). Each waits with the asker's reason in the approvals inbox, and until it
    is approved what is in force stays in force; approved, it is made over the record as asked (`approval.stale`) and
    audited with both names:
    - a salary's bank account, IFSC, bank or payment mode (`hr.bank_details`; `PUT /api/v1/hr/employees/{id}/bank-details`
      answers 202, as does an employee saved with another payment mode, and a new employee's first account waits too):
      someone else who holds `hr.payroll.approve` approves, never the employee whose salary it is
      (`hr.bank_details_own`). The account and IFSC asked for stay encrypted in the request; the inbox, the audit trail
      (`employee.bank_changed`) and the notice to the employee show the account's last four digits only;
    - the bank file (`GET …/payroll/runs/{id}/bank-transfer.csv`, and the banks' own formats,
      `GET …/statutory/runs/{id}/bank-file/{format}`) pays the accounts fixed, encrypted, on the payslips when
      the run was approved (`payroll_runs.bank_details_fixed_at`), never the employees' accounts at export; a run approved
      before payment details were fixed has none until it is reopened and approved again
      (`payroll.bank_details_not_fixed`);
    - a salary structure (`hr.salary_structure`), an additional earning or a loss-of-pay or TDS override
      (`hr.payroll_input`), a file of inputs with an earning in it (`hr.payroll_import`) and a deduction another module
      posted, or another person entered, taken off (`hr.payroll_input_remove`): asked by `hr.payroll.process`, approved
      by someone else who holds `hr.payroll.approve`. A deduction is added at once. Nobody enters or approves a change to
      their own pay or structure (403 `hr.pay_own`, checked by the employee record linked to the signed-in account);
    - a manual leave credit (`hr.leave_adjust`): approved by someone else who holds `hr.leave.approve`; a debit is made at
      once; nobody adjusts their own balance or decides their own leave request (403 `hr.leave_own`). The yearly credit,
      worked out by rule, is unchanged;
    - leave encashed while in service (`hr.leave_encash`, `POST /api/v1/hr/leave/encashments` answers 202): asked by
      `hr.payroll.process`, approved by someone else who holds `hr.payroll.approve`, never the employee (`hr.pay_own`);
      checked against the leave policy when asked and again when approved; approved, the balance is debited and the amount
      posted to the month's payroll inputs, audited `leave.encashed` with both names. Settling a full and final statement
      (`…/full-and-final/settle`, `hr.payroll.approve`, never one's own) records it, once per employee whatever it paid
      out (`hr.full_and_final_settlements`, a unique index; `settlement.already_settled`), and debits the leave it pays
      out;
  - overtime (MAKER-CHECKER.md, slice 17). A request (`POST /api/v1/hr/me/overtime`, or HR's on an employee's behalf)
    is approved twice, on the request itself rather than in the approvals inbox: first by an Operations Department
    manager (`hr.overtime.operations`), then by HR (`hr.overtime.approve`). The two approvers are two different people
    (`overtime.same_approver`), neither the one who asked (`overtime.self`) nor the employee whose overtime it is
    (`overtime.own`), checked by user id, so a hospital administrator who holds both permissions still needs a second
    person. A rejection at either stage needs a reason, told to the employee; both decisions are on the request with
    their names, times and notes, data-audited. HR's approval takes the month's payroll lock and sends the month's
    processed payrolls back to draft in the same transaction. The reader's OT-In and OT-Out are the evidence the
    approvers see beside the request, with a start the reader did not mark flagged (`OvertimeStartInferred`). Payroll
    pays a request once, up to what the reader proves: the approval of the payroll that pays it settles it
    (`hr.overtime_settlements`, a unique index per request; a second payroll approved at the same moment is refused,
    `payroll.overtime_settled`), reopening that payroll frees it, a salary structure cannot pay overtime as a monthly
    line, and whoever asked for overtime a payroll pays does not approve that payroll (`payroll.maker_checker`);
  - the PCPNDT Form F, the MTP second opinion and the mortuary (MAKER-CHECKER.md, slice 9):
    - an **ultrasound in pregnancy** (a study whose procedure requires a Form F) is cancelled only before its scan begins.
      Once started on the machine, acquired, or found in PACS, `POST /api/v1/radiology/studies/{id}/cancel` is refused
      (`form_f.scan_performed`) and its Form F stays open to be completed with the result (PCPNDT Act s.29, Rule 9); it is
      closed as cancelled only for a scan never done. The clinician withdrawing the order after the scan leaves the study
      and the form as they are and tells the radiologists. Each refusal is audited at Warning (`form_f.cancel_refused`).
      A completed Form F still cannot change, for anyone (`form_f.completed`): no correction path is offered;
    - over 20 weeks the **second registered medical practitioner's opinion** (MTP Act s.3(2)(b), as amended in 2021) is
      not typed on the case (`mtp.second_opinion_typed`): the second doctor records it
      (`POST /api/v1/mtp/cases/{id}/second-opinion`) signed in as themselves, or confirms it at the first doctor's screen
      with their own user name and password (ADR-014, purpose `mtp.second_opinion`, `mtp.certify`). Their name and
      registration number come from the practitioner record their account is linked to, which must be a doctor's with a
      registration number (`mtp.second_opinion_not_rmp`); never the doctor who certified the case nor the registration of
      the first opinion (`mtp.second_opinion_same_doctor`). The termination waits for it (`mtp.second_opinion_required`).
      A correction of the case sets it aside, audited at Warning (`mtp.second_opinion_dropped`), and the second doctor
      gives it again. Audited `mtp.second_opinion_recorded` with both doctors and who recorded it;
    - a body released from the **mortuary on the police's clearance** (a medico-legal body to the relatives, an unclaimed
      body to the municipality) records the clearance and is witnessed at the screen by a second member of the mortuary
      staff with their own credentials (purpose `mortuary.release`, `mortuary.manage`; `mortuary.witness_required`), never
      the one who releases it (`witness.self`, `mortuary.witness_is_releaser`). The body record and the release slip name
      the witness; every release is audited `mortuary.body_released` with both names;
  - quality, privacy, engagement and the patient's own sharing (MAKER-CHECKER.md, slice 14):
    - a sentinel or never event (Quality): it is not closed, from Reported or any other status, until its root-cause
      analysis is completed (`incident.sentinel_needs_rca`; closing a duplicate straight from Reported is no longer a way
      round it). Closing one (`POST /api/v1/quality/incidents/{id}/transition`) and re-grading one so it is no longer
      sentinel (`PUT /api/v1/quality/incidents/{id}`, with a `reason`; refused without one) answer 202 with the approval
      (`quality.sentinel_close`, `quality.sentinel_downgrade`), the status, harm grade and never event before → after in
      words. The quality manager decides (the new `quality.incidents.approve`: the QualityManager role and the hospital
      administrator), never the one who asked (`approval.self`) nor the incident's reporter
      (`incident.reporter_approves`, 403, which leaves it waiting; an anonymous report has no reporter to refuse). Until
      then the incident stays as it was, and its read shows what waits (`closureAskedAt`, `downgradeAskedAt`). Made only
      over the incident as asked (`approval.stale`), with the analysis and corrective actions checked again; audited
      `quality.incident.sentinel_closed` / `quality.incident.sentinel_downgraded` at Warning with both names. Raising a
      grade, and keeping one sentinel, apply at once; the theatre's retained-item never event (`IIncidentRegister`) is
      raised as before, named to the member of staff who raised it, who then does not approve its closing;
    - a personal data breach (Privacy, DPDP Act 2023 and Rules 2025, rule 7): it closes only on its detailed report to
      the Board recorded with the Board's reference and day (`privacy.breach_board_report_required`; a reason alone no
      longer closes a breach never reported). Closing it (`POST /api/v1/privacy/breaches/{id}/close`) and taking patients
      off its notification list (`POST /api/v1/privacy/breaches/{id}/affected/remove` with the patients and why; the
      one-person `DELETE …/affected/{patientId}` is gone) answer 202 (`privacy.breach_close`,
      `privacy.breach_affected_remove`). The Data Protection Officer decides (the new `privacy.breaches.approve`, the
      hospital administrator by default; grant it to the DPO's or privacy officer's role), never the one who asked. A
      patient already sent the notice stays on the list (`privacy.breach_already_notified`); until approved the patients
      stay listed and a notice sent meanwhile reaches them, and approval fails if any was notified or taken off since
      (`approval.stale`). Audited `privacy.breach.closed` and `privacy.breach.affected_removed` at Warning with both
      names, the latter with each patient's UHID and the reason (and an entry on each patient's own trail);
    - a bulk campaign (Engagement): asking to schedule one (`POST /api/v1/crm/campaigns/{id}/schedule`,
      `crm.campaigns.send`) runs the scheduling checks (template and opt-out link, portal address, a time to come, a
      consenting audience) and answers 202 (`engagement.campaign_schedule`); the campaign stays a draft and nothing is
      sent. Someone other than its author approves (the new `crm.campaigns.approve`, the hospital administrator by
      default): not the one who asked (`approval.self`) nor the one who wrote or last edited it
      (`campaign.author_approves`, 403). A draft edited meanwhile, or a time that has passed, fails it
      (`approval.stale`); audited `crm.campaign.scheduled` at Warning with both names;
    - a patient's reports and bills shared with another mobile number in the portal (Patients, `POST
      /api/v1/patients/{id}/portal-family`): the desk's request now sends a six-digit code by SMS to the patient's own
      registered mobile number (`portal.family_code_desk`), the portal family code and the mechanism a new mobile number
      is confirmed with (PR #279): ten minutes, five tries judged one at a time under a lock, used once, kept only hashed,
      and the portal's limits per number. No link exists until the desk enters it as the patient reads it out (`POST
      …/portal-family/codes/{codeId}/confirm`, with who agreed); a patient with no mobile number of their own cannot share
      this way (`portal.family_no_patient_phone`), and a code sent to a number the patient no longer has shares nothing
      (`portal.family_number_changed`). Protected (restricted) records stay hidden in the portal as before. The portal's
      own path already sent its code to the patient's number;
    - a record-sharing consent with no scope (no recipient, purpose, kinds of records or period) and no signed form
      (`POST /api/v1/patients/{id}/consents`): a witness, another member of staff holding `patients.consents`, confirms at
      the screen with their own credentials (`POST /api/v1/auth/witness`, purpose `consent.record_sharing`; never the same
      account, used once, for that patient), and the consent names them (`consent.witness_required` otherwise; audited
      `patient.consent.witnessed`). A signed form attached must be a file stored for that patient (`documentFileId`). A
      scoped consent, a refusal, or one with the signed form is recorded as before;
  - support services and specialty care (MAKER-CHECKER.md, slice 15 and Support services):
    - a canteen bill cancelled after it was paid (`POST /api/v1/canteen/sales/{id}/cancel` answers 202,
      `canteen.sale_cancel`): approved by someone who holds the new `canteen.cancellations.approve` (canteen managers,
      accountants and the hospital administrator by default), never the one who asked nor the cashier who sold it
      (`canteen.cancel_own_sale`, 403). The money goes back the way it was paid (a card or UPI bill to the card or UPI,
      never from the till; a staff credit bill off the ledger) and the stock comes back, only over the bill as asked and
      on its business day (`approval.stale`), audited `canteen.sale_cancelled` with both names;
    - an ambulance trip's charge waived (`POST /api/v1/ambulance/trips/{id}/waive`, or `waiveReason` at completion,
      `ambulance.charge_waiver`): the trip is charged at once and the waiver waits for someone who holds
      `ambulance.waivers.approve` (accountants, the hospital administrator), never the asker; approved, the trip's
      charges are withdrawn from the bill, audited `ambulance.charge_waived`;
    - a transfusion reaction's severity, or its imputability below one assessed, lowered
      (`PUT /api/v1/blood-bank/reactions/{id}/classification`, `bloodbank.reaction_lower`): waits for the blood bank
      medical officer (`bloodbank.reactions.approve`), never the officer who asked; the investigation is not closed the
      lowered way meanwhile (`bloodbank.reaction_lowered`); audited with both names;
    - a dialysis patient's infection status (`POST /api/v1/dialysis/patients/{patientId}/infection-status`,
      `dialysis.infection_status`): only on the patient's verified lab result for that infection from the last 90 days
      (`dialysis.lab_result_unverified`, `dialysis.lab_result_mismatch`, `dialysis.lab_result_old`), never from the
      profile form (`dialysis.infection_status_change`); a sero-negative patient found positive is isolated at once, and
      taking a patient off a positive status waits for someone who holds `dialysis.infection_status.approve` (doctors by
      default), never the asker;
    - each of the last three is strict by default and relaxed only by a guarded setting a second administrator
      approves (`ambulance.waiverApproval`, `bloodbank.reactionDowngradeApproval`, `dialysis.infectionStatusApproval`):
      then one person makes the change alone, audited at Warning (the dialysis lab result is still required);
  - another doctor's work (MAKER-CHECKER.md, slice 15), each strict by default and relaxed only through its setting,
    which a second administrator approves switching off (SettingGuard):
    - a discharge summary is signed only by the stay's consultant or a doctor on its care team, as themselves; an
      account not linked to a doctor no longer signs it in the consultant's name (`discharge_summary.not_care_team`,
      `discharge_summary.doctor_required`; `clinical.dischargeSummary.careTeamOnly`);
    - another doctor's signed encounter is amended only when its author or the head of its department approves (202,
      `clinical.encounter_amend`; anyone else is refused, `encounter.amend_approver`), over the encounter as asked, the
      original kept and the amendment audited `encounter.amended_with_approval` with both names
      (`clinical.encounters.amendByAuthorOnly`);
    - another doctor's critical result is acknowledged only by a doctor on the same stay's care team or one the ordering
      doctor handed over to, audited `result.acknowledged_covering` (`result.not_covering`;
      `clinical.criticalResults.coveringOnly`);
  - The person who asked never approves (`approval.self`, checked by user, however many roles they hold), and the
    approver must hold the kind's approving permission when deciding.
  - The request keeps the change exactly as asked, with its SHA-256; a request changed in the database after it was
    asked is refused (`approval.altered`, audited as critical).
  - The change is made in the approval's own transaction, and only on the record as it was when it was asked for (its
    version): a bill paid or credited since, or a patient record changed since, fails the request (`approval.stale`)
    and the person who asked is told to ask again.
  - A request waits at most 7 days. Only the person who asked withdraws it. Asking, approving, rejecting, withdrawing
    and a failed approval are audited, and the credit note keeps both names.
- **Separation of duties.** No one approves or undoes their own work:
  - whoever finalised a bill cannot cancel it (`billing.cancel_own_bill`), as refunds, credit notes and write-offs
    already need a second person (a discount needs one above the giver's own limit, an approver's included, and is
    never approved by whoever asked: `billing.discount_self_approval`);
  - nobody raises their own discount limit, nor accepts the cash shortage of their own shift, nor approves their own
    consultation fee (`billing.discount_limit_own`, `billing.shift_shortage_own`, `masters.practitioner_fee_own`);
  - whoever raised a purchase requisition or order cannot approve it (`requisition.approve_own`, `po.approve_own`);
  - whoever sold a pharmacy invoice, or took a payment on it, does not ask for its cancellation or take a return of it,
    nor approve either (`pharmacy.cancel_own_sale`, `pharmacy.return_own_sale`, 403 whatever else they may do), and the
    pharmacist who asks for a ward return not restocked does not approve it (`approval.self`);
  - the cashier who sold a canteen bill does not approve its cancellation (`canteen.cancel_own_sale`), and the cleaner
    does not verify their own cleaning, scheduled or asked for by a ward (`housekeeping.verify_own`);
  - a lab that sets `lab.separateVerifier` (per facility, off by default for a lab with one pathologist) refuses
    verification of a result by whoever entered it (`lab.verify_own_result`), and a correction of a released report,
    an override of failed QC for the day and a loosened critical limit or automatic verification wait for a second
    pathologist (see Maker-checker);
  - the doctor who certified a death does not also confirm the certificate (`death.own_certificate`, and
    `approval.self` on the request);
  - a controlled drug given on the MAR is witnessed by a second nurse who proves who they are at the recording nurse's
    screen, never the nurse recording it (`witness.self`). The witness gives their own user name and password there, and
    their authenticator code when their account has one (`POST /api/v1/auth/witness`, ADR-014). It is checked as
    sign-in checks it: wrong ones count towards their lockout, nothing is accepted while the account is locked, and an
    unknown account gets the same answer. Every attempt is audited against the witness's account. Nothing is signed
    in. The confirmation it returns is good once, for that nurse, that patient and five minutes, and the dose names the
    witness's account. A high-alert medicine given is witnessed the same way, and so is every dose with no order behind
    it (nobody prescribed it, so the second nurse is the only other check). A ward order takes both flags from the drug
    master when it names an item of it, whatever the order form sent, and so does the order made for a medicine the
    pharmacy issues without a prescription line; a ward order typed in without an item of the master is always
    high-alert, so typing a name instead of picking the drug clears nothing.
  - a patient leaving against medical advice (LAMA, DAMA, and LAMA from the emergency department) is witnessed in the
    same way by a different member of staff, never the doctor who explained the risks (see Maker-checker, slice 8);
  - the second doctor's opinion on a termination over 20 weeks is that doctor's own, never the certifying doctor's, and a
    body released from the mortuary on the police's clearance is witnessed by a second member of staff (see
    Maker-checker, slice 9);
  - in the blood bank, grouping, cross-match and issue are not all one person: grouping and cross-match record the
    officer's account, and a unit is not issued by the officer who both grouped the patient and cross-matched it, nor
    plasma, platelets or cryoprecipitate (issued on the group alone) by the officer who grouped the patient, nor an
    uncross-matched unit by the doctor who released it (`bloodbank.issue_own_checks`, 403). Where
    `bloodbank.separateVerifier` is off, the one officer on duty issues it, audited at Warning
    (`bloodbank.issued_on_own_checks`), and the issue is flagged and listed for the medical officer's review (`GET
    …/requests?oneOfficer=true`). The officer who entered a donation's results does not verify them while the setting is
    on (`bloodbank.verify_own_results`). A patient's grouping is compared with the request's own first sample (a second
    grouping that disagrees is refused, `bloodbank.grouping_discrepancy`, as before) and with the groups confirmed on
    the patient's other requests, in any facility: one that disagrees is recorded but holds the request, at Warning, and
    nothing is cross-matched or issued on it (`bloodbank.grouping_history_discrepancy`) until another officer groups a
    new sample, which must agree with the first sample or the earlier group and replaces the first
    (`bloodbank.regroup_own_sample` for the same officer). The setting does not lift this; in an emergency, the doctor's
    release of O Rh(D)-negative red cells goes on meanwhile;
  - a unit of blood is started on the ward only after a bedside check by two staff, the second proving who they are at
    the first one's screen in the same way (purpose `blood.bedside_check`, `bloodbank.transfuse`). The patient's
    wristband and the bag are read and compared with the issue on the server; another patient's or another unit is
    refused and audited as a near miss. The patient's consent for the stay, the unit's expiry, its cross-match and its 4
    hours out of the blood bank are checked there too.
- **Attendance terminals that push** are registered with the IP address they push from, and punches from any other
  address are refused. A terminal registered before the address was required is held to the first address it calls from.
- **Switched-off controls are shown.** Outside development, System health shows a critical warning while two-step sign-in
  (`security.mfa_off`) or administration only from an enrolled desktop (`security.desktop_admin_off`) is off.
- **Patient portal scope.** A portal account sees the patients registered with the mobile number it signed in with
  whose number is verified (below), and family members on other numbers only through a family link in force (PP-01):
  - A link is made at the front desk, after staff check both people's identity documents and record who agreed, or in
    the portal with a 6-digit code sent to the relative's own registered number.
  - Codes are stored hashed and work for 10 minutes and 5 tries. Each account may ask for 5 an hour and each number may
    receive 3 in 15 minutes. Tries and requests sent at the same time take turns, so they cannot get past these limits.
    Asking gives the same answer whether or not the UHID and the number match.
  - The patient, the account holder or staff can end a link, and it stops on the next request. Making and ending links
    are audited, and a patient merge or the erasure that closes a portal account carries them along or ends them.
  - Signing in counts as proof of identity (for a privacy request, say) only for patients on the account's own number.
- **Links to the portal** (PP-01). Staff who register patients (`patients.register`, and who may open the record) can
  send a link to the portal to the mobile number registered for the patient, by SMS, WhatsApp or both, from the
  patient's record. The link is not a credential: it only starts the portal's sign-in for that number. Opening it shows
  the hospital and the number masked; asking for a code through it sends the code to the registered number with the
  sign-in's own limits, and only the code signs anyone in. So a link forwarded, or read off a shared phone, gets nobody
  in who does not hold the patient's phone.
  - The token is 128 random bits, kept only as its SHA-256 (masked in the audit trail like other secrets), and never
    shown to staff. A new link stops the earlier ones; a change of the patient's number stops them too, and so does the
    record being merged, marked deceased or inactive, or put in a protected category: every use checks the record as it
    is now and that it still has the number the link went to. Unknown, expired and stopped links all get the same 404.
  - No link is sent for a record in a protected category (HIV, mental health, MTP, sexual violence): a message to a
    phone may be read by someone else, so staff give portal access at the desk after checking that the number is the
    patient's own. Nor to a number that replied STOP on WhatsApp by WhatsApp alone (SMS still works).
  - At most 3 links per patient in 24 hours, counted under a lock so sends at once from two desks cannot get past it.
    Each send is on the patient's record history (`portal.link.sent`), and the link's own row is in the data audit.
- **Changing the registered number** (PP-01). The portal signs in with the mobile number on the patient's record, so a
  desk that could change it alone would hand the patient's records to whoever holds the number it typed (a
  social-engineering call, a recycled SIM). The edit (`PUT /api/v1/patients/{id}`) refuses a new number; staff who edit
  patients use Change number, which sends a 6-digit code by SMS to the new number only, and the number changes when they
  enter the code the patient reads out (`PatientPhoneChangeService`). Nothing is sent to the old number: the hospital
  chose a code to the new number over a notice to the old one. Removing the number, or sending it back unchanged, is
  still an edit.
  - Codes are kept only as SHA-256 salted with the change's id, work for 10 minutes and 5 tries, are judged one at a time
    under the change's row lock, and are used once. A number gets 3 codes in 15 minutes, counted under a lock on the
    number, whichever patients they were for; a newer code supersedes one still waiting; and the change is made only
    while the record still has the number it had when the code was sent (409 otherwise: send a new code).
  - What the change ends, in the same transaction: the links to the portal sent to the old number; the family members
    the old number's portal account saw move to the new number when no other patient in use keeps the old number (they
    stay with the account when one does, since it is still that patient's); and when the old number then reaches no
    patient's records at all, its portal sessions end at once, on every server, and the account forgets the patient's
    name and record, so whoever holds the number next signs in to nothing of theirs.
  - Both steps are on the patient's record history (`patient.phone_code_sent`; `patient.phone_changed`, a warning naming
    who asked and who confirmed), with the numbers masked and never the code.
  - The new number is verified with the change: the patient read out the code sent to it.
- **A number nobody has verified** (ASVS V6.6.1). Holding the number on a record is not proof of being the patient: the
  desk may have typed a digit wrong, or the telco may have given a disconnected number to someone new. Each record keeps
  when its number was verified and which number that was (`Patient.PhoneVerifiedAt`, `PhoneVerifiedNumber`), and the
  verification holds only while the record still has that number, so any change of it, by whatever route, starts over.
  - A number is verified at the desk with "Verify mobile" (a code to the number, entered as the patient reads it out:
    `PatientPhoneVerificationService`, the number change's code and limits), by a number change with a code, or in the
    portal by the patient's date of birth or UHID (`PortalRecordConfirmationService`).
  - The portal shows a record on the account's number only once its number is verified; until then it tells the account
    how many records wait, nothing else of them, not even a name, and a new portal account takes no name from them. A
    date of birth matches only a record that has it as given (not one worked out from an age). Wrong answers are limited
    per number, 5 in 24 hours, counted under a lock on the number so tries sent together take turns; every try is
    audited (`portal.record_confirm_failed`, `portal.record_confirm_throttled`, `patient.phone_verified`) without what was
    typed. Family links and the protected categories' shared-number rule are unchanged.
  - A report's PDF, a prescription, a bill and a discharge summary go to a patient's mobile number only once it is
    verified (`VerifiedNumbers`): to any other number the notice goes alone (the bill's template carries its PDF, so the
    receipt goes on WhatsApp instead, and the billing desk is told to verify the number or print the bill). E-mail is
    unchanged: a report still goes with its PDF to the patient's own address.
  - After the upgrade, only numbers given with a code (a number change) count as verified.
- Every access to a patient record is audited, and so is every way staff see one: a patient search (what was searched
  for, how many matched and which patients were shown, `patient.searched`), the visit list and its search, alike
  (`visit.searched`), the summary the banner shows, a lookup by UHID, a visit's details and the patient's visit history
  and payer (`PatientAccessAuditTests`, `VisitAndQueuePrivacyTests`).
- **Radiology images** from PACS reach the browser only through the server, as JPEG or PNG within a size limit, for
  people with `radiology.images.view` (doctors, radiographers, radiologists). PACS credentials stay on the server. A
  study's images are found by the study UID in HC360's database, and only series and objects PACS lists for that study
  are served, so naming another study's UIDs reaches nothing. Responses are never cached, opening a study's images is
  audited, and each person has a limited number of images in flight. A study is linked with PACS, or opened in the
  PACS viewer before linking, only when PACS holds exactly one study under its accession number with the patient's
  UHID as patient ID, so a mistyped accession at a modality never shows another patient's images.
- **ABDM health records** (EHR-08) are off until an administrator turns on `features.abdm`:
  - A record leaves as an ABDM FHIR document only through `/api/v1/abdm/bundles/*`, for holders of `abdm.export`
    (HospitalAdmin and MrdOfficer by default): one signed or released record at a time, from the caller's facility,
    under the restricted-record rules. Every export is audited as an access to the patient's record, and the document
    is never cached.
  - Sending it to another provider through ABDM needs the patient's consent artefact (checked against the records it
    names, the dates and its erase date, again just before sending) and the gateway, switched on and set up by an
    administrator; the records go encrypted for the requesting provider alone (Fidelius), to a push URL that must be
    https and is refused when it names this machine or a private address. NHA's client id and secret are a secret
    setting (`abdm.gateway.secret`, encrypted), and the gateway's status says only whether they are set. Its base URL
    must be https without a user name.
  - The gateway's callbacks are anonymous at the HTTP level and accepted only with a bearer token signed RS256 by a key
    in the gateway's published key set; anything else is refused with 401, and a call naming another HIP or HIU is
    ignored.
  - Checking a patient's ABHA sends ABDM only the ABHA number or mobile number already on the record, encrypted with
    ABDM's public key; the code and ABDM's token are not kept. Asking a patient for their records at other providers
    (`abdm.records.request`, doctors) is in the requesting doctor's name and audited; the patient decides in their app.
  - Records received from other providers arrive encrypted for a key pair made for that one request (Fidelius); the
    private key is field-encrypted and dropped when the transfer ends. The data-push endpoint carries no token (as
    ABDM's push has none): it admits a page only for a transaction the consent manager named for a request of the
    hospital's, still awaiting pages, under a consent still granted, and keeps nothing it cannot decrypt with that
    request's key or that names a visit the consent does not cover. Received records are shown as text (never their
    HTML narrative), each opening audited, and deleted outright when the consent is revoked or expires and at its
    erase date.
  - Linking, replacing or removing a patient's ABHA number or address is audited (`patient.abha_changed`), with the
    number masked, including a number a merge of duplicate records links to the surviving one.
- Only what is needed is stored:
  - **Aadhaar**: the full number, encrypted, and only when the person chooses to give it. See
    [Aadhaar numbers](#aadhaar-numbers) below.
    Checking a patient's identity with their Aadhaar fingerprint (INT-BIO) keeps the outcome, the last 4 digits and
    UIDAI's references, never the number or the fingerprint: a certified reader encrypts each capture for UIDAI before
    it leaves the device, HC360 Desktop and the server pass it on without logging it, and the request is signed with
    the AUA's certificate, whose key is an encrypted secret. Only enrolled HC360 Desktops can send a check, only with
    the patient's consent, and UIDAI's answer counts only for its own transaction (and with UIDAI's signature once its
    certificate is set). See [integrations.md](../modules/integrations.md#aadhaar-authentication-int-bio-patient-identity).
  - **ABHA numbers**: encrypted with AES-256-GCM. Their blind index, like the number, is left out of the audit trail's
    record of changes. A number must be 14 digits before it is stored; it has no published check digit, so a mistyped
    number cannot be caught until it is checked with ABDM, which needs the gateway (not live).
  - Uploaded documents: encrypted at rest.
  - **Online payments**: the gateway's settlement data is kept as ids, amounts, the UTR and the payment method only;
    the card network, issuer and type, descriptions and notes are dropped. Webhook events are kept by event id with
    the gateway's ids, never the body, which carries the patient's contact and card or bank details.
- Masking:
  - Lists show masked phone numbers.
  - **Contact details by role** (SRS PRV-03, minimum necessary): a patient's phone numbers, email, street address and PIN
    code, and the emergency contact's phone reach in full only roles holding `patients.contact.read`, those who contact
    or bill patients (front office, doctors, nurses, billing, cashier, insurance desk, CRM, medical records and
    administrators by default; Administration › Roles changes it). Everyone else gets them masked, on the patient's
    record and wherever another screen shows the patient's banner: the last four digits of a number, the first letter of
    an email, the town and state of an address. Editing a patient's details needs the permission too, so masked details
    are never saved back. `PatientContactVisibilityTests` calls every GET the API maps with one patient's ids, as a role
    holding every other permission, and fails if any answer carries a detail in full. Kept whole for their purpose: the
    FHIR API and ABDM exports (sharing the record, with the patient's consent), the privacy officer's data-principal
    requests (answering them gives the patient their own data), the controlled-drug register (the law asks for the
    address), and the audit trail (it must show what was changed; reading it is administration).
  - Every server log line is masked as it is written, exception text included: phone, Aadhaar and ABHA numbers keep only
    their last digits, e-mail and ABHA addresses only their domain, and tokens and passwords are removed.
  - Provider error text is masked the same way before it is stored, and integration logs strip PHI and secrets from
    payloads.
  - PostgreSQL logs statements slower than two seconds for tuning, but never their parameter values
    (`log_parameter_max_length = 0`, set by `Install-PostgreSQL.ps1`): those can be patient details.
- Patient links carry their secret in the address (feedback and unsubscribe tokens, verification codes). Request
  logs, error logs, traces and idempotency records hold the route template for those endpoints and for portal
  pages, for example `/api/v1/public/unsubscribe/{token}`, never the token itself (`LoggedPath`,
  `.WithSensitivePath()` on the endpoint).
- Consent capture (treatment, data sharing, SMS/WhatsApp, telehealth, research) supports the **DPDP Act 2023** notice
  and consent requirements. Withdrawing is as easy as giving (s6(4)): staff withdraw a consent from the patient profile
  or the chart with a reason, and it takes effect at once where HC360 acts on it (record sharing, campaigns, feedback
  requests and reminders). Withdrawing a standing permission ends every grant of the type, so no older copy keeps it in
  force. The consent stays as history with when, by whom and why. Consents follow the restricted-record rules, and
  every listing is audited.
- **Messaging opt-outs.**
  - After a number replies STOP to the hospital's WhatsApp messages, it gets only sign-in codes on WhatsApp, whichever
    module queued the message. The check runs when each message is delivered, and the notification log records it
    as suppressed.
  - The same reply withdraws marketing consent for the patients registered with that number. Each patient's consent
    history records the change and where it came from.
  - START resumes WhatsApp messages, and gives back only the marketing consent that a STOP withdrew.
  - Each reply is acted on once, even when the webhook is delivered again, and the latest reply wins.
  - A WhatsApp reply never changes SMS. Campaign SMS carry their own opt-out link.
- **Live updates** (SignalR) follow the same rules as the API. Every topic a screen subscribes to is checked, and
  anything else is refused:
  - Staff need the module's permission and may follow only their own facility's topics (lab, pharmacy, bed board, OT)
    and records (wards, department queues, telehealth sessions).
  - Restricted patients' topics need restricted-record access.
  - Portal users may follow only their own record and their own consultations. They never join a facility's channel,
    and cannot switch into a facility.
  - Tokens limited to a mandatory step (MFA enrolment, password change) may follow nothing and join no consultation.
  - An events connection lasts only as long as the token it opened with; a signed-out or revoked session cannot
    reconnect. (Video-consultation connections stay until the call ends.)
  - The video-consultation hub takes connections from anyone, as guests do not sign in. So each of its methods checks
    its caller itself (the link, the seat a join gave the connection, a signed-in caller's own permissions), and says
    that anyone may call it (`[AllowAnonymousHubCall]`, a policy that lets through hub calls and no HTTP request). From
    .NET 11 SignalR checks a hub method that says nothing against the fallback policy (sign-in), and it never reads
    `[AllowAnonymous]` on a method. `HubMethodAuthorizationTests` fails for a method of such a hub that says nothing,
    and keeps the methods open to anyone as a reviewed list. CI runs the hub journeys on .NET 10 and .NET 11.

### Aadhaar numbers

HC360 keeps the full number of a patient (registration, OP check-in, admission, the lab counter), of an in-patient's
attendant (on the admission, or as the ID shown for an attendant's pass) and of a person seen at a medical camp. Until
December 2026 it kept only the last four digits, and records made before still have only those until the number is entered
again. A visitor who is no attendant has only the last four characters of any ID kept, as before.

- **Optional, and with one tick.** No screen needs a number and nothing is refused without one. Beside each number is one
  tick, *The person agreed*. The server refuses a number without it, and keeps who ticked it and when
  (`aadhaar_consent_by`, `aadhaar_consent_at`; on an attendant's pass, whoever issued it). A medical
  camp's record keeps the same two; the camp entry screens and the Excel upload bring the tick itself. HC360 has no
  consent wording of its own: what a person is told, and how, is the hospital's (its decision, December 2026).
- **How it is kept** (`AadhaarCustody`). The twelve digits are encrypted with AES-256-GCM under the current data key and move
  with it when the key is rotated. Beside them are the last four digits, to show, and a keyed blind index on the original
  key, to find the person by. The number is in no other table: a visit, a lab order or a bill reads the patient's. It is
  entered once, and one number belongs to one patient (`ux_patients_aadhaar_index`).
- **Who sees what.** Every screen, list, print, export, message and the patient portal shows `XXXX XXXX 1234` at most. FHIR
  and ABDM documents never carry it. `patients.aadhaar.record` (front office, nurses, billing, insurance desk and lab
  technicians by default) adds a first number and shows nothing more. `aadhaar.open` (the hospital administrator alone by
  default) opens one in full, one person at a time, with a reason of at least 10 characters. Each opening is written to the
  audit trail (`aadhaar.opened`, PHI access, Warning) before the number is shown, with who, whose and why, never the number.
  A restricted patient's needs that access too. The answer is `no-store` and is not kept for repeated requests.
- **Where it never goes.** The audit trail's record of changes leaves the encrypted number and its index out. A number typed
  in a search box is recorded there as its last four digits (`AadhaarCustody.AuditedTerm`). Server logs mask it
  (`SensitiveText`), the AI features redact it, and a form's draft on the computer is saved without it (`draftJson`).
- **The law, as HC360 reads it** (for the hospital's legal adviser to confirm; section 3).
  - The Aadhaar (Sharing of Information) Regulations 2016, reg. 5: whoever collects a number says why, whether it must be
    given and what else will do, has the person's consent, and uses it for that purpose only. Reg. 6: never publish it,
    keep it securely, and no longer than the purpose needs.
  - The Aadhaar Act 2016, s.8A(4): whoever verifies a person offline (the QR code, offline e-KYC) may not collect, use or
    store the number. So HC360 has no Aadhaar QR scan: the number is typed as the person gives it.
  - UIDAI's Aadhaar Data Vault rules (a separate store, reference keys and a hardware security module) bind those who ask
    UIDAI to authenticate. Checking a fingerprint (`integrations.aadhaar`, off by default) would make the hospital one of them,
    directly or through its AUA. HC360 has no such vault: a number its fingerprint check links is still kept as the last
    four digits and the index only, and the check must not be switched on while full numbers are kept outside a vault.

### Personal data (DPDP Act 2023)
The Privacy module ([privacy.md](../modules/privacy.md)) carries the hospital's duties under the Digital Personal Data
Protection Act 2023 and the DPDP Rules 2025 (in force for hospitals from May 2027):
- **Rights.**
  - Patients see a summary of the data held about them in the portal at any time: what is held, why and on what
    basis, how long it is kept, and who received it.
  - They ask for corrections, erasure or a grievance to be answered, and name a nominee.
  - The front desk records the same requests for patients without the portal.
- **Answering requests.**
  - The grievance officer's queue shows each reply-by date (the hospital's published period, 30 days by default and
    never more than 90).
  - Data is given out, changed or erased only after the requester's identity, and their authority to act for the
    patient, has been checked.
  - Every reply names whom to contact.
- **Erasure stops at the law.**
  - What can go goes at once: optional messages, the patient's name on feedback, complaints and enquiries, the
    nominee, and the portal account.
  - Medical records, bills and the audit trail are kept for their legal period (medico-legal records permanently).
  - The request records until when.
- **Breaches.**
  - The breach register starts the Board's 72-hour clock when the hospital becomes aware of a breach.
  - It records the intimation, any extension and the detailed report.
  - Every person affected is told by SMS and e-mail, and in the portal: what happened, what it may mean, what the
    hospital is doing, what they can do, and whom to contact.
- **Retention.**
  - A nightly clean-up deletes the outbox (the full text of each message, sign-in codes included) after 30 days.
  - It deletes the message, integration and sign-in logs after a year (the Rules' minimum).
  - Medical records past their 3- or 5-year period are listed for the medical records team, never deleted
    automatically.
  - Every period is on one screen, and none can be set below its legal minimum.
- **Erasure and backups.**
  - Erased data stays in the encrypted backups until they are deleted: at most the longest a backup is kept and a day
    (343 days by default, as a backup of each month is kept a year). The erasure answer and the privacy notice say so. It is not crypto-shredded: the field keys are per
    purpose, not per patient, and every backup escrows every key so it restores on new hardware.
  - Every erasure is appended to the erasure ledger outside the database (`privacy/erasure-ledger.log`, beside the audit
    anchors, and beside the backups' second copy when one is set), by id only, each line sealed with the audit seal key.
  - Every nightly or manual backup carries the ledger inside its encryption, so the off-site copy has it too, and a restore adds its
    erasures, and those of the ledger's copy beside the backup file, to the ledger of the server it restores onto. So
    an erasure is applied again whichever copy the hospital recovers from, on new hardware too.
  - A database restored from a backup made before an erasure has it applied again as the server starts on it, before
    anyone uses the data, once, with a critical audit entry. A line whose seal does not verify is never applied, so
    write access to the folder alone cannot make the server erase someone's data. Keep the ledger with the audit
    anchors: on storage the database's administrators cannot write, and backed up with them.
- **Consent managers.** Their events are anonymous calls trusted only once the HMAC-SHA256 signature over the
  timestamp and body verifies with the secret shared with that consent manager (kept encrypted, shown once), within
  five minutes of the server's clock, each event acted on once. An artefact must name a patient by both UHID and
  registered mobile number. Withdrawals made at the hospital are sent back signed the same way.
- **Children.** Nothing outside health care that needs consent is recorded for a patient under 18 without a parent's
  or lawful guardian's consent verified by a code to their own mobile number (only a salted hash kept; 5 tries, 10
  minutes, 3 codes a number in 15 minutes) or their identity document (type and last four characters only). Marketing
  never reaches a child, and campaign audiences hold only patients known to be adults.
- **Significant Data Fiduciary.** Impact assessments are approved by someone other than whoever sent them (approval
  `privacy.dpia`), over the version sent; System health warns while a designated hospital has no DPO based in India, an
  overdue assessment or an overdue data audit.
- **AI services** ([ai.md](../modules/ai.md)). Every text is redacted first, and a cloud AI service is a processor:
  - Nothing goes to it without the facility's AI processing agreement (`ai.processingAgreement`, off by default;
    turning it on waits for a second administrator), as dictation goes to the speech service only under it.
  - Even then, only with a patient's record open: names are removed only for the patient in context, and patterns
    cannot find a name. A facility may let text with no patient open go anyway (`ai.cloudWithoutPatient`, off by
    default, waiting for a second administrator): the identifiers patterns find are still removed, and each call's
    audit entry says it had no patient.
  - Never anything in the context of a restricted (VIP) or confidential (HIV, mental health, MTP, sexual violence)
    patient, whatever the settings: not their text, and not their dictation either, which goes to the speech service
    (409 `ai.patient_kept_from_cloud`: the note is typed). Dictation with no patient open is refused too (409
    `ai.patient_required`) unless `ai.cloudWithoutPatient` is on. A speech server counts as inside the hospital by the same
    address rule as a local text model, and then takes both; HC360 cannot tell otherwise, so the refusal holds for any other
    speech server. The request's patient is checked as for note structuring before anything about them is looked at, so the
    endpoint cannot be used to learn whether a patient is restricted. An old link to a duplicate merged into such a record
    gets the same protection as the record kept.
  - A model the hospital runs on its own network (`ai.openai` with `local: true`) needs no agreement and takes what a
    cloud service may not have. The server accepts the flag only for a loopback or private IP address, or a host name
    with no dot or ending in `.local`, `.lan` or `.internal`; for any other host (Azure OpenAI, a public name) it is
    refused, and a flag saved on one is ignored. Without a local model, such a request is refused with the reason (409
    `ai.no_processing_agreement`, `ai.patient_required` or `ai.confidential_record`; the assistant answers the
    agreement's absence with the same 409), and nothing is sent or recorded.
- **Completeness.** An architecture test fails when a table that holds a patient id is missing from the personal
  data catalogue, so the data summary cannot fall behind the database.
- **Reports sent to patients.** The "report ready" e-mail carries the report's PDF, and so does the WhatsApp message
  when its template has a document header (LIS-07). E-mail is not end-to-end encrypted. Hospitals that do not want
  reports to travel that way set `diagnostics.reports.sendPdf` to `false`, with a WhatsApp template that has no
  document header: patients are then told the report is ready and open it on the portal, after signing in with a
  one-time code. The PDFs are made when the message is sent
  and are never stored, so they add no copy of the data to keep track of.

### Integrity and audit
- **Tamper-evident audit log**:
  - Each entry is hash-chained to the previous one, over every column: what happened, to what and whom, who did it
    (user, name, device, session, address), how severe it was and the correlation ID. Entries sealed before the chain
    covered every column are still checked against what was hashed then.
  - Database triggers block deletes and truncates, rows inserted pre-sealed, and every update except a complete seal:
    hash, chain position and previous hash together, linked to the sealed entry before it (checked at commit), with
    nothing else in the row changed. Each server, as it starts, puts back any of these triggers it finds dropped,
    turned off or changed, on the log and on each month's partition.
  - Each entry also carries a keyed seal: an HMAC-SHA256 of its hash under the audit seal key (`keys/audit-seal.key`,
    wrapped by Data Protection like the field key, so not in the database). Someone who can write the database and
    turns the triggers off can change an entry and compute the SHA-256 chain again from it, but cannot make the seals;
    once entries carry seals, none after may lack one. Backups escrow the key beside the field keys, and a restore puts
    it back, so a restored server verifies the seals it made.
  - Anchors outside the database: at most every hour (`HealthCare360:Audit:AnchorInterval`) the sealer appends the
    chain's end (position, hash, seal, time) to the anchor file (`audit/anchors.log`, or `HealthCare360:Audit:AnchorFile`:
    point it at storage the database's administrators cannot write) and to the server log. Every anchor's position
    must hold that hash, and the chain must reach the last anchor, so a chain cut short, or made again from an earlier
    point, is found even by someone who holds the key.
  - *A restore* takes the chain back to its backup's end, while the anchors written since name later positions. As HC360
    first starts after Restore-HC360.ps1, before anything is sealed (under the sealer's lock), it records the restore
    twice: an anchor of the restored chain's end carrying a restore mark sealed with the audit seal key, and a critical
    entry in the audit trail naming that point (`audit.restored`). The check then sets aside the anchors written before
    that anchor at later positions (they were of the chain the restore left behind) and checks everything else as
    before: a record changed or removed, before or after the restore, or an anchor written since that the chain does not
    match, still fails it. A restore mark counts only with both its seal and its entry, so whoever can write only the
    database, or only the anchor file, cannot pass a chain cut short for a restore; someone who holds the key and the
    database could, but only by adding a critical entry anyone reviewing the trail sees, and the copy of the anchors off
    the server keeps the anchors set aside. An auditor's export holds only the anchors in force. Tests:
    `AuditRestoreAnchorTests`, `AuditRestoreTests` (a real backup restored, on PostgreSQL).
  - Copies of the anchors off the server (`AuditAnchorMirror`): each anchor is appended, as it is written, to a second
    anchor file on another machine (`HealthCare360:Audit:AnchorMirrorFile`, a UNC path to a share the service may read
    and append to but not change) and/or sent to the syslog collector (`HealthCare360:Audit:AnchorsToSyslog`: facility
    "log audit", MSGID `AUDIT_ANCHOR`, the position, hash, seal and time as structured data). Someone who holds the
    server can rewrite its anchor file to match a chain made again; not the copy. The second file is brought level with
    the anchor file at every anchor and every five minutes, so anchors missed while the share was away follow, and a
    copy that holds an anchor the anchor file no longer has, or has with another hash, is a critical System health
    warning (`audit.anchor_mirror_mismatch`). While a copy fails, System health warns (`audit.anchor_mirror_failed`,
    critical after a day); a live server that copies its anchors nowhere is told so (`audit.anchor_mirror_off`, info).
    Tests: `AuditAnchorMirrorTests`.
  - Administration › Audit log › *Verify integrity* re-checks the chain, the seals and the anchors, and names the position
    of the first entry changed, moved or removed, even by someone who turned the triggers off (ASVS V16.4.2). It also
    fails on any seal outside the chain. The server that runs the jobs makes the same check by itself an hour after it
    starts and once a day after that. Every check, asked for or not, is written to the audit trail itself
    (`audit.verified`, critical when it fails), and while the latest one failed System health shows `audit.chain_broken`
    as critical.
  - Critical System health warnings are not left for someone to open the page: every five minutes the server that runs
    the jobs tells each new one to everyone who may see System health, in the app, and to the IT on-call number by SMS
    (and WhatsApp when switched on), as Wi-Fi alerts are. A warning is told again every day while it lasts, so one put
    off at go-live, such as nobody holding the backup recovery key, is not forgotten, and at once if it clears and comes
    back. Its SMS waits out an internet outage until the next day's is due. The Wi-Fi warnings are left to the Wi-Fi
    monitor, which tells them as they happen.
  - *Export for auditors* writes the sealed entries of a period, contiguous by position, with their hashes, seals and the
    anchors in range, to a JSON file (`audit.exported` is audited). An auditor checks it on any machine with
    `HyFib.HealthCare360.Server.exe audit verify-export --in <file> [--anchors <their copy of the anchor file>]`: the
    chain and the anchors, without HC360's database or key (the seals need the key, which only the server's own
    verification has).
  - Tests, against PostgreSQL: `AuditTrailTests` (the triggers, and each column changed behind them),
    `AuditSealTests` (a chain computed again without the key, seals taken off, a chain cut short past an anchor or made
    again at an anchored position, an export changed after it was made), `AuditTriggerTests`.
  - **A record's History.** A patient's registration record, a visit, a bill, a lab order and its report, and an
    admission have a *History* button: who created the record, changed it or acted on it, when, and each field from
    what to what, newest first, from the audit trail (`GET /api/v1/history/{type}/{id}`).
    - It holds the record's parts too, the rows its own screen shows as its content that the trail records apart from
      it, deleted ones included, each entry named by its part:
      - a lab report: each result on it (entered, by hand or from an analyser; verified; corrected) and each amendment;
      - a lab order: each test on it (ordered, cancelled) and each sample (collected, received, rejected, referred out);
      - a bill: its discount requests, receipts, refunds, credit notes and write-offs;
      - an admission: each bed the patient was put in or moved to.
    - And the approvals asked for on the record (maker-checker): who asked and why, who approved it, who rejected it and
      why, a request withdrawn, and one that failed when it was approved. A rejected request leaves nothing on the
      record itself; its History still has it.
    - It opens only for staff who may read the record (the record's own read permissions), by the rules that open the
      record itself: its facility, and the restricted-record rules of its patient. Patients are refused. A part is one
      the record's own screen shows to the same staff.
    - It keeps from its reader what the record's own screen keeps from them (`HistoryRedaction`):
      - a patient's phone numbers, email and street address, and the emergency contact's number, masked for staff who
        see them masked on the record (PRV-03);
      - the record's sensitive categories, put in or taken out, and their events, left out for staff who may not manage
        them, so a category taken out does not show once the record opens to everyone again;
      - a lab report's results, released or not, left out for staff who see released results only (clinicians, nurses):
        an unverified value must never guide treatment. They keep the report's releases and its amendments, which change
        released values only.
    - Values the trail masks stay masked. Reading a patient's record history is itself in the patient's access log.
    - The module that owns a record type declares it, with its parts (`IRecordHistorySource`).
    - The trail is read by record through the index `ix_audit_events_entity`. It is not in a migration, which would hold
      every audited write while it was built: the server that runs the jobs builds it after start, one monthly partition
      at a time and `CONCURRENTLY` (`AuditEntityIndex`), and later partitions take it from the parent.
  - The log is partitioned by month (SCAL-04). Each month's partition refuses TRUNCATE and DELETE as the table does, and
    the chain-link trigger refuses a seal that takes a chain position another entry has (a unique index would have to
    include the month). Partition upkeep never drops a partition, of the audit log or any other table: other records are
    deleted only by the Privacy retention schedule, row by row, at least as late as the law allows and with every run
    audited, and the audit log only by the purge below.
  - **How long it is kept, and the purge** (ADR-015). Permanently, unless holders of `admin.system.manage` (the Super
    Administrator by default) set a period: one asks, with a reason, and another approves (`audit.retention`); never
    fewer than 8 years, the period of the books of account whose changes the log records too (Companies Act s.128(5)).
    The retention screen and the settings API refuse its setting otherwise. A period removes nothing by itself: a purge,
    asked for by one holder and approved by another (`audit.purge`), removes whole months entirely before the cut-off
    (today less the period, to the month), only those at the start of the chain with every entry sealed, never the
    default partition, and is refused if what it would remove changed after it was asked for. Approved, in one
    transaction: the entries are exported in the auditor's format to the audit archive outside the database
    (`audit/archive`, or `HealthCare360:Audit:ArchiveDirectory`) and the file is checked; a purge record (boundary position
    and hash, months, entries, the export's name and SHA-256, who asked and who approved) is sealed with the audit seal
    key and an anchor of the boundary is appended to the anchor file; the months' partitions are detached and dropped; and
    `audit.purged` is audited as critical. *Verify integrity*, the daily check and System health then check the chain from
    the latest purge, once its seal and its anchor are checked: rows removed behind a purge record someone made up do not
    verify. Purge records are append-only (triggers refuse UPDATE, DELETE and TRUNCATE). The anchor file is not in the
    backups: a server restored after a purge verifies only with it put back. Tests: `AuditRetentionTests`.
- The controlled-drug registers (the pharmacy's of every Schedule H1/X and NDPS movement, and the prescriber's of every
  signed controlled line) are append-only in the database: a trigger refuses a delete, a truncate and any change but the
  patient link a merge of duplicate records moves (`ControlledDrugRegisterGuardTests`). Each line, and each move of its
  link, is in the sealed audit trail (`[Audited]`).
- CERT-In's Directions of 28 April 2022:
  - The server's log files are kept a year (`HospitalLogging.RetentionDays`, 367 days, so the last events of each day's file are a full year old before it goes, in a leap year too), on the Server Node, in India:
    the 180 days the Directions ask for, and the year the DPDP Rules 2025 ask for from 13 May 2027 (r.6).
  - Off the server, optionally (`HealthCare360:Syslog`, off by default): every log event, as it happens, to the
    hospital's syslog collector or SIEM in RFC 5424's format over TLS (RFC 5425, port 6514), so that what the server
    logged is kept where its own administrators cannot change it. The collector's certificate must name it and chain to
    the machine's roots or to the CA given (`CaCertificatePath`); a client certificate can be presented for mutual TLS.
    Each message is masked in the formatter itself, its text and every structured data value (`SensitiveText`, as the
    log file): no phone, Aadhaar or ABHA number, e-mail address or secret leaves the server. Events wait in a bounded
    queue while the collector is away; System health says when it cannot be reached (`logs.syslog_unreachable`) and
    when events were dropped from the queue (`logs.syslog_dropped`; the log file still has them). Tests: `SyslogTests`,
    `SyslogSinkTests`.
  - Each server checks its clock against NPL's and NIC's NTP servers (time.nplindia.org, samay1/samay2.nic.in; or the
    hospital's own, `HealthCare360:TimeSync:Servers`) every 15 minutes, and System health warns when it is more than a
    second off (`HealthCare360:TimeSync:MaxOffset`) or none answers. Windows Time keeps the clock; the check shows when
    it does not (`ServerClockTests`).
  - A breach that is also an incident of a kind CERT-In lists (Annexure I) is reported to CERT-In within 6 hours of
    the hospital becoming aware: the breach register shows the deadline beside the Board's 72 hours, says when it has
    passed, and records when CERT-In was told and its reference (`BreachCertInTests`). An incident with no personal
    data is recorded in the same register and closed with a note saying so.
- Records carry who and when on every change, and deletes are soft deletes. Every change to an audited record also
  writes a data audit event with each changed value (from/to); compound values such as addresses, cardiology
  findings and TTI results are recorded part by part. Binary values (a prescription's DSC signature and the bytes it
  signed, which name the patient) are recorded by their length and SHA-256, never copied into the trail. A text longer
  than 500 characters is recorded by its first 500, its length and the SHA-256 of all of it, so an edit further on still
  shows as a change while each row stays small.
- What the trail covers (`UnitOfWorkInterceptor`, in the transaction that makes the change):
  - Rows a record holds as a collection are audited with it (`[AuditedWithParent]`): the record's event lists the
    collection as it was and as it is (or, when it was not read first, the rows added and removed). So a coding's ICD
    codes, a tariff plan's bed multipliers, a package's inclusions, a template's medicines, a health check-up package's
    items, an instrument set's count sheet, a salary structure's pay heads and a user's roles and facilities are in the
    trail when they are replaced, however the change is made.
  - Account changes name the roles and facilities given and taken away (`user.created`, `user.updated`), and the
    permissions start-up gives a role or takes back at an upgrade are audited as an administrator's are
    (`role.permissions_changed`, with no user).
  - A change made in set-based statements, which the data audit does not see, writes its own entry in its transaction,
    naming the rows: a patient merge's moves in OT, dialysis, physiotherapy and blood bank with the bookings it cancelled
    (`specialtycare.records_moved`), each batch of the retention clean-up (`privacy.retention.purged`), an ABDM erase
    (`abdm.records_erased`), and a setting removed (`SystemSetting.delete`, with every value it had).
  - `AuditCoverageTests` (ArchitectureTests) fails for any table that is neither in the trail nor on its reviewed list,
    where each table has its one-line reason (technical tables, logs that are their own record, read models kept from
    audited records, catalogues imported as a whole). Lines written with a document but not yet audited with it (a
    receipt's payment modes, goods receipt and pharmacy sale lines, and the like) are on the list as such, so a new table
    cannot stay out of the trail unnoticed. `AuditedChangeTests` (IntegrationTests) read each of these changes back
    from the audit log.
- **Idempotency keys** on every write:
  - A WiFi retry replays the original result instead of creating a duplicate bill, payment or order.
  - The first attempt runs to its end even if the client goes, and its outcome is recorded before the answer is sent,
    so a client that lost the answer gets it on its retry. A failure is not kept, so its retry runs again.
  - A retry while the first attempt still runs gets 409 `idempotency.in_progress` with Retry-After. A first attempt
    still marked as running after 2 minutes did not finish (the server stopped while it ran): it is marked abandoned,
    and every retry gets 409 `idempotency.outcome_unknown`, telling the user to check before trying again. A request
    whose outcome is not known is never run a second time.
  - The apps keep the key of a write whose outcome is not known, so the same write sent again carries it: in memory and
    in the tab's sessionStorage for 24 h, under a SHA-256 hash of the user, method, path and body, never the body
    itself. A definitive answer and signing out forget it.
  - Stored responses are encrypted, because they can contain one-time secrets.
  - The AI endpoints' answers (dictation transcripts, SOAP drafts, interpreted commands) are never stored
    (`.WithoutStoredResponse()`). The key still stops a retry from running again, so there is no second AI call or
    quota charge. The retry gets 409 `idempotency.answer_not_kept`, and the user asks again.
- Optimistic concurrency: a record changed by someone else is never silently overwritten (REL-04). Every edit (PUT,
  PATCH) sends the version (`xmin`) of the record as it was loaded and gets 409 when it has moved on. An edit that
  leaves the version out is refused too: 400 where the record is edited, 409 where the first save creates it (a
  setting, a report, a nominee) and one exists. The few edits that guard another way (number formats, the analyser
  list, roster cells, a patient's consent switches) are named, with how, in the architecture test that fails the build
  for any edit without a version. The screens send the version their form was filled from, not one fetched since.

### Application hardening
- **Separate addresses** (ASVS V3.5.4). The staff app, the patient portal, the API reference and the executive dashboard
  outside the hospital each have an origin of their own, so script running on one cannot read the others' pages or
  storage, or use their sessions. Each address sends only its own app's files, asked for by their own names: the other
  spellings Windows takes (a backslash for a slash, a dot after a folder's name, a folder's short name) find none. The
  addresses:
  - The staff app, HC360 Desktop and the integrations: port 7360 (`HealthCare360:HttpsPort`).
  - The patient portal: port 7361 (`HealthCare360:PortalHttpsPort`). The portal runs third-party script, the payment
    checkout. Its address serves the portal's pages and API and the few endpoints it shares with the staff app
    (renewing and ending a session, public links, report and prescription checks, the server's name and switches,
    video consultations, health probes and provider webhooks). Nothing else answers there: no staff sign-in, page or
    endpoint. An architecture test fails if an endpoint needing a staff permission ever does.
  - It is the one address a hospital forwards a port to from the internet, so what services outside the hospital call
    answers there too: provider webhooks, the ABDM gateway's callbacks and the records other providers push
    (`/api/v3`), and consent managers' events (`/api/v1/consent-managers`). Each is anonymous and proves its sender with
    a signature or the gateway's token. The FHIR API and SMART on FHIR's OAuth endpoints stay on the staff app's address:
    an app's authorization hands the browser to the staff sign-in, and the FHIR API reads as a staff account. Partners
    outside the hospital reach them over a VPN (DEPLOYMENT.md, "Network checklist").
  - The staff app's address sends `/portal/...` to the same page on the portal's address, so links in messages sent,
    and QR codes printed, before the portal moved keep working. It does not serve the portal's own API or sign-in.
  - The API reference, while it is on: port 7362 (`HealthCare360:ApiReferencePort`), listening on the server machine
    only. It runs third-party script too, so its address takes no cookies and sets none.
  - The executive dashboard outside the hospital, while it is on: port 7363 (`HealthCare360:ExecutiveDashboard`),
    listening on the server machine only, for a tunnel's agent there to publish (DEPLOYMENT.md section 6; ADR-017). So
    the hospital opens no port, and the staff app stays on its network.
    - It serves the dashboard's pages and API, which read the headline KPIs, the reports that name no patient and the
      monthly report (docs/modules/analytics.md), export nothing, and the five endpoints its sign-in needs
      (the password, the code, renewing and ending the session, who is signed in). Nothing else answers there: no health
      check, public link, webhook or change to an account. The dashboard answers at no other address. Two architecture
      tests hold both.
    - Behind Cloudflare Access, it refuses each request without Access's own token (`CloudflareAccess`), so a second
      hostname put on the tunnel by mistake opens nothing. System health warns while it is set for Cloudflare without
      that check (`executive.no_access_check`), and when the keys to check with cannot be read
      (`executive.access_keys_unread`).
    - The visitor's address, for the sign-in limits and the audit trail, comes from the header the tunnel's agent names it
      in. The header is read at this address alone, which only a program on the server machine can reach.
  - Each address is told by the port a request arrived on, never by what the request says (its Host or
    `X-HC360-Client` header).
- Security headers:
  - Content-Security-Policy:
    - Scripts come only from the server, and pages connect only to the server, so injected script has nowhere to send
      what it reads.
    - The one exception is patient-portal pages, which may load Razorpay Standard Checkout: the `checkout.razorpay.com`
      and `cdn.razorpay.com` scripts, the `api.razorpay.com` payment frame, and the checkout's calls to
      `api.razorpay.com` and `lumberjack.razorpay.com`. Their opener policy allows the pop-ups some payment methods open.
    - The executive dashboard's pages, which go out to the internet, may load no media, worker or frame, and their
      Permissions-Policy allows no camera, microphone or payment.
  - X-Frame-Options through `frame-ancestors 'none'`.
  - `nosniff`, a strict referrer policy, and a Permissions-Policy that allows only camera/microphone for video consults.
  - `no-store` on API responses.
  - They apply to every response, including the staff and portal pages and their static assets, not just API calls.
- Rate limits on sign-in, OTP and public endpoints (per address), and on everything else per signed-in user. With
  several servers (below), every limit is counted for the hospital, whichever server answers: the sign-in and OTP limits
  per address in the database, and the others (public pages, partners, devices, HC360 Desktop's update, every request
  per user) on the Redis server the nodes share for real-time updates, each request one atomic Lua script timed by
  Redis's own clock (a sliding window for the per-minute limits, a token bucket for devices and users). Redis holds no
  address, device credential or user id: each budget's key is an HMAC of it under a key derived from the hospital's data
  key, as the database's is. While Redis cannot be reached (a call fails, or takes more than half a second), each server
  counts those limits on its own for 5 seconds at a time before it asks Redis again: the limits never lift (fail-safe),
  but a client may make each one's requests on every server, and System health warns (`ratelimit.per_server`) on each
  server that counts alone. A single Server Node counts them in its memory, as before. The limits are settings
  (`HealthCare360:RateLimits`, DEPLOYMENT.md), checked at start-up: none can be zero.
  - **What counts as one address** (`ClientAddresses`), for these limits and for the proof of work's failure counts
    (below): an IPv4 address; an IPv4 address carried in an IPv6 one (IPv4-mapped, 6to4, Teredo, and NAT64's well-known
    prefix `64:ff9b::/96`, RFC 6052, through which IPv4 clients reach a server on IPv6 alone) as that IPv4 address; and
    an IPv6 address from outside the hospital by its /64. A home, a phone on a mobile network or a rented server holds
    a whole /64 (RFC 6177) and can send every request from a new address in it (RFC 8981): counting by the /64 stops
    one host from sidestepping the per-address limits and the extra work asked of a failing address that way. It does
    not stop a client that holds more, a /56 or a /48, which has 256 or 65,536 /64s and so as many budgets. A coarser
    key would not do: mobile networks give each subscriber a /64 out of larger prefixes their other subscribers share,
    so counting by /56 or /48 would put unrelated patients on one budget. Against such a client the per-account and
    per-number limits (the account lockout, the codes a number may be sent and the tries each code has) and the proof
    of work remain the defence. The hospital's own network
    counts address by address, as IPv4 does: link-local and unique local addresses, the /64s the server has an address
    in itself (read again every minute), and `HealthCare360:Network:LocalNetworks` for other subnets that reach it over
    internet IPv6 addresses. The workstations on one WiFi share its /64, and do not share one sign-in budget. The
    audit trail, the logs, address allow-lists and the idempotency of anonymous requests keep the client's full address.
- **Anti-automation on the portal** (SRS SEC-06, ASVS V2.4.1; V11.1.4 in ASVS 4.0). The portal's anonymous requests
  that a script could abuse ask the browser for a proof of work first: asking for a sign-in code (which also signs a
  new number up, and sends an SMS), giving the code, sending feedback from a QR poster, a kiosk or a personal link, and
  placing a food order from the QR card at a bed.
  It is self-hosted Hashcash, in the manner of ALTCHA: no third-party CAPTCHA, so hospitals on a LAN keep working and no
  patient's traffic goes to Google or Cloudflare. There is no puzzle to see or solve, so it works with a screen reader.
  - **Challenge.** `POST /api/v1/public/challenge {action, subject?}` returns `1.{action}.{bits}.{expires}.{salt}.{signature}`:
    16 random bytes of salt, an expiry 5 minutes ahead, and an HMAC-SHA256 of the rest under the anti-automation key
    (`keys\anti-automation.key`, Keys and certificates, below). It names the kind of request it is good for (`otp`,
    `feedback`, `roomorder`).
  - **Work.** The browser finds a decimal nonce for which SHA-256 of `{challenge}{nonce}` starts with `bits` zero bits,
    in a Web Worker with WebCrypto, and sends `{challenge}:{nonce}` in `X-HC360-Proof`. The portal solves one in the
    background when a form appears, so the patient seldom waits; it says "Checking your browser…" only after 1.5
    seconds.
  - **Difficulty.** 14 bits by default: 2^14 (16,384) hashes on average. WebCrypto in a worker does some 20,000 to
    50,000 a second on a mid-range phone, so 0.3 to 0.8 seconds, a cost a person does not notice.
  - **What it is worth.** It is no wall: a native SHA-256 solver does 2^14 to 2^18 hashes in milliseconds. The proof
    raises the cost of cheap, high-volume scripting (every request needs a fresh challenge from this server and its own
    work, and a script has to run a solver at all). The rate limits stay the primary control: per address (above), and
    per number for sign-in codes (3 in 15 minutes, 5 tries each).
  - **Raised for failures.** Every 3 failures from an address (an IPv6 /64 from outside the hospital counting as one,
    as for the rate limits), or for a mobile number from any address, ask 2 bits
    more (four times the work), up to 18 bits (5 to 13 seconds on a phone). A failure is a refused proof, a rate-limit
    refusal, or a refused request (a wrong or expired code, too many codes, a dead link). A form that fails validation
    (feedback, a food order, or a sign-in code asked for a number that is not a mobile number) is answered before the
    proof is checked, so it neither spends its proof nor counts. The count for an address or a number lasts until 15
    minutes pass without a failure for it (each failure starts the quarter of an hour again), so a quiet quarter of an
    hour brings it back down and a steady trickle keeps it up. Addresses and numbers are kept only
    as keyed hashes: an HMAC-SHA256 under keys derived from the anti-automation key, since every IPv4 address and every
    one of India's mobile numbers can be hashed in minutes, and a plain hash would give them back. Past 30 failures
    (the most work any setting can ask for), a server counts at most one a minute for an address or number, so a flood
    of rate-limit refusals does not become a flood of writes; a count that cannot be stored is logged, does not change
    the answer, and is tried again a minute later.
    Giving a code names only its challenge: the work asked for it depends on the address, and when the attempt fails
    the server looks the challenge's number up (one lookup by key, on that path only), so wrong and expired codes count
    against the number as well.
  - **Checking.** One HMAC, then the kind of request, the expiry, one hash, and the bits against what the address and
    number need now. A good proof is spent: the challenge is remembered until a minute past its expiry and refused
    again. A single server keeps the spent challenges, the failure counts and the audit throttle (below) in memory. On
    several API servers (SCAL-01) they are in the database's cluster store (`platform.cluster_entries`, one statement
    each): a challenge is spent once for the hospital whichever server it is sent to, failures counted by one server
    raise the work every server asks for, and a refusal is audited once.
  - **Refusals** get one answer, whatever the reason: 403 `request.check_failed`, "We could not complete this request.
    Please try again." The portal then solves a fresh challenge, for the number when there is one, and tries once more.
    Each refusal is counted in the `hc360.anti_automation.rejected` metric (by kind and reason: missing, malformed,
    tampered, wrong action, expired, too easy, unsolved, replayed), and audited as `security.anti_automation_rejected`
    at most once per address and reason in 5 minutes (for the hospital, with several servers), so a flood cannot flood
    the audit trail.
  - **A too-easy proof is not a failure.** It was solved, for a challenge issued before the work asked of the address or
    number went up. The portal solves its sign-in challenge as the form appears, before the number is typed, so a
    patient whose number failed lately (they mistyped the code, or someone tried their number) meets this on every
    attempt. Such a refusal is counted in the metric but neither raises the work nor is audited, and the retry, solved
    for the number, gets in. A proof that does not solve its own challenge is unsolved, which is a failure.
  - **Accepted: the challenge shows recent failures for a number.** The challenge endpoint is anonymous and answers with
    the bits a given number needs, so asking for one shows whether the number has failed in the last quarter of an hour.
    It says nothing about whether the number has an account or who failed, anyone who typed the number can cause such
    failures, and the sign-in itself never says whether a number is registered.
  - **Settings** (Administration › Settings): `security.antiAutomation.enabled` (on unless set to `false`),
    `security.antiAutomation.bits` (14) and `security.antiAutomation.maxBits` (18); neither above 20, and a value
    outside 0 to 20 (or not true or false) is refused when it is saved. 2^20 hashes take a mid-range phone 20 to 50
    seconds on average, and an unlucky one in twenty three times that, still within the 5 minutes a challenge lives; at
    22 bits the average alone would be 1.5 to 3.5 minutes. Turning it off lets every request through without a proof.
  - Unsubscribing does not ask for one: its link is personal, and doing it twice changes nothing. Neither do the
    read-only public pages (the doctor directory, document checks, the privacy notice) or signed-in requests, which the
    per-user limits cover.
- **Several servers behind a reverse proxy** (optional, SCAL-01; DEPLOYMENT.md section 10):
  - The client's address is taken from `X-Forwarded-For`, and the scheme from `X-Forwarded-Proto`, only on a request
    from a proxy the site names (`HealthCare360:Network:KnownProxies` or `KnownNetworks`). Anyone else's headers are
    ignored, so nobody can claim another address to dodge a rate limit, an address allow-list or the audit trail. With
    no proxy named, the headers are never read.
  - Nothing that decides access lives in one server's memory alone: sessions, sign-in challenges, lockouts and
    break-the-glass grants are in the database, and a permission taken away, a session ended or locked, or a setting
    changed on one server expires the others' caches at once (PostgreSQL notifications). A server that cannot hear the
    others does not use those caches.
  - One-time tokens and attempt counters that must hold whichever server answers use the database's cluster store
    (`IClusterStore`): a token can be spent once, and every attempt is counted once, across all servers.
  - The keys are in a shared folder, wrapped by a Data Protection key ring that is protected with a certificate every
    server holds (key table below), never in the database. A server with keys of its own will not start on a shared
    folder that has none.
- Input validation on every request, with parameterised SQL through EF Core only. An endpoint that asks for validation
  never runs without it.
- Uploaded files are accepted by their content (PDF, PNG, JPEG, WebP, DICOM, SCP-ECG), and their stored name takes the
  matching extension, so a download can never produce a program or a web page.
- **Server documents** (reports, prescriptions, discharge summaries, bills, MIS reports):
  - Templates build their HTML only through an encoder that escapes every value unless it is already safe HTML, so
    data in a document (a patient's name, a doctor's note) can never become markup. Images can only be embedded as
    checked `data:` URIs.
  - Each document carries its own content security policy: no scripts, no network access.
  - The staff app gets a document as JSON and prints it, so the API never serves an HTML page.
  - PDFs are downloads (`Content-Disposition: attachment`) with `no-store`. Every print or download of a patient's
    document is written to the PHI access audit like the screen that shows the same record ("Downloaded lab report …
    as a PDF"), after the same permission, restricted-record and portal-scope checks. An MIS report that lists patients
    writes an entry for each patient in the file, as its Excel export does.
- **The PDF browser.** PDFs are printed by headless Microsoft Edge, run as the server's own service account:
  - It is controlled over private anonymous pipes, never a TCP port, so no other program on the machine can take
    control of it.
  - Scripts are switched off, and every http, https, ws, wss, ftp and file request is blocked, so a document can't
    run code or reach anything, local files included.
  - Each PDF is made in a tab of its own browser context. The browser has no extensions, no sync and no background
    networking, and it keeps its sandbox.
  - It runs in a job object that ends it, and every process it started, when the server stops. It starts inside the
    job, so none of its processes begins outside it, and it inherits only its own pipes. Its private profile folder is
    deleted.
- Calls to outside services follow no redirects and need TLS 1.2 or later.
- The API reference is off by default. If IT turns it on, it answers only on its own address on the server machine
  (port 7362), which takes and sets no cookies.
- The embedded browser in HC360 Desktop:
  - Opens only the hospital server; other sites open in the default browser.
  - Signs prescriptions with the doctor's DSC (`dsc.signPrescription`): the doctor picks the certificate in the
    Windows dialog, which shows what the bytes contain as the desktop reads them (never text the page sends), and the
    token asks for its PIN. The private key never leaves the token; one dialog at a time; nothing is stored. The
    server checks the signature again before it keeps it, and accepts only a certificate that chains to a CCA India
    root IT installed in its DSC trust folder — never one the operating system trusts, such as a domain's user
    certificate or a self-signed one (docs/modules/clinical.md, *Signing with the doctor's DSC*).
  - Captures fingerprints for Aadhaar identity checks (`fingerprint.capture`) only from a UIDAI-certified reader's RD
    service on `127.0.0.1` (ports 11100–11120, paths checked, no proxy, no redirects). The reader encrypts the capture
    for UIDAI; the desktop passes it to the page as it came, one capture at a time, and never logs or keeps it.
  - Answers bridge calls (printing, device identity, notifications, DSC signing, fingerprint capture) only from the staff app's pages. The patient
    portal and the API reference, which run third-party script, are on addresses of their own, so it opens them in the
    default browser.
  - Saves only document types HC360 produces (PDF, CSV, XLSX, XML, JSON, text, images, ECG/DICOM files, recordings,
    the hospital CA's .crt and a prescription's DSC signature as .p7s), and only from the server.
  - Denies permissions other than camera, microphone, clipboard and notifications.
  - Disables password autosave and autofill.
  - Disables DevTools unless IT's machine policy enables them (`"allowDevTools": true` in `policy.json`, which only an
    administrator can write). The user's own settings file cannot.
- The server runs as a dedicated virtual service account, and its data folder is readable only by that account,
  Administrators and SYSTEM.

### Backups and keys
- Nightly backups are **encrypted** (AES-256-GCM, chunked, every chunk authenticated) and copied to a second disk or
  NAS, so one failed disk does not take the database and every backup with it. `Install-HC360Server.ps1` refuses to
  finish an install with no `HealthCare360:Backup:SecondaryDirectory` unless `-NoSecondaryBackup` acknowledges the risk
  (a prominent warning is printed), and System health reports a live server with no second copy as critical
  (`backup.no_second_copy`, told to IT on-call); a training server (`SeedDemoData`) is not warned.
- **A copy leaves the building, and the server cannot delete it** (DEPLOYMENT.md section 8, "The off-site copy"). Each
  verified full backup is uploaded to an S3-compatible bucket in India, already encrypted with the recovery key, which
  the store never has.
  - Only over https (TLS 1.2 or later, no redirect followed), each request signed with AWS Signature Version 4 and
    carrying the SHA-256 and MD5 of its body, which the store checks. The access key is a secret setting
    (`backup.offsite.secret`), encrypted like every credential; changing it, or where the backups go
    (`backup.offsite`), waits for a second administrator.
  - Each copy is locked with S3 Object Lock in compliance mode for 35 days, and the access key's policy allows uploads
    but no delete, so a stolen key, an administrator, or ransomware on the server cannot remove the copies; neither can
    the store account's owner before the lock passes. A copy counts only once the backup file has been read again and
    matched its SHA-256 before the upload is finished, and the store's size and checksum of the copy match after.
  - The copy on a NAS can be made append-only too (no delete for the server's account, or a WORM folder); HC360 then
    notes that it kept the older copies, and nothing fails.
- **Two people hold the recovery key, one copy outside the building.** Each proof that someone holds the current key
  (they typed it in from their copy, when it was made or later, under Backups › Recovery key) is recorded with who and
  when; the key is never shown again. System health warns until two different people have, and when nobody has for 90
  days: the quarterly check of the copies. Typing a key in is open to holders of the backups permission; it changes
  nothing and is audited, without the key.
- Each backup is an archive holding the database, escrow copies of the field encryption keys, the hospital CA, the erasure
  ledger and the list of the stored documents it needs; the documents themselves (already encrypted) are kept once in
  the backup folder beside it (docs/design/incremental-backup.md). So a backup folder and its recovery key restore
  everything on replacement hardware, including identifiers such as Aadhaar and ABHA, which are unreadable without that
  key. The backup taken before an update holds the database and the keys only, for the version updated from.
- The archive records the SHA-256 of each document (in its document index, which names each copy by it; an older backup
  that holds its documents, as each was copied), and a restore checks every document against it. A
  document already on the disk restored onto whose bytes differ (damaged, or encrypted again since the backup) is
  replaced by the backup's copy, so the documents always match the restored database; the file it replaced is kept
  beside the documents folder, never deleted, and put back if the restore fails after it.
- **The hospital CA travels with the backups**, so a server restored on new hardware, from the second disk or the
  off-site copy, serves a certificate every workstation, tablet, HC360 Desktop and lab agent already trusts, and none
  has to be set up again in a disaster.
  - Every full backup carries the CA with its private key (after a switch, also the CA it replaced and the certificate that
    CA signed for it), as a PKCS#12 file inside the archive, beside the database and the field keys. It has no
    password of its own: the archive's encryption protects it exactly as it protects the database (AES-256-GCM under
    the recovery key, every chunk authenticated), which is the protection the CA's key must have, no weaker. The
    archive's manifest names the CA's fingerprint, and reading a backup checks that the file holds that CA with its key.
    A restore reads it in memory, never onto the disk, and installs it protected for the new machine with Data
    Protection, as `certificates import-ca` does.
  - *The trade-off, accepted.* Whoever holds a backup and its recovery key can now issue certificates the devices trust,
    as well as read every patient's record: the CA's key is exactly as safe as the database. The alternative, a
    password-protected export kept in the safe as a go-live step, adds a second secret to keep and goes stale at every
    rollover, and it is missing the day nobody made it, when every device must be set up again during a disaster; a
    recovery key and backup in the wrong hands already mean every patient's data exposed, the graver loss. So a backup
    and recovery key that may have been exposed now also mean the CA exposed: make a new CA with the new recovery key
    (Key policy, below).
  - A restore never puts back a CA the hospital has moved off: a server whose CA took the backup's place after the
    backup was made, by a rollover's switch or by `certificates new-ca` (whose CA it replaced may have been seen), keeps
    its own, which the devices trust now. Any other CA there, such as the one new hardware made as it first started, is
    kept under a new name, never deleted. A failure to install the CA is reported, and leaves the rest of the restore
    in place. A next CA prepared for a rollover is not carried. `certificates export-ca` and `import-ca` remain how a
    warm standby gets the CA.
- Every backup is read back in full and its database dump listed by pg_restore before it counts. A backup that fails
  this check is discarded and reported.
- A restore does not make HC360 issue a number twice (UHIDs, bills, receipts, GST invoices) or send a message twice. A
  high-water mark of every number series is kept outside the database, in the data folder and beside the backups'
  second copy, and start-up moves each series behind it past it, audited. The mark is sealed with the audit seal key:
  one written without that key, or by another installation, is not used, so nobody who can write the backup share can
  make the numbers jump. After Restore-HC360.ps1, outgoing messages are held until an administrator releases them
  (docs/modules/numbering.md, "After a restore").
- **The recovery key opens the backups**, and the hospital keeps it **offline** (ASVS V11.1.1, V13.3.2).
  - It is 256 random bits of its own, not derived from the data keys, kept on the Server Node with Data Protection
    (machine DPAPI) to encrypt new backups.
  - A holder of `admin.system.manage` makes a new one from Administration › Backups, after giving their password
    again. It is shown once, to them, as 14 groups of 4 letters and digits whose last group checks the others. Backups
    use it only once they type it back from their copy, so a key nobody wrote down never becomes the one backups need.
    Until then it waits, wrapped by Data Protection, beside the current key, in the folder the servers share when there
    are several (SCAL-01), so the confirmation may reach any of them; only the administrator it was shown to can confirm
    it, within 30 minutes, and it is never used before. The server deletes the key it replaces. Showing it and putting it to use are
    audited, without the key.
  - Every backup file names its key in a header that each chunk authenticates. The Backups list names each backup's
    key, and the restore tool says which key a backup needs when it is given another.
  - Until the first new key, backups use the original recovery key, derived from the original data key, which any
    holder of the backups permission could display before. System health warns while they do, and says so as critical
    when that key was never displayed, because then nobody holds it.
  - A restore on a machine without a recovery key of its own, such as new hardware, keeps the key it was given for new
    backups. A machine that has one keeps it.
- Signing and encryption keys are generated on the Server Node and protected with Windows Data Protection (DPAPI).
  A restore installs the field encryption keys protected for the new machine, and a different key already there is
  kept under a new name, never deleted. The keys are installed last, after the backup's database is in place. If an
  earlier step fails, the previous database is put back and the machine keeps its own keys.
- **Keys are rotated from System health › Encryption keys** (SRS SEC-07), by holders of `admin.system.manage`; each
  rotation is audited.
  - *Data encryption key.* A new key becomes current and encrypts new data at once. Every value and document names
    the key it was encrypted with, and a background job moves what was encrypted before to the new key, a little at a
    time: the protected columns of every module, secret settings, scheduled report files, and stored documents, which
    it rewrites only while no backup is copying them. The screen shows how much is left. An earlier key stays until
    nothing is encrypted with it, so anything not yet moved stays readable, and every backup carries every key the
    server has when the backup is made.
  - *Search indexes* (ASVS V11.2.2). The keyed hashes that find a patient by ABHA number, a policy by its number and an
    employee by PAN or bank account come from the current data key too, and name it. The same background job computes
    each one again with the new key, from the encrypted number beside it, once the rotation is a minute old (a search
    that began just before it still looks for the earlier index). Until then, and while it works, a search tries every
    key, so nothing goes missing.
  - *Retiring an earlier data key* (ASVS V11.1.1). The screen lists each earlier key with what is still encrypted with
    it. Once nothing is, and the current key has been current for a day (so anything still being encrypted with the
    old key as it changed has been written, and moved), it offers to retire the key. The administrator gives their
    password again, the server deletes the key, and the audit log records it. Stored answers to repeated requests are
    not moved: they are kept a day, so a key waits for them to expire. Nor is a change waiting for a second person's
    approval that holds an encrypted value (a corrected ABHA or Aadhaar number, a bank account, a secret setting): it
    stays exactly as it was asked for, so a key waits until each is approved, rejected or withdrawn, or lapses after 7
    days, and the screen says how many there are. Backups made before keep their own copy of the
    key, so they still restore, and a restore of one puts the key back. When it also makes that key current again (the
    backup was made while it was), rotate the data key again.
  - *What does not rotate.* The Aadhaar index stays on the original key: numbers linked before December 2026 have only their
    last four digits, so their index cannot be computed again, and one search must find every number. This is an accepted
    risk. The encrypted numbers themselves move to the new key. The original recovery key, which older backups open with, comes from the
    original key too; the recovery key is replaced on its own (above). The original key is therefore never retired.
  - *Sign-in token key.* New access tokens are signed with a new key, and the previous one is still accepted for the
    access-token lifetime plus a minute, so nobody is signed out. Another rotation waits until then.
  - *Anti-automation key* (an accepted exception to rotating from System health). It signs only the portal's
    proof-of-work challenges, which live 5 minutes, and keys the hashes of the addresses and numbers that failed lately;
    it protects no stored data, so it is rotated by deleting `keys\anti-automation.key` and restarting the server:
    challenges issued before stop working and browsers ask for new ones, and the failures counted so far are forgotten. Rotate it with the sign-in token key when the Server Node may have been exposed (Key policy, below).
- **Key policy.** Rotate the sign-in token key every year and the data encryption key every two years; System health
  says when either is due. Rotate both at once, and change the database password if the server signs in with one, when
  the Server Node, its disks or a backup may have been exposed, and when someone with administrator access to the
  Server Node leaves. Retire an earlier data key once System health shows nothing is encrypted with it; the backups
  made before keep their copy of it until they are deleted. Make a new backup recovery key when someone who has seen
  the current one leaves or a copy may have been exposed, and keep each one offline as long as backups made with it are
  kept. A backup and its recovery key that may both have been exposed carry the hospital CA's key too: make a new CA
  as well (`certificates new-ca`, every device set up again, docs/deployment/CA-ROLLOVER.md).

#### Keys and certificates

| Key or secret | Where | Protected by | Protects | Rotation |
|---|---|---|---|---|
| Data encryption keys (field master key ring) | `keys\field-master.key` (original) and `keys\field-keys\` (one per rotation, and which is current) | Data Protection (machine DPAPI) | AES-256-GCM, a key per purpose (HKDF): ABHA, Aadhaar and policy numbers, staff PAN and bank details, two-step verification secrets, secret settings, stored documents, scheduled report files, stored responses | System health, every 2 years or on exposure; an earlier key retired there once nothing is encrypted with it, the original never |
| Blind-index keys | Derived from each data key | As above | HMAC-SHA256 lookups of ABHA, policy, PAN and bank account numbers (the current data key's), and of Aadhaar numbers (the original key's) | With the data key, indexes computed again in the background; the Aadhaar index stays on the original key (it cannot be rebuilt for older records) |
| Backup recovery key | `keys\backup-recovery.key` (until the first new key, derived from the original data key); shown once, when it is made | Data Protection on the Server Node; two people keep a copy each offline, one of them outside the building, and type it in every quarter | Every backup file (chunked AES-256-GCM), which carries all the data keys and the hospital CA, and names its recovery key | Administration › Backups, by holders of `admin.system.manage` who give their password again, when someone who saw it leaves or a copy may be exposed or lost; each key kept as long as backups made with it |
| Off-site upload key | The secret setting `backup.offsite.secret`; the store's console | The data encryption key, as every secret setting | Uploads to the off-site bucket, which its policy limits to adding copies and reading them back: no delete, and each copy locked | In the store's console, then entered under Administration › Backups (a second administrator approves), when someone who saw it leaves or it may be exposed |
| Token signing key | `keys\jwt-signing.key`, and the previous one for minutes after a rotation | Data Protection | ES256 access tokens (10 minutes) | System health, every year or on exposure |
| Anti-automation key | `keys\anti-automation.key`, 256 random bits made on first start | Data Protection | HMAC-SHA256 of the portal's proof-of-work challenges (5 minutes; Application hardening, above), and, through keys derived from it, of the addresses and mobile numbers whose failures are counted (in memory, or in the database with several servers) | Delete the file and restart: challenges issued before stop working and browsers ask for new ones; not from System health, an accepted exception (above). Several API servers share it from the shared folder's `keys` |
| Data Protection key ring | `keys\dataprotection` | Machine DPAPI; with several servers, the ring in the shared folder is protected with the cluster key certificate (RSA, in each server's Local Computer store), and each server keeps its own DPAPI ring for its LAN certificates | The keys above and the LAN certificates' private keys | Automatic (library default, 90 days) |
| Cluster key certificate (several servers only) | The Local Computer's Personal store of each server; the PFX and its password offline, in the hospital's password safe | Windows (the private key readable by `NT SERVICE\HC360Server` and Administrators) | The shared Data Protection key ring, hence every key in the shared folder | Not rotated in place; to replace it, copy the documents and restore the latest backup into a new, empty shared folder named with the new certificate (DEPLOYMENT.md section 10, steps 2 to 4) |
| Hospital CA and server certificate | `certs\*.pfx.protected`; the CA also inside every backup | Data Protection; in a backup, the backup's own encryption under the recovery key, as the database (Backups and keys, above) | HTTPS on the hospital LAN; HC360 Desktop pins the CA | Server certificate re-issued 30 days before expiry; CA valid 10 years, never re-made by itself. System health warns 30 days before either expires. A backup and recovery key that may have been exposed are a CA exposed: make a new CA |
| Exported hospital CA | A `.pfx` file made by `certificates export-ca`, for a warm standby (replacement hardware takes the CA from the backup it is restored from); kept offline, or deleted once imported | A password of 16 characters or more (AES-256-CBC, PBKDF2-SHA256, 200,000 rounds), kept apart from the file | Issuing certificates that workstations trust | With the CA. A file and password that may have been exposed are a CA exposed: make a new CA (every workstation set up again) |
| PostgreSQL TLS certificate (warm standby) | `hc360-server.key` in PostgreSQL's data folder, copied to the standby with the database | File permissions: PostgreSQL's service account and Administrators | The replication stream between the Server Nodes | Made by `Enable-HC360Replication.ps1`, valid 10 years; made again when it is within 30 days of expiry (copy the new `hc360-server.crt` to the standby) |
| Replication password (warm standby) | On the primary, only its SCRAM verifier, in PostgreSQL; on the standby, `hc360-standby\replication.pgpass` beside the data folder; the hospital's password safe | File permissions on the standby: PostgreSQL's service account and Administrators | Streaming the database to the standby's address | Run `Enable-HC360Replication.ps1` with a new password, then `New-HC360Standby.ps1` with it |
| Database sign-in | None: the service's Windows account (`NT SERVICE\HC360Server`, SSPI), which `pg_hba.conf` and `pg_ident.conf` allow from this machine only | Windows | The server's PostgreSQL account | Nothing to rotate. Where the server signs in with a password instead (PostgreSQL on another machine), the password is in `config\hc360.settings.json` under machine DPAPI, and changed from System health every year or when someone who knew it leaves |
| Integration credentials (SMS, WhatsApp, e-mail, payment, AI) | Secret settings in the database | The data encryption key | Each provider's API | At the provider, then saved in Administration › Settings |
| Desktop and lab agent device secrets | Each workstation | DPAPI (user or machine) | A device's sign-in | Revoke and enrol the device again |
| Release signing key (HyFib's, ECDSA P-256) | The `HC360_RELEASE_SIGNING_KEY` secret of the release workflow, and one copy offline at HyFib; the public keys are built into HC360 (`ReleaseKeys.cs`) | GitHub's encrypted secrets: only the release job reads it, from its environment, never on a command line or in a log | The manifest of each HC360 Desktop package, which the Server Node, HC360 Desktop and its updater check before they take, offer or install it (SRS DED-18; Release signing key, below) | A new pair every few years, at once on exposure or when someone who held it leaves: release with both public keys, then sign with the new one |
| Doctors' Digital Signature Certificates (DSC) | The doctor's own USB token, issued by a licensed Indian CA; never on the server or in HC360 | The token and its PIN (the vendor's CSP/KSP); HC360 Desktop only asks Windows to sign | Their detached CMS signatures over prescriptions (SHA-256; ERX-04), checked by the server and anyone with OpenSSL | By the CA (one to three years); a new certificate signs new prescriptions, earlier signatures stay checkable with the certificate inside them |
| DSC trust anchors (the CCA India root certificates) | The server's DSC trust folder (`HealthCare360:Clinical:DscTrustDirectory`, by default `certs\dsc-trust` in the data folder): public certificates only, which IT downloads from cca.gov.in and checks against the thumbprints the CCA publishes | File permissions of the data folder: whoever can write there decides which certificates count as DSCs | Accepting a DSC signature: the certificate must chain to one of them at the signing time, be valid today and not revoked (OCSP or the CA's CRL when the CA can be reached, else the CA's CRL cached in `certs\dsc-crl`, believed only from the CA that signed it, whose age is kept with the signature), and be issued in the prescribing doctor's name; every printed copy re-checks the signature and chain and states the DSC only while it is Valid | When the CCA issues a new root, add it; a removed root turns the signatures under it to "not confirmed as a DSC" (`Untrusted`: printed as "Signed electronically", and not issued at all where the DSC is required). The folder is not in the backups or streamed to the standby: IT copies the roots onto new hardware and the standby (DEPLOYMENT.md, sections 4, 8 and 9), and System health warns while it is empty, or the server cannot read it (which counts as empty), and DSC signing is on |
| Passwords, refresh tokens, one-time codes | The database | PBKDF2-SHA512 (passwords), SHA-256 (tokens and codes) | Sign-in | Refresh tokens on every use; passwords rehashed when the work factor rises |
- Before start-up changes the database schema, it takes a backup and checks it. When that fails, the database is not
  changed.
- **Secrets in the settings file** (`config\hc360.settings.json`) are protected with Windows DPAPI for the machine:
  every connection string, which carries the database password where the server signs in with one, and every setting
  whose name ends in Password, Secret or ApiKey, such as an administrator-supplied certificate's password (SRS SEC-07).
  The server opens them as it loads the file, so a copy of the file is no use on another computer, and the file itself
  can be read only by SYSTEM, Administrators and the service. The installer protects them on every install and
  upgrade, and System health warns while one is in plain text. Integration keys are stored encrypted in the database,
  as before.
- **The server signs in to PostgreSQL with its Windows account** (ASVS V13.2.1), `NT SERVICE\HC360Server`, through
  SSPI, and not with a password: there is none in the settings file to copy, leak with a backup of it, or change.
  `pg_ident.conf` maps that Windows account to the database account, and `pg_hba.conf` takes the database account only
  that way and only from this machine, ahead of every other rule. Backups (pg_dump) sign in the same way. The installer
  sets this up once the server has started as it was, checks that the server then reaches the database, and puts the
  settings file, `pg_hba.conf` and `pg_ident.conf` back if it does not. With the superuser's password it also removes
  the account's old password; without it, PostgreSQL refuses that password anyway. The Windows sign-in needs PostgreSQL
  on the same machine: elsewhere, or after `-DatabaseSignIn Password`, the server signs in with a password, as below.
- **Two database accounts** (ASVS V1.4.3, V8.3.7): with `-CreateDatabase` the installer makes `hc360_owner`, which owns
  the database and every table, and `hc360_app`, the account the server works as, which may SELECT, INSERT, UPDATE and
  DELETE rows and EXECUTE functions, and nothing else (`deploy/windows/hc360-database-roles.sql`). It owns nothing, so
  neither a flaw in a request's SQL nor someone holding its password can alter a table, drop or turn off the audit
  trail's triggers, or TRUNCATE it. Start-up applies migrations and puts the audit triggers back as the owner
  (`ConnectionStrings:HospitalOwner`, protected like the other connection strings), and so do the jobs that add monthly
  partitions and their indexes; requests run as `hc360_app`. A purge of the audit trail drops its months through
  `audit.drop_purged_month`, a SECURITY DEFINER function that drops only the oldest, fully sealed months of the audit
  trail (a purge record without the server's seal still fails verification). A database installed before the split is
  handed to `hc360_owner` as it is (`REASSIGN OWNED`). A server whose tables belong to another account and that has no
  owner connection string stops at start-up and says so. Tests: `DatabaseRolesTests` (on PostgreSQL),
  `tests/deploy/Test-InstallerDatabaseRoles.ps1`.
- **Where the server signs in with a password, it is changed from System health** (SRS SEC-07), by holders of
  `admin.system.manage`, which only SuperAdmin has by default. HC360 makes a new random password that nobody sees and
  sends PostgreSQL only its SCRAM-SHA-256 verifier, so the password never appears in a statement or the database's
  logs. The settings file is written before the change is committed and put back if the commit fails, so the two agree.
  When a failed commit cannot be checked because the database is out of reach, the old password is kept and the server
  log says how to recover. New connections use the new password at once, and each change is audited.

#### Disk encryption
HC360 does not require BitLocker, or any full-disk encryption, on the Server Node: HyFib decided so on 25 November 2026
(SRS revision 2.2, SEC-05). Nothing installs, checks or reports it, and HC360 needs no TPM. A hospital may still turn
BitLocker on: HC360 works the same either way.

What that leaves open. The keys HC360 keeps on the server (the data keys, the backup recovery key, the hospital CA's
key, the settings file's secrets) are protected by machine DPAPI, on the same disk as the data, and someone who has
the disk can unlock DPAPI away from the machine. So whoever takes the server or its disk can read every record in the
database, the stored documents and the backups made with those keys, and can issue certificates the workstations
trust. Field encryption still protects identifiers in a copy of the database alone, as HC360's backup encryption
protects a copy of the backups alone. A server or disk that goes missing is a breach of patient data: rotate its keys,
and make a new hospital CA (CA-ROLLOVER.md), which sets every workstation up again.

In its place, the server's physical security (go-live checklist C4 and Gate C):
- a locked room or cabinet, its key held by named staff;
- a firmware (UEFI) administrator password, start-up from the internal disk only, USB and network start-up off and
  Secure Boot on, so nobody can start another system on it to copy the disk;
- a disk that leaves the hospital, for a repair, a replacement or at the machine's end, wiped first or destroyed;
- the hospital's written acceptance of this risk before go-live.

#### Release signing key
HC360 Desktop updates itself from the Server Node (SRS DED-18), so workstations need no internet access. Each release's
HC360 Desktop package comes with a manifest (product, version, file name, size, SHA-256, release date and the oldest
server it works with), signed with HyFib's release signing key: ECDSA on the P-256 curve with SHA-256, HyFib's own key
rather than a commercial code-signing certificate. The public keys HC360 trusts are built into its code
(`src/shared/HyFib.HealthCare360.WindowsInterop/Updates/ReleaseKeys.cs`), so nothing on a workstation or the server can
add one, and every copy of HC360 runs the same checks (`ReleasePackages`):
- The **Server Node** takes a package in (`desktop publish`, which Install-HC360Server.ps1 runs for the package beside
  the server package) only when its manifest is signed by a trusted key, is for HC360 Desktop, matches the package, is
  not older than the one offered and fits this server's version. It checks the package again before offering it, so
  one changed on disk afterwards is withdrawn.
- **HC360 Desktop** asks for it with its device credential, over the connection pinned to the hospital CA, checks the
  signature and that it is newer than itself before it downloads, and the size and SHA-256 after.
- The **updater**, run as SYSTEM by the "HC360 Desktop update" task, trusts nothing in the staging folder, which every
  user may write to: it checks the signature, the product, the version and the package itself, holds the package open
  so nobody can change it until it is unpacked, unpacks only what it checked, and never writes or deletes there. It
  installs only while HC360 Desktop is closed, never goes back a version, and puts the previous version back when an
  installation fails. Users may start the task ("Restart to update") but not change it.

An unsigned package is never installed by itself, and no release is made unsigned: the release workflow stops when
the package is not signed. HC360 Desktop can update itself only from a version that already trusts the key, so the
first version a workstation installs must be signed; a key added later would reach each workstation only when someone
reinstalled it by hand. Until HyFib has set up its key, no release can be made. A pull request that changes the release
build still runs it, unsigned and unpublished, and never receives the key. Workstations installed from a package without
a signature, before this, are upgraded with `Install-HC360Desktop.ps1`. IT can turn self-update off on a computer with
`"autoUpdate": false` in its policy (`Install-HC360Desktop.ps1 -NoAutoUpdate`).

**Setting up the key, once (HyFib):**
1. On a computer HyFib controls, install GitHub CLI and sign in as an administrator of the repository
   (`winget install --id GitHub.cli`, then `gh auth login`). Then, in a PowerShell window with no screen sharing, run
   `.\tools\release\Sign-HC360Release.ps1 -NewKey`. The key is made in memory and shown once: copy it onto paper (or
   into the company password manager), press Enter, and type or paste the copy back. Only a copy that matches line by
   line, capitals too, is taken. The script then stores the key as the release workflow's secret
   `HC360_RELEASE_SIGNING_KEY` with GitHub CLI, from standard input, and prints the public key with its id. Nothing of
   the private key is written to the computer's disk, so it needs neither disk encryption nor a USB drive; the script
   does not start where PowerShell transcription or module logging is on.
2. Keep the copy offline: sealed in the safe, or in the company password manager. With the secret, which nobody can
   read back, it is the key's only copy. Never photograph it, send it, or keep it on a computer.
3. Add the printed public key to `ReleaseKeys.Trusted` and merge that before tagging the first release. The release
   workflow stops without the secret, checks each signature against the keys built into that same release, and fails
   when the key is not among them, rather than publish a package no workstation would take.

Make the key on a computer HyFib controls, never in a CI job or a hosted development session: the private key must not
pass through any log, transcript or shared machine.

**Rotating it** (every few years, at once if it may be exposed, or when someone who held it leaves): make a new pair as
above with `-SecretName HC360_RELEASE_SIGNING_KEY_NEXT`, so that the current key still signs; add the new public key
beside the old one and release that version signed with the old key; then replace the `release-signing` environment's
`HC360_RELEASE_SIGNING_KEY` secret with the new key, typed in from its copy (Settings › Environments ›
`release-signing` › Environment secrets, never the repository's Settings › Secrets and variables › Actions, which a
branch's workflow run could read), delete the environment's `HC360_RELEASE_SIGNING_KEY_NEXT`, and remove the old public
key a release or two later, once every workstation runs a version that trusts the new one. A key that was exposed is
removed from `ReleaseKeys.Trusted` in the next release; until a workstation has that release it still trusts the old
key, so tell hospitals to upgrade.

### Dependencies, secrets and code scanning
CI runs these checks on every pull request and on main. A pull request cannot merge while one fails.
- **Known-vulnerable packages fail the build**, whatever the severity, and whether the package is a direct or a
  transitive dependency:
  - NuGet audits every restore (`Directory.Build.props`).
  - `pnpm audit` checks the web apps' lockfile.
  - The daily **Security audit** workflow runs both audits on main, so an advisory published while the code is not
    changing still fails a run.
  - An advisory reviewed as not affecting HC360 is accepted explicitly, never by lowering the level. For NuGet, add a
    `NuGetAuditSuppress` item to `Directory.Packages.props`. For npm, add the advisory under `auditConfig` in
    `pnpm-workspace.yaml`. Each entry has a comment giving the reason and the date to look again.
- **Patching security advisories** (SRS SEC-11): an advisory against a package HC360 uses is patched within 7 days
  of the day it was first seen when it is critical, and within 30 days otherwise.
  - `.github/security-advisories.json` records the day each open advisory was first seen. The
    `Security patch windows (SEC-11)` job in CI, the daily Security audit and the release run
    `.github/scripts/patch_windows.py` on what `dotnet list package --vulnerable` and `pnpm audit` report.
  - The check fails when an advisory is past its window, or is reported but not recorded. It warns 3 days before a
    window ends. A release is not made while it fails.
  - When an advisory first appears, record it in the change that deals with it:
    `python3 .github/scripts/patch_windows.py --nuget <listing> --npm <audit> --record`, then commit the file. The
    commands that make the two files are at the top of the script. Never change a `firstSeen` date by hand.
  - Patching is updating the package (or the SDK, for the .NET runtime). Accepting an advisory as not affecting HC360
    (above) also ends its window, because the audits then leave it out. Run `--record` again to drop advisories that
    are gone.
  - The script's tests use saved audit output and dates (`.github/scripts/test_patch_windows.py`), and run in CI.
- **SBOMs**: every release attaches a CycloneDX 1.6 SBOM for each package it ships, listed in `SHA256SUMS.txt`
  with the packages. CI makes the same files on every change and keeps them with the run.
  - `HC360-Server-<version>-win-x64.cdx.json` covers the server and the staff app, portal and executive dashboard it
    serves. `HC360-Desktop-…` covers HC360 Desktop and its updater, and `HC360-LabAgent-…` the lab agent. The staff
    app, the portal and the executive dashboard also get one each (`HC360-Staff-…`, `HC360-Portal-…`,
    `HC360-Executive-…`).
  - The .NET SBOMs come from the CycloneDX .NET tool (`.config/dotnet-tools.json`), with the .NET runtime packs a
    self-contained package carries added. The web ones come from cdxgen reading `src/web/pnpm-lock.yaml`
    (`tools/sbom/package-lock.json`), without development-only packages. Both tools are pinned, and Dependabot
    updates them. `.github/scripts/sbom.mjs` makes the files and checks each against the CycloneDX schema.
  - HC360 ships no container images, so there is no image to scan. `deploy/docker/compose.dev.yml` is for developers
    only.
- **Tools that do not ship**: the SBOM tool (cdxgen, `tools/sbom`), which runs inside the release build, and the
  demo site's deploy tool (wrangler, `tools/demo-site`) each pin their whole tree in a lockfile of their own.
  - CI and the daily Security audit fail on a high or critical advisory against either (`npm audit --audit-level=high`).
    The patch windows (SEC-11) cover only what HC360 ships, so these are not recorded in
    `.github/security-advisories.json`.
  - Fix one by updating the tool, past Dependabot's 7-day wait. Where no release of the tool has the fix yet, hold the
    package at a fixed version in the tool's `overrides`, within the same major version, and say why in its
    `package.json`. Held now:
    - body-parser at 2.4.0 under cdxgen 12.9.3 (GHSA-27r3-jxmh-p828; cdxgen's server mode, which the release does not
      run, is where it is used);
    - tar at 8.2.3 under cdxgen 12.9.3, outside its major version: every 7.x has high advisories
      (GHSA-25mm-r35j-6hgm, and from 3 December 2026 GHSA-mhqm-9wj8-w7r4, GHSA-7c32-79xj-j3jp and others), fixed
      only in tar 8.0.2, and 8.2.0 and earlier have seven more (GHSA-9pfw-68pj-348w and others, 30 and 31 December
      2026). cdxgen 12.9.3 still pins 7.5.22, and 12.9.5 pins 7.5.24. cdxgen calls only `x` (extract), which tar 8
      keeps, and reads the lockfile without installing anything, so it unpacks no tarball; CI's SBOM job checks each
      file it makes;
    - parse5 at 8.1.1 under cdxgen 12.9.3, outside its major version too: GHSA-wp8c-jm64-5g84 (22 December 2026) is in
      7.0.0 to 8.1.0 and has no 7.x fix, and cheerio, which cdxgen reads HTML with, asks for 7.3. cdxgen reads no HTML
      for a pnpm lockfile, and CI's SBOM job checks each file it makes;
    - domutils at 4.1.2 under cdxgen 12.9.3, outside its major version too: GHSA-42h4-gpjh-8xhf (seen 23 December 2026)
      is in 4.0.2 and earlier and has no 3.x fix, and cheerio asks for 3.x. As with parse5, cdxgen reads no HTML for a
      pnpm lockfile, and CI's SBOM job checks each file it makes;
    - ws at 8.23.4 under wrangler 4.173.1: 8.23.3 and earlier have GHSA-rx28-c24h-x234, GHSA-w7p6-25gg-jppr,
      GHSA-8862-65x6-997w and GHSA-25qv-j4h4-x525 (30 and 31 December 2026), and miniflare's newest release pins 8.23.1.
  - Moderate and low ones wait for the tool's next update. On 12 December 2026 these were eight moderate advisories
    under cdxgen 12.9.3. Five are through glob 13.0.6 and minimatch 10 (four since 1 December, and
    GHSA-c6wh-w8c3-cv3g since 5 December):
    - a glob that keeps walking after its AbortSignal fires (GHSA-3g3m-2fjr-6pw4);
    - glob's `ignore` patterns without the brace-expansion limit (GHSA-qxr8-q827-836c);
    - glob's absolute `ignore` pattern skipped when the `root` or `cwd` path contains braces (GHSA-c6wh-w8c3-cv3g);
    - pattern amplification in minimatch (GHSA-g3hv-75wg-m249);
    - minimatch's `escape()` matching more or less than its input (GHSA-c859-jr93-m5j4).

    The release build gives cdxgen the repository's own lockfile and patterns, so none is reachable with outside input.
    cdxgen 12.9.3, its newest release on 12 December 2026, pins glob at exactly 13.0.6. glob 13.0.7 fixes the first of
    them; the other four are fixed only in the next major versions of glob and minimatch.

    Three, since 10 December, are through css-what 6.2.2, which cdxgen reaches through cheerio 1.2.0 and
    cheerio-select 2.1.0:
    - css-what's `parse()` overflowing the call stack on a deeply nested selector (GHSA-2xp8-p559-r942);
    - its `stringify()` doing the same on a deeply nested selector's tree (GHSA-9j36-46c5-8qff);
    - names that keep raw CSS delimiters, or lose their escapes in `stringify()`, so that a selector written into a
      stylesheet can change rules outside its scope (GHSA-4x64-245j-54h4).

    cdxgen uses cheerio, and so css-what, only to read two go.dev pages about a Go package, with four selectors of its
    own, and it writes no stylesheet. The release build runs it for JavaScript only (`--type js`), and the repository
    has no Go module, so that code does not run. css-what 8.1.0 fixes all three, but the newest cheerio-select on
    12 December 2026, 2.1.0, still asks for css-what 6, so no release of cdxgen can take the fix yet.
- **Dependabot** proposes updates every Monday: NuGet packages, the web packages, the .NET SDK (the server and HC360
  Desktop ship the runtime that comes with it) and the CI actions.
  - Minor and patch updates come grouped, and CI tests them like any change.
  - A new release waits 7 days first, long enough for a hijacked release to be caught and pulled. Microsoft's .NET
    packages and the SDK do not wait, because their monthly releases carry the security fixes.
- **CI actions** are pinned to commits, and no job keeps the checkout's token.
- **Secret scan:** gitleaks checks every commit in the history of the change under test, not only the latest files.
  On a pull request, that is GitHub's merge of it with main: the pull request's commits and all of main's.
  - A commit on another branch is checked in that branch's own pull request, against that branch's `.gitleaks.toml`,
    so a test fixture on one branch cannot fail another's checks.
  - The daily **Security audit** workflow also scans, for every branch and tag, the commits main does not have, each
    against its own `.gitleaks.toml` and `.gitleaksignore` (main's `.gitleaks.toml` when it has none), so a branch that
    never has a pull request is scanned too (`.github/scripts/branch_secret_scan.py`). A finding fails that run, which
    emails whoever last changed its schedule, and is listed in its summary; it never fails a pull request. The run also
    fails when gitleaks reads fewer commits than git has for it, as gitleaks says "no leaks found" when git cannot read
    a ref.
  - A branch's own `.gitleaks.toml` decides what is allowlisted on it, in its pull request and in the daily scan alike,
    so whoever can push a branch can allowlist values on it. An entry reaches main only through a reviewed pull request.
  - Values reviewed as not secret, such as the fixed fake tokens in the tests, are listed in `.gitleaks.toml` with
    where they come from, in the same change as the value.
  - A real secret found in a commit must be revoked at its provider first. Removing it from the files is not enough,
    because the history keeps it.
  - What a merge commit changes beyond the merge git makes on its own (resolving a conflict, say) is in no commit's
    diff, so the scan does not read it. On 14 November 2026, 116 of the 547 merges in main's history had such changes,
    and gitleaks found nothing in them (`gitleaks git --log-opts="--merges --remerge-diff HEAD"`).
- **Static analysis:**
  - **.NET:** every security analyzer rule is an error, including those off by default: native library loading, TLS
    and certificate validation, weak cryptography, insecure randomness and SQL built from text. An accepted exception
    is a `[SuppressMessage]` next to the code, with its justification; each one is listed below. Test projects are
    exempt from the SQL-text and randomness rules, because test code never ships.
  - **Web apps:** ESLint refuses code built from strings (`eval`, `new Function`, `javascript:` links). It also refuses
    HTML written straight into the page (`innerHTML`, `insertAdjacentHTML`, `document.write` and the like), where
    React's escaping does not apply. A reviewed use carries an `eslint-disable` comment saying why its markup is safe.
    The only one is the portal's in-page print, whose templates escape every value.

- **CodeQL code scanning** (`.github/workflows/codeql.yml`) analyses the server, HC360 Desktop and the lab agent (C#),
  the web apps (TypeScript), the CI's scripts and the training videos' pipeline (Python) and the CI workflows, with the
  `security-extended` queries. It runs on every pull request, on main, and every Monday so that new queries reach code
  nobody is changing.
  - A finding of high or critical severity fails the pull request. On a pull request, CodeQL reports only findings in
    the lines it changes, as code scanning does; the runs on main and every Monday report everything. Each run checks
    whether GitHub Code Security is on for the repository, and acts on the answer:
    - **On:** the results go to Security › Code scanning, and its check fails a pull request that adds such an alert.
    - **Off:** GitHub refuses the results, so they are not uploaded. Instead, each `CodeQL` job checks them itself
      (`.github/codeql/check-results.ps1`). It lists every finding in the job summary and on the line it is about, and
      fails for one of high or critical severity.
  - CodeQL's default setup should stay off, because this workflow is the advanced setup: it scans every language
    default setup does here, with more queries. While both are on, GitHub refuses this workflow's results. The upload
    step's log says "CodeQL analyses from advanced configurations cannot be processed when the default setup is
    enabled", and the check named *CodeQL* on each pull request ends neutral, "Error when processing the SARIF file".
    Each `CodeQL` job then warns about it and checks the results itself, as while Code Security is off.
  - What turns default setup on is the organisation's security configuration attached to this repository, *GitHub
    recommended*, which enables it. It is not enforced, so a repository administrator can switch back: Settings › Code
    security › Code scanning › CodeQL analysis › Switch to advanced, or
    `gh api -X PATCH repos/HyFib/HyFib-HealthCare360-NanaHospitals/code-scanning/default-setup -f state=not-configured`.
    `gh api repos/HyFib/HyFib-HealthCare360-NanaHospitals/code-scanning/default-setup` then answers `not-configured`,
    and the next run's upload step says "Analysis upload status is complete". Should default setup come back (the
    neutral *CodeQL* check is the sign), look first at the security configurations the organisation applies.
  - Test code and generated route files are left out. For TypeScript, Python and the workflows the filter is
    `.github/codeql/codeql-config.yml`; for C#, which CodeQL analyses as it is compiled, the workflow builds only the
    shipped projects, so the tests are left out but the database migrations, part of the server, are analysed.
  - A finding is fixed in the code, never hidden by turning a query off. One of high or critical severity reviewed as
    a false positive or an accepted risk is marked where it is: a `// codeql[<query id>]` comment (in Python,
    `# codeql[<query id>]`) on the line just before it, with the reason beside it. While Code Security is off, that
    comment is what keeps it from failing the check. With Code Security on, also dismiss the alert on GitHub with the
    same reason. Medium and low findings do not fail the check. The first run's alerts and how each was handled are in
    the table below, with four medium ones ruled on later.

| CodeQL alert | Where | How it was handled |
|---|---|---|
| Clear-text storage of sensitive information (high) | `IdentitySeeder.CreateInitialAdministratorAsync` | False positive: what it flags is the log line giving the path of `initial-admin-password.txt`, which CodeQL takes for a password because the file's name contains the word. Marked with a `codeql[...]` comment there; with Code Security on, also dismiss as "false positive". The file itself does hold the first administrator's one-time password, so the installer can show it. That is an accepted risk: the data directory is open only to administrators and the service, and HC360 deletes the file as soon as `admin` sets a new password (and at start-up if that already happened) |
| Clear-text storage of sensitive information (high) | Portal `lib/payments.ts` `rememberPendingPayment` | Fixed in the code (6 December 2026). Before the gateway's own payment page opened, the tab kept which bill or appointment it paid, in `sessionStorage`, so the page could confirm the payment when the patient came back. It was reviewed as a false positive at first (a random id and an order row id, no personal or clinical data), but the portal no longer keeps it at all: the server remembers which payment was started last, and the page the gateway sends the patient back to asks it (`GET /api/v1/portal/payments/latest`, `PortalPaymentEndpoints`; [portal.md](../modules/portal.md#payments)). That also works when the phone closed the tab while the patient was in a UPI app. The `codeql[...]` comment is gone, and there is nothing to dismiss: the alert closes when code scanning next analyses main |
| Clear-text storage of sensitive information (high) | Staff `lib/offline/offlineUnlock.ts` `write`, and its test | False positive: to open the offline copy from a locked screen during an outage, the app keeps a verifier of the PIN or password, never the secret: a random salt and an HMAC of PBKDF2-SHA512 of it (210,000 rounds, as the server hashes), keyed by a key derived from the session's key, which is non-extractable and held only in memory. A copy of the stored entry can neither be reversed nor test a guess away from the live session, and five wrong tries wipe it. CodeQL does not take WebCrypto's PBKDF2 and HMAC for hashing. Marked with a `codeql[...]` comment there (and in the test, which puts the sealed entry back to show this); with Code Security on, also dismiss as "false positive" (the test's as "used in tests") |
| User-controlled bypass of sensitive method (high) | `AadhaarAuthRouter.AuthenticateAsync` (Integrations) | Fixed in the code. The router decided whether to ask UIDAI on a consent flag taken from the request. The flag is the staff member's statement that the patient agreed, which UIDAI's request carries the same way (`rc="Y"`), so the router's check was no credential. Consent is now part of the check itself: `AadhaarFingerprintCheck` cannot be made without it, and the endpoint refuses a request without it (400) |
| Missing XML validation (medium) | `RdService.Load` (WindowsInterop, HC360 Desktop's fingerprint reader) | False positive: UIDAI publishes no schema for an RD service's answers, so there is none to validate against. The parser refuses DTDs and external entities, caps the size, and checks the root element. Numbers are parsed and range-checked, the paths the service names must be plain local paths, and the rest is carried as text. With Code Security on, dismiss as "false positive" |
| Exposure of private information (medium) | `IntegrationSettingsReader`, `IntegrationLog`, `ReportDeliveryService` | False positive: the "private data" is the constant name of the e-mail integration (`email`), not an address. With Code Security on, dismiss as "false positive" |
| Log entries created from user input (medium) | `ErrorHandling` (request path, correlation id), `FhirEndpoints`, `MealPlanService`, `GatewayWebhookLog` | False positive: each value is cleaned or checked before it is logged (masked path, correlation id and event id checked against a pattern, route template and printable resource type, internal error codes). With Code Security on, dismiss as "false positive" |
| Log entries created from user input (medium) | `KeyRotationService.RetireDataKeyAsync` (Platform, retiring a data key), twice | False positive: the key's id comes from the request's path, but is logged only once it has matched a key in the ring, whose ids are 16 hexadecimal digits. Any other id, one carrying a forged log line among them, is refused as not found before anything is logged (`KeyRotationTests.A_key_id_not_in_the_ring_is_refused_before_it_is_logged`). Only an administrator allowed to manage the system, who has given their password again, gets that far. With Code Security on, dismiss as "false positive" |
| Network data written to file (medium) | `src/web/demo/capture.mjs`, the demo's recording tool | False positive: writing the server's answers to files is what the tool is for. It records what HyFib's demo server answers each demo role, one file per role, in a folder the developer names. A developer runs it by hand (`src/web/demo/README.md`); no workflow runs it, and nothing in `src/web/demo` reaches a hospital (`Publish-HC360.ps1` builds only `src/web/apps`). With Code Security on, dismiss as "false positive" |
| File data in outbound network request (medium) | `src/web/e2e/lib/stack.mjs` `get`, the end-to-end stack's health check | False positive: the file is the instance's own record, `instance.json`, which the stack writes when it makes the instance and reads back (`readInstance`). The only part of it that reaches the request is the record's `staff` address, `https://localhost:` and the instance's port, as the URL, and the request has no body: it asks the test instance on the same machine whether it is ready. The hospital CA certificate read just before it, passed as `ca` to check the server's certificate, is not what was flagged: the query looks only at a request's URL and what is written to it (CodeQL's `NodeJSLib.qll`, `NodeHttpUrlRequest`), and the same finding was raised before that code was added. Only the user running the stack can change the record (`instancesFolder` refuses an `E2E_ROOT` others could write to). A developer runs it by hand (`src/web/e2e/README.md`); no workflow runs it, and nothing in `src/web/e2e` reaches a hospital (`Publish-HC360.ps1` builds only `src/web/apps`). With Code Security on, dismiss as "false positive" |
| Missing origin verification in `postMessage` handler (medium) | Portal `lib/proofOfWork/solver.worker.ts` | False positive: the handler is a dedicated Web Worker's, not a window's. A dedicated worker receives messages only from the page that started it, through its `Worker` object (`lib/proofOfWork/index.ts`; MDN, *DedicatedWorkerGlobalScope: message event*), so there is no other origin to check. It solves the proof-of-work challenge it is given and posts back the answer. With Code Security on, dismiss as "false positive" |

| Rule | Where | Why it is accepted |
|---|---|---|
| CA5359, certificate validation off | `ServerClient.FetchCaCertificateAsync` (Desktop) | Trust on first use: the CA it downloads is only trusted once its fingerprint matches IT policy or an administrator confirms it |
| CA5359, certificate validation off | `ServerApi.FetchCaCertificateAsync` (lab agent) | The same, at enrolment: the CA it downloads is used only if its fingerprint equals the one IT passed to the installer |
| CA5350, HMAC-SHA1 | `Signatures.*HmacSha1Base64` (Integrations) | Twilio signs its webhooks with HMAC-SHA1 |
| CA5351, MD5 | `S3Client.Md5` (Platform, the off-site backup copies) | S3's `Content-MD5` header and its ETags are MD5 by the protocol, and Object Lock requires the header: a check against damage on the way, beside the SHA-256 every request is signed with. Nothing secret depends on it |
| CA2100, SQL from text | `MigrationBaseline` (Platform) | Constant catalogue queries with parameters, and the DDL EF Core generates |
| CA2100, SQL from text | `BackupRowCounts.CountAsync` (Platform, the key tables' rows a backup records and a test restore checks) | A table name cannot be a parameter. The names are HC360's fixed list, or a backup's manifest that recorded them; each must be `schema.table` in lower-case letters, digits and underscores, and is quoted. Nothing comes from a request |
| CA2100, SQL from text | `PostgresTools.CreateAsync` (Platform, the test restores' scratch database) | `CREATE DATABASE` takes no parameters. The name is HC360's own (`hc360_restore_test_`, 8 hex digits of the SHA-256 of the hospital database's name, `_` and 12 random hex digits); the encoding and locale are the hospital database's, read from `pg_database` and quoted as literals |
| CA2100, SQL from text | `PostgresTools.DropAsync` (Platform, the same) | `DROP DATABASE` takes no parameters. It drops only a name that matches the pattern of this hospital database's scratch databases (`hc360_restore_test_`, its 8-digit code, `_` and 12 hex digits), checked first: never the hospital's database, nor the scratch database of another HC360 database on the same server |
| CA5398, fixed TLS versions | `Program.cs` (server), `OutboundHttp` (calls to providers) | TLS 1.2 is the floor on purpose, because older Windows versions still allow TLS 1.0 and 1.1 |

## 3. What the hospital must do

1. Use WPA2/WPA3-Enterprise for the clinical SSID. Keep guests on a separate network that cannot reach the server.
2. Keep the Server Node patched (Windows Update during a maintenance window), on a UPS, and physically secured, since
   its disks are not encrypted and the keys that decrypt the stored data live on the same disk (Disk encryption): a
   locked room or cabinet, a firmware password, start-up from its own disk only, and any disk wiped or destroyed
   before it leaves the hospital.
3. Give each person their own account and the smallest set of roles. Review users and roles every quarter, and
   deactivate leavers the same day.
4. Turn on two-step verification for everyone who handles finance or administration, not only administrators.
5. Give the backup recovery key two holders, each with a copy kept offline: one in the hospital safe, the other outside
   the building (at a holder's home or in a bank locker), so a fire takes at most one. Both type it in under Backups ›
   Recovery key when it is made, and again every quarter, which checks that each copy can still be found and read.
   Keep the postgres password offline, in the hospital safe. Send the backups off site to a bucket with Object Lock and
   an upload-only key (DEPLOYMENT.md section 8). Run a restore test every quarter, from the off-site copy at least once
   a year.
6. Review the audit log for break-the-glass and restricted-record access every month (NABH IMS).
7. Record a suspected personal data breach in Privacy › Data breaches as soon as it is known: the Data Protection Board
   must be told without delay, and sent the detailed report within 72 hours. Report it to HyFib as well.
8. Name the grievance officer in Privacy › Privacy settings. Register the privacy SMS templates with DLT and set their
   template ids, as for the other SMS templates (`privacy.request.received`, `privacy.request.closed`,
   `privacy.breach.notice`); without them those SMS are not sent.
9. Confirm the retention periods in Privacy › Retention with the medical records committee and a legal adviser, and
   review the charts it lists as past their period. Delete by hand, within the backup period, any copy of a backup
   taken off the Server Node and its second copy: the erasure window the privacy notice states covers only those two,
   and the off-site bucket, whose lifecycle must expire each copy as its lock passes (DEPLOYMENT.md section 8).
   Keep the erasure ledger (`privacy/erasure-ledger.log`) with the audit anchor file, and set the backups' second copy
   so a copy of it outlives the Server Node's disk.
10. If the modality worklist is used, open its port in the firewall for the modalities' addresses only, keep it on the
    imaging network, and remove a modality from the worklist settings the day it is retired or moved.
11. Give every attendance terminal that pushes over ADMS a fixed IP address, and enter it as *Only accept from this IP
    address* on the terminal in HR › Terminals. ADMS carries no key, so without the address a device that knows the
    terminal's serial number can add punches in its name.
12. Keep Microsoft Edge updating on the Server Node: it makes the PDFs, and HC360 restarts it regularly so updates apply.
    Decide whether report PDFs may go by e-mail and WhatsApp (`diagnostics.reports.sendPdf`, on by default), and say so
    in the privacy notice.
13. Before checking identities with Aadhaar fingerprints, have the AUA (or the hospital as one) approve the consent
    words staff read out, the privacy notice's paragraph on it, and what its authentication logs must hold: HC360 keeps
    each check without the Aadhaar number. The full numbers the desks keep would then need an Aadhaar Data Vault with a
    hardware security module, which HC360 does not have: do not switch the check on before that is settled. Install only
    UIDAI-certified readers and their makers' RD services, keep the RD service subscriptions current, and keep the AUA
    signing certificate's .pfx and password out of e-mail and shared folders.
14. Register each consent manager the hospital accepts in Privacy › Consent managers, and give it the signing secret
    shown once, over a channel the consent manager agrees. Deactivate one the day the hospital stops accepting it.
15. Once notified as a Significant Data Fiduciary, record it in Privacy › Significant data fiduciary, name the Data
    Protection Officer (based in India), keep an impact assessment for each processing activity, and engage the
    independent data auditor every twelve months. Register the `privacy.guardian.code` SMS template with DLT.
16. Decide each restricted-record case left to the hospital (section 2, Restricted records, "Left to the hospital"):
    whether the front office, the queue, the wards, the laboratory, the OT coordinator, the physiotherapists, the
    mortuary, billing and the other desks listed there should go on serving a restricted (VIP) patient from a list that
    masks them, or be refused until someone who may open the record does it. Tell HyFib which should check. Then give
    `patients.restricted.read`, or `patients.break_glass`, to the roles that must serve such patients where a check now
    stops them: by default only doctors and nurses may break the glass, and only the hospital administrator holds
    restricted-read. Since 6 December 2026, for a restricted patient:
    - the front office and lab technicians can no longer retry a lab order's charges or cancel one of its tests, and lab
      technicians and pathologists can no longer receive an outside report, assign an analyser's result, or release or
      amend a report, as they already could not open the order or enter or verify results;
    - the pharmacist can no longer close a restricted patient's entry in the dispensing queue, authorise or turn down a
      refill, cancel a ward indent, or submit an adverse drug reaction report about them, as they already could not open
      the entry, the refill, the indent or the report;
    - the front office can no longer change or cancel a restricted patient's admission, move them within the ward or
      ask for their transfer, or post in their video consultation's chat or record their answer to being recorded, as
      they already could not open the admission or the call;
    - the OT coordinator can no longer change a booking's plan, retry its charges, record a checklist, a count or the
      recovery record, or list, add, remove or correct its materials (15 actions);
    - no default role can record a physiotherapy assessment, save the plan, book the sessions or close a referral, since
      `physio.treatment.manage` belongs to the physiotherapists alone (and the super administrator);
    - the cashier, billing and the front office can no longer take a card or UPI sale on the counter's terminal, change
      who pays for a visit or see how a refund may be paid out, as they already could not collect at the counter;
    - the medical records officer can no longer report a restricted patient's birth or death to the Registrar, as they
      already could not open the entry: someone who may open the record (by default the hospital administrator) reports
      it, within the time the Registration of Births and Deaths Act sets;
    - the CRM executive can no longer reschedule, record, cancel or send the reminder of a restricted patient's follow-up
      call, or send them a feedback link, as they already could not open the follow-up;
    - the blood bank officer can no longer group or cross-match a restricted patient's sample, authorise a single sample
      or cancel their request, as they already could not open the request;
    - the dialysis technician can no longer record a session's pre-assessment, start, readings or completion, cancel it,
      or change the patient's dialysis profile, infection status or dialyzers, as they already could not open the session
      or the profile;
    - billing and the insurance desk can no longer open a restricted patient's policy by its id, as they already could
      not open the stay it is shown on.
    The app already refused each of them the page these actions are on, so no screen they use changes.
17. Before publishing the executive dashboard outside the hospital (DEPLOYMENT.md section 6), decide whether Cloudflare may
    handle what passes: it opens the encryption to pass the pages on, so the figures, and the sign-in as it is typed, go
    through it readable. Through Tailscale nobody else can read them. Set up Cloudflare Access before the address exists,
    list people by their own e-mail address, and publish nothing else on that tunnel. Give `analytics.executive.remote`
    only to those who need the figures outside, `analytics.executive.monthly` rather than `analytics.executive.reports`
    where the monthly report is enough, and review them and Access's list with the roles every quarter. Keep the
    tunnel's token as you keep a password, and update the tunnel's agent every month. `Stop-Service Cloudflared` on the
    server cuts everyone outside off at once.
18. Before the desks ask for Aadhaar numbers (section 2, *Aadhaar numbers*), have the hospital's legal adviser settle, and
    tell HyFib:
    - the lawful purpose the full number is kept for, and that it is used for nothing else;
    - what the person is told, and how: HC360 only records the tick *The person agreed*, so the wording, the notices and any
      signed form are the hospital's;
    - how long a number is kept once the purpose is over, and who takes it off a record when a person asks (Edit patient,
      with approval; the attendant's on the admission; a camp visitor's under Find camp visitors).
    Then give `aadhaar.open` to as few people as possible and review the `aadhaar.opened` entries in
    the audit log every month. Never publish or send a number in full.

## 4. Reporting a vulnerability

Email **security@hyfib.com** with the steps to reproduce. Please do not include real patient data. We acknowledge
reports within 2 working days and keep reporters informed until a fix is released.
