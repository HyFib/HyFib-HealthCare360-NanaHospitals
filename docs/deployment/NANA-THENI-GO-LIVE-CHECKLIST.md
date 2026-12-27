# Nana Hospitals, Theni: the go-live checklist

**Status: to use from 23 November 2026.** Written from `main` at `970c544b` and the commits that added this file.
It puts every step of the installation in one order: the release, the server, the workstations, the lab PC and the
devices, through to the first month live. Each step says who does it, what to run, what shows it passed and what to
keep. The detail stays where it is: each step names the section of [DEPLOYMENT.md](DEPLOYMENT.md),
[NANA-THENI-READINESS.md](NANA-THENI-READINESS.md) (*readiness*) or
[RELEASE-1.0.0-READINESS.md](RELEASE-1.0.0-READINESS.md) (*release report*) that holds it. Where this list and a script
disagree, the script decides: tell HyFib.

How to use it:
- Print it. Tick each box, and write beside it the initials, the date and where the evidence is kept.
- Phases run in order: a phase starts once the gate before it is signed. Phase B starts today, alongside the rest.
- The evidence holds machine names, addresses and MAC addresses, and no patient data. Keep it with the site's records,
  not in this repository.
- The longest path: the release (A), one day for F and G, one night for the first backup (H), days of data entry for the
  item master and the opening stock (J1, J2), then three working days of parallel run (K2).

## Where things stand on 24 November 2026

Read from the repository on that date, not from the site:

| | State | For the site |
|---|---|---|
| An installable release | **None.** The repository has no tag and no release. `ReleaseKeys.Trusted` is empty, so the release workflow refuses to publish (R2) | Phase B, and phase C with the preflight HyFib sends ahead of the release, can go ahead now. From D on, a package is needed: one HyFib builds for the test server (E), the signed release for the live server (F) and every workstation |
| Readiness | "Not released, and not ready for patients" (release report, 18 November). 12 of its 15 blockers and highs were fixed on 19 November; the [gap review of 21 November](../reviews/GAP-REVIEW-2026-11-21.md) lists what is left, with new P0 findings by wave, and many were fixed on 21 and 22 November | HyFib's engineering lead confirms each finding of the waves going live against its fix and test (A1). This list does not judge them |
| The workstation installer | Fixed with this checklist (`7dfde83d`). Run from the extracted desktop package, as DEPLOYMENT.md section 5 says, it stopped on every workstation: "HC360 Desktop package not found" | Install workstations from a release that has the fix |
| WebView2 without the internet | Fixed with this checklist (`994ef4a5`, `1a540fe1`). The release's package carries no WebView2 installer. The hospital bundle and the workstation kit do, and the workstation installer runs it, once Windows finds it signed by Microsoft | Only a PC without WebView2 needs it (G3). Windows 11 has it |
| The hospital bundle | Added with this checklist (`a8d94f7f`, `56e4b68e`). Every run of the release workflow keeps one zip: the packages, EnterpriseDB's PostgreSQL installer, Microsoft's WebView2 installer, `HC360-Setup` (double-clicked, it starts the guided installer), `START-HERE.txt` and checksums ([DEPLOYMENT.md](DEPLOYMENT.md) section 1, *The hospital bundle*). Until the signing key exists, it is an unsigned build, named so. The guided installer refuses a live server from it (`6ebaa144`), and installs PostgreSQL from it without the internet (`f9ae52b5`, `21e8d719`) | The package of D and E; the signed release's bundle for F |
| An installation on Windows | Added with this checklist (`b151c40d`). The *Install test* workflow installs the bundle on a new Windows machine: PostgreSQL from the bundle, the guided installer for the test server, HC360 Desktop, the test server's removal and the guard after it. Before it, nothing had installed HC360 end to end on Windows | Evidence for D, E1 and E6, before the hospital's own run |
| Removing the test server | Written with this checklist ([LOAD-TESTS.md](../testing/LOAD-TESTS.md), *Removing the test server*). Installing over it would keep its database and its demonstration-data switch | Step E6 |
| The load test program | In no release package | A laptop with the source (B10, E4) |
| A guided installer | Added with this checklist (`7b44bcdd`): `deploy\Invoke-HC360Deployment.ps1` runs the server's steps of phases D and F in order, asks before each, and keeps a record ("The guided installer" below) | Phases D to F, on the server |
| The documents in the package | Added with this checklist (`da78c73a`): the server package carries `docs\`, this checklist among them | Open from the extracted package, offline |

## Site values

| | Nana Hospitals, Theni | From |
|---|---|---|
| Server name | `DESKTOP-RMI9PCM`, the name the server has, kept: it is not renamed (the hospital's decision, 25 November 2026). Check it with `hostname` on the server, and use what it says if it differs. Never rename the server once HC360 is installed | Readiness, section 4 step 3 |
| Staff address | `https://DESKTOP-RMI9PCM:7360/` | DEPLOYMENT.md section 1 |
| Patient portal | `https://DESKTOP-RMI9PCM:7361/portal/`, switched off in wave 1 | Release report, section 5 |
| Executive dashboard outside the hospital | Off until the hospital asks for it. Its address then: ____________ | DEPLOYMENT.md section 6 |
| Facility | Code `NH`, name `Nana Hospitals` | The installer's defaults |
| Staff using HC360 at once | 40; the load test runs 75 | Readiness, section 6 |
| Second copy of the backups | `D:\OneDrive - Nana Hospitals\HC360-Backups`, the folder OneDrive syncs as `hc360backup` (staging folder `D:\HC360-Staging`), brought down by the lab PC, which keeps a vault (`C:\HC360-Vault`): no USB disk (the hospital's answer of 5 December 2026) | Readiness, section 4 step 7; DEPLOYMENT.md section 8 |
| Backups' Microsoft 365 account | ____________ (1 TB of OneDrive; its password with the recovery key's holders) | Readiness, section 3 |
| PostgreSQL | 17, on this machine, port 5432 | `Install-PostgreSQL.ps1` |
| Hospital CA fingerprint | ____________________ (printed at F1) | |
| IT on-call, second contact, HyFib support | ____________ · ____________ · ____________ | Readiness, step 14 |
| Heartbeat monitor | ____________, every 5 minutes | Readiness, step 15 |
| Off-site bucket | ____________ in region ____________ | DEPLOYMENT.md section 8 |
| Go-live decision-maker | ____________ | Release report, section 7 |

## Foundations: what must be in place

Every prerequisite, by kind, with the step that does or checks it. Tick each when it is in place; the step then
records the evidence.

**Hardware**
- [ ] The server machine decided and in place: a dedicated server (8 cores, 32 GB, two mirrored 1 TB NVMe SSDs), or the
  desk PC under readiness section 3's conditions (B1, C2).
- [ ] Windows on an NVMe SSD, and a second disk (`D:`) for the backup folder and OneDrive's folder (C2, C6).
- [ ] No USB disks (the hospital's answer of 5 December 2026): a Microsoft 365 account for the backups with 1 TB of
  OneDrive, the server and the lab PC signed in to it, and a 2 TB disk added to the lab PC before the first year ends
  (B2, C4, H2).
- [ ] A spare PC for the restore drill, and a laptop for the load test with the .NET SDK 11.0.100, the .NET 10 runtime
  and the source (B10).
- [ ] Each workstation's printers installed in Windows: 80 mm receipt and token, Zebra or TSC label and wristband, A4
  and A5 (I2).
- [ ] Before go-live, for the backups: the lab PC updated and activated (H2). For the laboratory's wave: the analysers'
  RS-232 cables, and their COM ports (I6).

**Power**
- [ ] A UPS with its USB data cable on the server, 30 minutes or more at the load measured (B2, C3, C6).
- [ ] The server's switch, and the switches between it and the wards, on a UPS (C5).
- [ ] A small UPS for the lab PC and its analysers, recommended (readiness section 7, *Its power*).

**Network**
- [ ] The server on a cable to a gigabit switch port (Cat5e or Cat6), running at 1 Gbps (C4, C6).
- [ ] A DHCP reservation for the server, and its name kept as it is, `DESKTOP-RMI9PCM` (C4).
- [ ] The network profile Private (C4, C6).
- [ ] Guest and patient WiFi cannot reach the server (C5).
- [ ] mDNS (UDP 5353) crosses the switches, or every workstation gets `-ServerUrl` (C5).
- [ ] No client isolation on a clinical SSID (C5).
- [ ] Every workstation reaches `DESKTOP-RMI9PCM` on port 7360 (G3, I1).
- [ ] Going out from the server: NTP (UDP 123) to NPL and NIC, and HTTPS to the SMS gateway, the heartbeat monitor
  and the off-site bucket (G6, H1). From the server and the lab PC, HTTPS to Microsoft 365, for OneDrive (C4, H2).
- [ ] From the internet: port 7360 never forwarded; 7361 only when the patient portal goes live, in wave 7
  (DEPLOYMENT.md section 1). The executive dashboard outside the hospital needs no port forwarded (section 6).

**Windows on the server**
- [ ] Windows 11 Pro, or Windows Server 2022 or later, activated with the hospital's licence (C4, C6).
- [ ] Every update installed, and no restart pending (C4).
- [ ] The server physically secured, since its disks are not encrypted, and the hospital's signed acceptance (C4, Gate C).
- [ ] Time zone India Standard Time (C4).
- [ ] One remote-access tool, protected; the others removed (C4).
- [ ] Microsoft Edge installed, for the PDFs (C2).
- [ ] PostgreSQL's installer: in the hospital bundle (`prerequisites\`), or winget and the internet on the server
  (C2, D2).
- [ ] On the desk PC: a standard Windows account for the person who works at it (C4).

**The release**
- [ ] The signed release, with `SHA256SUMS.txt` (A4).
- [ ] The checksums received another way, by e-mail or phone (A5).
- [ ] WebView2 on each workstation (Windows 11 has it), or Microsoft's offline installer at hand: the bundle and the
  workstation kit carry it (G3).
- [ ] For later waves, if doctors sign prescriptions with a DSC: the CCA India root certificates (DEPLOYMENT.md
  section 4, step 9).

**People**
- [ ] The go-live decision-maker (B8, J8).
- [ ] The hospital IT officer, and the IT head as the second contact (B5, B8).
- [ ] Two hospital administrators: each gives users and roles access alone, and approves the other's settings and account
  changes (B8, G5).
- [ ] Two holders of the backup recovery key (G4).
- [ ] The pharmacist-in-charge and the stores in-charge for wave 1 (B8, J1, K4).
- [ ] The hospital's security officer, for the ASVS sign-off (B8, J7).
- [ ] HyFib's engineering lead for the release, and HyFib support's phone number for the alerts (A1, B5).

**Outside services and registrations**
- [ ] The DLT registration: the hospital as sender, its header, the `system.alert` template and its id (B3).
- [ ] The SMS gateway account (B4).
- [ ] The heartbeat monitor outside the hospital (B6).
- [ ] The off-site bucket, in India, with Object Lock, in the hospital's own name, and the upload speed measured (B7).
- [ ] The CERT-In point of contact (G6).
- [ ] For later waves: the PCPNDT registration and the MTP approval numbers, WhatsApp's templates approved by Meta,
  the payment gateway and ABDM (DEPLOYMENT.md section 4, steps 7 and 8).

**Decisions, written down**
- [ ] A dedicated server, or the desk PC under conditions (B1).
- [ ] A decision beside each Warn of the preflight (C2).
- [ ] Whether wave 1 posts to Tally (B9, J4).
- [ ] How the stores return stock to suppliers in wave 1 (J3).
- [ ] How the opening stock comes in (J2).
- [ ] The pharmacist's register layout (B9).
- [ ] Where training runs: the test server, or a machine of its own (E5).

**Data for wave 1**
- [ ] The item master: each drug's schedule from its molecule, its manufacturer, each narcotic's generic name (J1).
- [ ] The opening stock, counted by batch, expiry and MRP (J2).
- [ ] Wave 1's staff, each with their roles and own mobile number (G5).
- [ ] The letterhead: legal name, address, registration, GSTIN, PAN and logo, and the doctors' signatures (G8).
- [ ] The downtime kit, printed (J5).

## The guided installer

`deploy\Invoke-HC360Deployment.ps1`, in the server package, runs the server's steps of phases D and F in order, asks
before each one, and keeps a record. It installs nothing itself: `Install-PostgreSQL.ps1` and `Install-HC360Server.ps1`
do, as when they are run by hand. From a hospital bundle, double-click its `HC360-Setup-<version>-win-x64.exe`: it
checks and extracts the server package and starts the guided installer, and passes on any of the guided installer's
arguments given to it from PowerShell. Or, as Administrator, in the extracted package's `deploy` folder:

```powershell
.\Invoke-HC360Deployment.ps1 -Plan
.\Invoke-HC360Deployment.ps1 -ConcurrentUsers 40 -SyncedBackupDir 'D:\OneDrive - Nana Hospitals\HC360-Backups' `
    -BackupStagingDir 'D:\HC360-Staging' -OneDriveAccount "$env:COMPUTERNAME\hc360backup"
```

With no USB disk or NAS, the second copy of the backups is the folder OneDrive syncs, set up at C4 before the guided
installer runs. The three values above are its defaults, so double-clicking `HC360-Setup` uses them too; it passes them
on to `Install-HC360Server.ps1`. `-SecondaryBackupDir`, a USB disk or NAS share, would take their place, and is refused
with any of them.

| Its step | Checklist | What it does, and what stops it |
|---|---|---|
| `release` | A5, D1 | Checks the files beside the package against `SHA256SUMS.txt`, and the bundle's installers against `prerequisites\SHA256SUMS.txt`, and asks you to confirm that their values are the ones HyFib sent another way. For a live server, stops unless the server verifies HC360 Desktop's package as signed with a key it trusts: an unsigned build installs a test server only |
| `preflight` | C2, C6 | Runs the preflight. Stops on a Fail; asks you to confirm that a decision is written beside each Warn. The server keeps this computer's own name: once HC360 is installed, the guided installer stops if the name has changed |
| `postgresql` | D2 to D4 | Installs PostgreSQL unless it is installed, from the bundle's installer without the internet, runs `pg_test_fsync`, and runs the preflight again for wal_sync_method |
| `guard` | E6 | Stops while the HC360 service, its data folder, an `hc360` database or the demonstration-data variable is here. It removes nothing |
| `install` | F1 | Runs `Install-HC360Server.ps1 -CreateDatabase`, and records the hospital CA fingerprint |
| `verify` | F2 | Checks the service, the firewall rules, the .NET runtime and the variable |
| `restart` | F3 | Restarts Windows when you say so: run the script again once it is back |
| `after-restart` | F3 | Checks that HC360 started with Windows, the scheduled tasks' results and the network cards |
| `kit` | G3, I1, I6 | Copies the HC360 Desktop and lab agent packages, and the bundle's WebView2 installer, into `workstation-kit\`, with `INSTALL-WORKSTATIONS.txt`: each kind of workstation's command, the address and the fingerprint filled in |
| `handover` | G to L | Lists the steps done by hand |

`-Mode TestServer` installs the load test's server instead (E1): the same steps up to `install`, which passes
`-NoSecondaryBackup` and then switches demonstration data on and two-step verification off. It does not remove the test
server: that is E6, done by hand, and the live installation's `guard` step stops until it is done.

The record is `deployment-record\` beside the package: `deployment-state.json` (each step's result, when and by whom)
and `evidence\` (the checksum results, the preflight reports, `pg_test_fsync`'s figures, the checks and the CA
fingerprint). It holds no password. Run the script again at any time: it goes on from the first step not done, and runs
again one that did not pass.

What it leaves to this checklist: phases A to C (the release, the purchases, the registrations, preparing Windows) and
G to L (the screens of HC360, the drills with phones, the restore on another PC, the workstations themselves, wave 1's
data and decisions, and the parallel run).

## A. A release that can be installed (HyFib)

- [ ] **A1. Close the findings of the waves going live.** For waves 0 and 1: the *Fix first* column of the release
  report's section 1.2, and the gap review's P0 rows for waves 0 and 1. Each blocker and high is fixed with a test that
  failed before the fix; each medium is fixed, or covered by a written procedure its department in-charge signs.
  *Pass:* the list, each finding with its commit, and CI green on `main`. *Owner:* HyFib's engineering lead.
- [ ] **A2. Make the release signing key (R2)**, once, as SECURITY.md (*Release signing key*) says:
  `.\tools\release\Sign-HC360Release.ps1 -NewKey`, on a HyFib computer with GitHub CLI signed in. The key is shown once,
  copied onto paper (or into the company password manager) and typed back; it then becomes the
  `HC360_RELEASE_SIGNING_KEY` secret, with nothing of it on the computer's disk, the copy is kept offline, and the
  public key is merged into `ReleaseKeys.cs`. *Pass:* `ReleaseKeys.Trusted` holds it on `main`. A workstation updates itself only from
  a version that trusts the key, so every workstation's first HC360 Desktop comes from a signed release.
- [ ] **A3. R6 and R10.** Dependabot's alerts read, each fixed or written down; CodeQL alerts 23 and 24 dismissed.
- [ ] **A4. Set the version, then tag it.** `<Version>` and `<InformationalVersion>` in `Directory.Build.props` become
  `1.0.0-rc.1` (or the version HyFib names), merged to `main`; once CI has passed on that commit, tag it
  `v1.0.0-rc.1`. The release workflow refuses a tag that does not name the version, and a commit CI has not passed.
  *Pass:* its run is green, and the release holds `HC360-Server-…-win-x64.zip`, `HC360-Desktop-…-win-x64.zip` with its
  `.manifest.json` and `.manifest.sig`, `HC360-LabAgent-…-win-x64.zip`, the SBOMs and `SHA256SUMS.txt`.
- [ ] **A5. Send the checksums another way (S1):** the values in `SHA256SUMS.txt`, by e-mail from a known HyFib address
  or read out by phone, to the hospital's IT officer. The programs carry no Authenticode signature: this is how IT knows
  the files are HyFib's.

**Gate A.** A signed release exists. Signed by HyFib's engineering lead: __________ Date: __________

## B. Start today: what takes days or weeks (the hospital)

Each item feeds a later gate, and none waits for the release. The dates in readiness section 4 were set for a release on
23 November: set new ones.

- [ ] **B1. Decide the server machine:** a dedicated server (recommended: 8 cores, 32 GB, two mirrored 1 TB NVMe SSDs),
  or the desk PC under the conditions of readiness section 3, written down because it departs from DEPLOYMENT.md.
  *Owner:* hospital management.
- [ ] **B2. Buy** the UPS with its USB data cable (30 minutes or more at the load measured, and the switches between
  the server and the wards on a UPS too), and, in place of USB disks, the backups' Microsoft 365 licence (an account
  used for nothing else, 1 TB of OneDrive, kept in India) and, before the first year ends, a 2 TB SSD for the lab PC
  ([NANA-THENI-HARDWARE.md](NANA-THENI-HARDWARE.md), section 2, B).
- [ ] **B3. Register on the DLT portal** the hospital as sender, its header, and the text of the `system.alert`
  template; write down the template id. *Owner:* the IT head; HyFib gives the text (readiness, step 12).
- [ ] **B4. Open the SMS gateway account** with the provider the DLT registration was made through (step 13).
- [ ] **B5. Name the three alert contacts:** IT on-call, the second contact, HyFib support (step 14).
- [ ] **B6. Create the heartbeat check** outside the hospital: every 5 minutes, a grace of 5 to 10, alerting IT and
  HyFib support by call or e-mail as well as SMS (step 15).
- [ ] **B7. Open the off-site bucket** in the hospital's own name, in India, with Object Lock, and measure the internet
  line's upload speed (DEPLOYMENT.md section 8, *The off-site copy*; NANA-THENI-HARDWARE.md section 3).
- [ ] **B8. Name the people who sign:** the go-live decision-maker, the pharmacist-in-charge, the stores in-charge, the
  security officer (ASVS), and a second hospital administrator, who approves settings and holds the recovery key.
- [ ] **B9. Answer the open questions:** the pharmacist's register layout (readiness section 6, item 1); the lab PC's
  Windows (item 4); whether wave 1 posts to Tally ([NANA-THENI-ANSWERS-ACCOUNTS.md](NANA-THENI-ANSWERS-ACCOUNTS.md),
  section 5); how the stores return stock to suppliers in wave 1 (release report, section 5); how the opening stock
  comes in (J2).
- [ ] **B10. Find two more machines:** a spare PC for the restore drill (H4), and a laptop for the load test (E4) with
  the .NET SDK 11.0.100, the .NET 10 runtime ([README.md](../../README.md), *Developer quick start*) and the HC360
  source at the release's tag.

## C. Prepare the server machine (no HC360 yet)

Begins once B1 is decided. Nothing in this phase installs anything.

- [ ] **C1. Get the preflight script:** from the release's `deploy` folder once the release exists (D1), or before that
  `Test-HC360ServerNode.ps1` sent by HyFib from the commit it names, with its SHA-256 sent the other way (as at A5).
  *Pass:* `(Get-FileHash .\Test-HC360ServerNode.ps1 -Algorithm SHA256).Hash` is that value. Then
  `Unblock-File .\Test-HC360ServerNode.ps1`, and in the Administrator PowerShell window you work in:
  `Set-ExecutionPolicy -Scope Process -ExecutionPolicy RemoteSigned`.
- [ ] **C2. Preflight, first run** (it changes nothing), as Administrator:
  `.\Test-HC360ServerNode.ps1 -ConcurrentUsers 40`. *Pass:* no Fail, and a written decision beside each Warn (on the
  desk PC, expect *Processor cores* 6 of 8 until the load test). *Keep:* the JSON report, also sent to HyFib
  (readiness, step 1).
- [ ] **C3. Connect the UPS by USB** (step 2).
- [ ] **C4. Prepare Windows** (step 3):
  - keep the machine's name (`hostname` shows it), and write it in Site values: it is not renamed. Once HC360 is
    installed, never rename it: HC360's certificate, the workstation kit and every workstation use the name;
  - Windows Update until nothing is pending;
  - the server physically secured, since its disks are not encrypted (SECURITY.md, *Disk encryption*): in a locked
    room or cabinet; a firmware (UEFI) administrator password, start-up from its own disk only, USB and network
    start-up off, Secure Boot on;
  - Windows activated with the hospital's licence;
  - `Set-TimeZone -Id 'India Standard Time'`;
  - the network cable to a gigabit port of the switch (Cat5e or Cat6), the network profile Private, and a DHCP
    reservation for the MAC address the preflight reported;
  - one remote-access tool, with a strong password and two-step sign-in, and the others removed;
  - on the desk PC: a standard (not administrator) Windows account for the person who works at it;
  - the backups' OneDrive (DEPLOYMENT.md section 8, *Backups in the hospital's OneDrive folder*, steps 1 and 2): a
    standard Windows account `hc360backup`, signed in to OneDrive with the backups' Microsoft 365 account, OneDrive's
    folder on `D:`, `HC360-Backups` in it set to *Always keep on this device*; the screen locked, the account never
    signed out, and signed in again after every restart.
- [ ] **C5. The network around it** (DEPLOYMENT.md section 1, *Network checklist*; readiness section 7): the switch the
  server is on and those to the wards on a UPS; guest WiFi cannot reach the server; mDNS (UDP 5353) crosses the switches
  (an IGMP querier on managed switches), or every workstation gets `-ServerUrl`; no client isolation on a clinical SSID.
- [ ] **C6. Preflight, second run.** *Pass:* no Fail; *Network connection* (1 Gbps),
  *Activation* and *UPS on USB* pass; *Second disk for backup copies* lists the disk of the backup folder and
  OneDrive's folder. *Keep:* the JSON report.

**Gate C.** The machine is fit; the UPS and the backups' OneDrive; its physical security (C4). Signed by the hospital IT
officer: __________ Date: __________ The server's disks are not encrypted (SECURITY.md, *Disk encryption*): whoever
takes the server or its disk can read every patient record on it and the backups made there. The hospital accepts
this risk, with the physical security of C4 in its place. Signed by the hospital administrator: __________
Date: __________

## D. The release files, and PostgreSQL

Needs a package. For the test server, the hospital bundle of a run of HyFib's release workflow, unsigned until the
signing key exists. For the live server (F), the signed release's bundle (DEPLOYMENT.md section 1, *The hospital
bundle*). PostgreSQL is installed from the bundle's installer, without the internet; with only the release's files,
winget installs it, and needs the internet. The guided installer runs D1 to D4 (its steps `release`, `preflight` and
`postgresql`) once D1's package is extracted.

- [ ] **D1. Check, unblock and extract the package** on IT's PC (DEPLOYMENT.md section 1, *The release files*). In the
  download folder:

  ```powershell
  Get-Content .\SHA256SUMS.txt | ForEach-Object {
      $hash, $name = $_ -split '\s+', 2
      if (Test-Path -LiteralPath $name) { [pscustomobject]@{ File = $name; Matches = (Get-FileHash -LiteralPath $name -Algorithm SHA256).Hash -eq $hash } }
  }
  ```

  *Pass:* each file you will use is listed with `Matches` True, and its line in `SHA256SUMS.txt` holds the value sent
  at A5. Then `Unblock-File` each checked zip, extract the server zip, and keep the desktop zip with its
  `.manifest.json` and `.manifest.sig` in the folder the server zip was extracted in. Work as Administrator in its
  `deploy` folder, in a window allowed to run scripts (C1).
  From a hospital bundle, follow its `START-HERE.txt` instead. Check the bundle's zip against the SHA-256 HyFib sent,
  then unblock and extract it, and double-click its `HC360-Setup-<version>-win-x64.exe`, which checks the server zip,
  extracts it inside the bundle and starts the guided installer. Its `release` step then checks `SHA256SUMS.txt` and
  `prerequisites\SHA256SUMS.txt`, as above.
- [ ] **D2. Install PostgreSQL** (DEPLOYMENT.md section 2), and put the password in the hospital's password safe:

  ```powershell
  .\Install-PostgreSQL.ps1 -SuperuserPassword (Read-Host -AsSecureString 'New postgres password')
  ```

- [ ] **D3. Measure how fast the disk commits** (readiness, step 5):
  `& "$env:ProgramFiles\PostgreSQL\17\bin\pg_test_fsync.exe" -s 3 -f "$env:ProgramData\pg_test_fsync.out"`.
  *Keep:* the figures: an SSD manages thousands of flushes a second, a hard disk a few hundred.
- [ ] **D4. Preflight, third run.** *Pass:* *PostgreSQL wal_sync_method* passes (`fsync`).

## E. Prove the machine with a test server (wave 0, no patient data)

Uses the package of D1. The test server never holds patient data, and E6 removes it. The guided installer's
`-Mode TestServer` runs E1. [NANA-THENI-TEST-RELEASE.md](NANA-THENI-TEST-RELEASE.md) works this phase out in full: the
bundle, every part of the load test with the accounts and data it needs, the runs, what to record on the server, and
what the load test does not cover.

- [ ] **E1. Install the test server** (LOAD-TESTS.md, *Running it against a test Server Node*, step 1). Pass
  `-NoSecondaryBackup` rather than setting the machine environment variable, so every test setting stays in the data
  folder E6 deletes:

  ```powershell
  .\Install-HC360Server.ps1 -CreateDatabase -FacilityCode NH -FacilityName 'Nana Hospitals' -NoSecondaryBackup
  ```

  Then set `HealthCare360:SeedDemoData` to `true` and `HealthCare360:Security:EnforceMfa` to `false` in
  `%ProgramData%\HyFib\HealthCare360\config\hc360.settings.json`: inside its `HealthCare360` object, add
  `"SeedDemoData": true`, and `"EnforceMfa": false` in a `Security` object (made if there is none). Open it from the
  same Administrator window (`notepad "$env:ProgramData\HyFib\HealthCare360\config\hc360.settings.json"`), never through
  File Explorer: *Continue* there gives your own account the folder for good, and the next update is refused for it
  (DEPLOYMENT.md section 3, "HC360's folders and File Explorer"). Then
  `Restart-Service HC360Server`. The installer's warning, and event 4101 in the Application log, are expected here:
  write the date on the go-live record, so the entry is not taken for the live server's.
- [ ] **E2. Synthetic patients and load-test accounts**, on the server, in PowerShell as Administrator (LOAD-TESTS.md,
  step 2). The `loadtest` commands sign in to PostgreSQL with your Windows account, and the installer lets `hc360_app`
  in with the service's account alone: on their own they stop at `The HC360 database could not be reached: 28000: SSPI
  authentication failed for user "hc360_app"`. So the first four lines below let your account in for this step, and the
  last three put `pg_ident.conf` back as it was:

  ```powershell
  $pg = "$env:ProgramFiles\PostgreSQL\17"
  Copy-Item "$pg\data\pg_ident.conf" "$pg\data\pg_ident.conf.before-loadtest"
  Add-Content "$pg\data\pg_ident.conf" '', "hc360   `"$env:USERNAME@$env:USERDOMAIN`"   hc360_app"
  & "$pg\bin\pg_ctl.exe" reload -D "$pg\data"

  $server = "$env:ProgramFiles\HyFib\HealthCare360\Server\HyFib.HealthCare360.Server.exe"
  & $server loadtest patients --count 1000000
  $env:HC360_LOADTEST_PASSWORD = Read-Host 'A password for the load test accounts (12 characters or more)'
  & $server loadtest accounts --count 8

  [IO.File]::WriteAllBytes("$pg\data\pg_ident.conf", [IO.File]::ReadAllBytes("$pg\data\pg_ident.conf.before-loadtest"))
  Remove-Item "$pg\data\pg_ident.conf.before-loadtest"
  & "$pg\bin\pg_ctl.exe" reload -D "$pg\data"
  ```

  *Pass:* `loadtest patients` ends with `there are 1,000,000 now`, `loadtest accounts` prints `loadtest01` to
  `loadtest08`, and `Select-String -SimpleMatch "$env:USERNAME@" "$pg\data\pg_ident.conf"` prints nothing. Should the
  window close before the end, run the first line and the last three in a new one. Keep the accounts' password in the
  password safe: E4 needs it. For the peak mix (E4), also make pharmacy accounts with the pharmacist's permissions and
  put medicines in stock (LOAD-TESTS.md, *The hospital's peak*).
- [ ] **E3. Fetch the test server's CA on the laptop, and check it:**

  ```powershell
  curl.exe --insecure -o hc360-hospital-ca.crt https://DESKTOP-RMI9PCM:7360/api/v1/system/ca-certificate
  $ca = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2 (Resolve-Path .\hc360-hospital-ca.crt).Path
  -join ([System.Security.Cryptography.SHA256]::Create().ComputeHash($ca.RawData) | ForEach-Object { $_.ToString('X2') })
  ```

  *Pass:* the last line is the fingerprint the installer printed, read without its spaces. (The file is PEM: its own
  file hash is not the fingerprint.)
- [ ] **E4. Run the load test from the laptop** (LOAD-TESTS.md, step 3). On the desk PC, the desk user's everyday
  programs stay open meanwhile:

  ```powershell
  $env:HC360_LOADTEST_PASSWORD = Read-Host 'The load test accounts password'
  dotnet run --project tools/HyFib.HealthCare360.LoadTest -c Release -- run `
      --server https://DESKTOP-RMI9PCM:7360/ --ca .\hc360-hospital-ca.crt `
      --accounts loadtest01,loadtest02,loadtest03,loadtest04,loadtest05,loadtest06,loadtest07,loadtest08 --test-server `
      --users 75 --ramp 2m --duration 10m --report load-test.md
  ```

  Then the peak mix with the pharmacy accounts (`--pharmacy-accounts`, LOAD-TESTS.md, *The hospital's peak*): it is
  the run that decides PERF-01 on this machine (release report, section 8). *Pass:* exit code 0 for both: PERF-01 met (a
  p95 of 300 ms or less for reads, 600 ms or less for writes) and under 1% of requests failed. *Keep:* `load-test.md`
  and `peak.md`.
- [ ] **E5. Train wave 1's staff here, or elsewhere.** The journeys of J6 need a training server: this one, before E6,
  or a separate machine with its own test installation. Take the separate machine if the item master (J1) must start
  sooner: the live server can then be installed straight after E4.
- [ ] **E6. Remove the test server completely** (LOAD-TESTS.md, *Removing the test server*). *Pass:* its step 4
  prints `False`, nothing, and `0`. A workstation or laptop set up against the test server is set up again after F1:
  the live server has a new CA.

**Gate E.** Fast enough: PERF-01 met on this machine (release report, section 7). Signed by the hospital IT officer and
HyFib: __________ Date: __________

## F. Install the live server

Needs gates A, C and E, and the signed release, checked and extracted as at D1 (again, if E used another package).
The guided installer runs F1 to F3, then makes the workstation kit for G3 and I1.

- [ ] **F1. Install** (DEPLOYMENT.md section 3; readiness, step 7). It asks for the postgres password:

  ```powershell
  .\Install-HC360Server.ps1 -CreateDatabase -FacilityCode NH -FacilityName 'Nana Hospitals' `
      -SyncedBackupDir 'D:\OneDrive - Nana Hospitals\HC360-Backups' -BackupStagingDir 'D:\HC360-Staging' `
      -OneDriveAccount "$env:COMPUTERNAME\hc360backup"
  ```

  The OneDrive folder is the one C4 made; the staging folder must be on its disk. The installer gives HC360's service
  account Modify on both folders, and `hc360backup` Modify on the staging folder (DEPLOYMENT.md section 8, *Backups in
  the hospital's OneDrive folder*, step 3).
  *Keep:* the **hospital CA fingerprint** it prints, on the go-live record and in every workstation's installation. The
  **first administrator password** goes to the password safe, never on the record.
- [ ] **F2. Check what it set up**, in the same window:

  ```powershell
  Get-Service HC360Server | Format-List Status, StartType
  Get-NetFirewallRule -Group 'HyFib HealthCare360' | Format-Table DisplayName, Enabled, Profile
  (Get-Item "$env:ProgramFiles\HyFib\HealthCare360\Server\Microsoft.AspNetCore.dll").VersionInfo.ProductVersion
  [Environment]::GetEnvironmentVariable('HC360_HealthCare360__SeedDemoData', 'Machine')
  ```

  *Pass:* the service Running and Automatic (`AutomaticDelayedStart` in PowerShell 7); three rules (staff app, patient
  portal, mDNS), enabled, for Private and Domain networks only; the runtime 10.0.15 or later; nothing for the variable.
- [ ] **F3. Restart the server once**, then check the scheduled tasks and the network cards:

  ```powershell
  Get-ScheduledTask -TaskPath '\HyFib\' | Get-ScheduledTaskInfo | Format-Table TaskName, LastRunTime, LastTaskResult
  Get-NetAdapterPowerManagement | Format-Table Name, AllowComputerToTurnOffDevice
  ```

  *Pass:* HC360 started with Windows; *HC360 database watchdog* and *HC360 certificate probe* each show result 0: the
  certificate devices are served is good; every card shows `Disabled` (DEPLOYMENT.md section 3).

## G. First sign-in, the first workstation, and the security set-up

DEPLOYMENT.md section 4. Keep the second hospital administrator at hand: many settings wait for a second administrator's
approval.

- [ ] **G1. Sign in for the first time** on the server, at `https://localhost:7360/` (the browser warns once: the
  hospital CA is private), as `admin`; choose a new password and set up two-step verification. *Pass:* in PowerShell as
  Administrator, `Test-Path "$env:ProgramData\HyFib\HealthCare360\initial-admin-password.txt"` prints `False` (if not,
  delete the file there with `Remove-Item`, not in File Explorer).
- [ ] **G2. Make the first enrolment code:** Administration › Devices › Enrol a device, for IT's workstation. Until one
  workstation is enrolled, a browser can open nothing else of Administration (SRS SEC-08).
- [ ] **G3. Install HC360 Desktop on IT's workstation**, from the signed release's desktop zip, checked and unblocked as
  at D1 and extracted to a folder of its own. As Administrator, in that folder (DEPLOYMENT.md section 5):

  ```powershell
  Test-NetConnection DESKTOP-RMI9PCM -Port 7360
  (Get-ItemProperty 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}' -ErrorAction SilentlyContinue).pv
  .\Install-HC360Desktop.ps1 -ServerUrl https://DESKTOP-RMI9PCM:7360/ -CaFingerprint '<fingerprint from F1>' -DesktopShortcut
  ```

  *Pass:* `TcpTestSucceeded : True`; the second line prints a WebView2 version (if it prints nothing, the installer
  installs WebView2 offline: from the workstation kit's `prerequisites\` when the zip was extracted inside the kit, or
  from Microsoft's `MicrosoftEdgeWebView2RuntimeInstallerX64.exe` copied into the folder); HC360 Desktop opens, takes the
  code and names the computer, and `admin` signs in there. Do the rest of G in HC360 Desktop.
- [ ] **G4. Make the backup recovery key, with two holders** (DEPLOYMENT.md section 3, *A new backup recovery key*):
  Administration › Backups › Recovery key › Make a new key; write it down, type it back, and keep the copy in the
  hospital safe. The second holder keeps a copy outside the building and types it in under *I hold this key*. Both put
  the quarterly check in their calendars.
- [ ] **G5. Create the accounts** (section 4, step 6; release report, section 5): the hospital administrators first, at
  least two, so that each can approve what the other may not do alone; then only wave 1's people, the pharmacy and stores staff, each with their own mobile
  number and only the roles of their job.
- [ ] **G6. Set the alerts, the clock and the contacts** (section 4, steps 5 and 7, and *Alerts that reach someone*):
  - Administration › Settings: the SMS gateway's key; `alerts.oncallPhone`, `alerts.escalationPhone` and
    `alerts.supportPhone` (B5); `alerts.heartbeatUrl.secret` (B6), with the firewall letting the server reach the
    monitor's host. On the `system.alert` message template, the DLT template id (B3).
  - Privacy › Settings › CERT-In point of contact.
  - On the server, with NTP (UDP 123) allowed to these servers:

    ```powershell
    w32tm /config /manualpeerlist:"time.nplindia.org samay1.nic.in" /syncfromflags:manual /update
    w32tm /resync
    ```

- [ ] **G7. Set wave 1's switches** (release report, section 5): Hospital setup › Features, the **patient portal** and
  **video consultations** off (ABDM is off already). Leave WhatsApp, payments and Tally unset unless wave 1 uses them.
- [ ] **G8. Set the letterhead** (section 4, step 8): Hospital setup › Facilities and letterhead (legal name, address,
  registration, GSTIN, logo), and Print templates for pre-printed stationery. Leave `portal.baseUrl` unset while the
  portal is off: documents then print their verification code without a QR code.
- [ ] **G9. Prove the second copy of the backups** (readiness, step 7): select Administration › Backups › **Back up
  now**. *Pass:* the copy column says Yes, and the *OneDrive folder and lab PC* section names the backup's manifest. In
  OneDrive on the web, signed in with the backups' account, `HC360-Backups\db` holds the backup within the hour (longer
  for the first, which brings every document), and holds no `.key`, `.pfx` or settings file. System health shows
  `backup.synced_no_evidence` until the lab PC's witness reports (H2): the folder is on the server's own disk, so HC360
  does not count it as a copy until something off the server has seen it.
- [ ] **G10. Prove the cable alarm** (section 4, step 10): pull the server's network cable for a minute. *Pass:* System
  health shows *Cable disconnected*, then that it is back, and within a few minutes IT's phone gets one SMS that it is
  connected again, saying when it was lost and when it was back. The SMS of the loss could not leave over the pulled
  cable: Administration › Notifications shows it withdrawn.
- [ ] **G11. Drill the alerts and the heartbeat** (readiness, step 16): start an alert drill (System health › Alert
  drills) and leave it unacknowledged until the second contact's SMS arrives, then acknowledge it; stop `HC360Server`
  for longer than the monitor's period and grace, then start it. *Pass:* the drill's SMS reached IT within 5 minutes and
  the second contact after `alerts.escalateMinutes` (15); the monitor's alarm reached IT and HyFib support. *Keep:* the
  times. Without the DLT approval (B3), the go-live record says "alert SMS not working yet", and the drill is run again
  on the day it comes.
- [ ] **G12. Read System health.** *Pass:* nothing red but `backup.synced_no_evidence` (until H2); the cable at 1 Gbps;
  each integration set up in G6; the expiry of the hospital CA and of the server certificate. *Keep:* a screenshot.

**Gate G.** Alerts reach a person (release report, section 7). Signed by the hospital IT head: __________
Date: __________

## H. The backups, restored on other hardware

Needs the off-site bucket (B7), the lab PC and the spare PC (B10).

- [ ] **H1. Send the backups off site** (DEPLOYMENT.md section 8, *The off-site copy*): the bucket with Object Lock in
  compliance mode for 35 days, an access key that may upload and not delete, and Administration › Backups › Off-site
  copy, approved by the second administrator. Then **Back up now**. *Pass:* within 15 minutes its *Off site* column
  says Yes, and the bucket shows the backup locked for 35 days.
- [ ] **H2. Set up the lab PC's part in the backups, now**, before go-live; its analysers wait for the laboratory's
  wave (I6). DEPLOYMENT.md section 8, *Backups in the hospital's OneDrive folder*, *On the lab PC*; readiness section 7,
  *Its part in the backups*. On the lab PC:
  - Windows with the November 2026 security update, and activated (readiness section 7, *Its Windows*): it holds the
    backups, encrypted, of every patient record;
  - OneDrive signed in with the backups' account, and its Windows user kept signed in: the screen locked, never signed
    out, and signed in again after every restart or power cut;
  - Files On-Demand off for `HC360-Backups`, and Settings › System › Storage › Storage Sense › *Locally available
    cloud content* set to **Never**;
  - signed in as that user, the Recycle Bin's properties for the OneDrive folder's drive set to **Don't move files to
    the Recycle Bin. Remove files immediately when deleted.**;
  - in OneDrive › Settings › Account › Choose folders, only `HC360-Backups\db`, until the 2 TB disk (B2);
  - a code for a **Lab analyser agent** (Administration › Devices), and in the extracted lab agent package, once
    OneDrive has brought the folder:

    ```powershell
    .\Install-HC360LabAgent.ps1 -ServerUrl https://DESKTOP-RMI9PCM:7360/ -CaFingerprint '<fingerprint>' `
        -EnrolmentCode '<code>' -AgentName 'Lab PC'
    .\Install-HC360LabAgent.ps1 -BackupSyncedFolder 'C:\Users\<user>\OneDrive - Nana Hospitals\HC360-Backups' `
        -BackupVaultDir 'C:\HC360-Vault' -BackupVaultQuotaGb 40 -BackupDatabaseOnly
    ```

  *Pass:* within the hour, Administration › Backups › *OneDrive folder and lab PC* shows the lab PC's report, with the
  newest backup checked whole and kept in its vault, and System health no longer shows `backup.synced_no_evidence`.
  *Keep:* a screenshot of the report. Before the first year ends: the 2 TB disk, the whole folder synced, and the
  installer again without `-BackupDatabaseOnly`, with `-BackupVaultQuotaGb 900`.
- [ ] **H3. Count the rows to compare with**, on the server, right after the first night's backup (01:30):
  `.\Invoke-HC360RestoreDrill.ps1 -ExportReference -ReportPath D:\drill-reference.json`. Copy the file to the spare PC,
  as `D:\drill-reference.json`: it holds each table's row count, and no patient data.
- [ ] **H4. Run the restore drill on the spare PC, three times**, with that night's backup: from the bucket, from a copy
  of the OneDrive folder, and from the lab PC's vault (DEPLOYMENT.md section 8, *Restoring from the off-site copy* and
  *Restoring from the OneDrive folder or the lab PC's vault*). Set up the spare PC as section 8, *Restore drill every
  quarter* says, installed with `-NoSecondaryBackup`: never with `-SyncedBackupDir`, or it writes its own backups into
  the hospital's folder. Each copy goes in a folder of its own, on a drive of the spare PC with the room (say `D:`):
  - **The bucket's:** the backup and its generation of documents, downloaded with the hospital's own login into
    `D:\Restore`.
  - **The OneDrive folder's:** OneDrive on the spare PC signed in with the backups' account, `HC360-Backups` set to
    **Always keep on this device** and synced, then copied whole, `db` and `files` side by side:
    `robocopy '<its OneDrive folder>\HC360-Backups' D:\HC360-Restore /E`. Then unlink OneDrive there (OneDrive ›
    Settings › Account › Unlink this PC), which leaves the files in OneDrive as they are.
  - **The vault's:** on the lab PC, as an administrator,
    `& 'C:\Program Files\HyFib\HC360 Lab Agent\HC360LabAgent.exe' vault-restore --to C:\HC360-Restore`, each file
    checked as it is written; copy that folder to the spare PC as `D:\HC360-Vault-Restore`, and delete it from the lab
    PC. Until the lab PC's 2 TB disk, the vault holds `db` only: copy the documents beside it,
    `robocopy D:\HC360-Restore\files D:\HC360-Vault-Restore\files /E`.

  ```powershell
  .\Invoke-HC360RestoreDrill.ps1 -BackupFile 'D:\Restore\hc360-<date>-scheduled.hc360bak' -ReferenceFile D:\drill-reference.json
  .\Invoke-HC360RestoreDrill.ps1 -BackupFile 'D:\HC360-Restore\db\hc360-<date>-scheduled.hc360bak' -ReferenceFile D:\drill-reference.json
  .\Invoke-HC360RestoreDrill.ps1 -BackupFile 'D:\HC360-Vault-Restore\db\hc360-<date>-scheduled.hc360bak' -ReferenceFile D:\drill-reference.json
  ```

  *Pass:* each says PASSED: the two copies in a `db` folder as their manifest lists them, every document in place and
  as it was saved, and no table missing or with more rows than the server had. *Keep:* the three reports
  (`drills\restore-drill-<time>.json` and `.txt` in the spare PC's data folder) and how long each restore took. Then
  delete the three folders, and remove HC360 from the spare PC as LOAD-TESTS.md, *Removing the test server*, says: the
  restored copy holds the hospital's keys.
- [ ] **H5. Read System health.** *Pass:* none of `backup.offsite_stale`, `backup.recovery_key_custodians`,
  `backup.synced_no_evidence`, `backup.cloud_unconfirmed` and `backup.lab_copy_stale`.

**Gate H.** The data survives a lost disk (release report, section 7). Signed by the hospital IT officer: __________
Date: __________

## I. The workstations and the devices

Wave 1's machines now (the pharmacy, the stores, administration), the others in their own waves. HC360 Desktop comes
only from the signed release (A2).

- [ ] **I1. Each wave 1 workstation:** an enrolment code from Administration › Devices (after the first workstation,
  each waits for a second administrator's approval), then the three lines of G3 on it. *Pass:* `TcpTestSucceeded : True`
  and the connection pill shows *Network: Cable · 1 Gbps* (100 Mbps is enough for a workstation). *Keep:* each
  computer's name, with its `Test-NetConnection` result.
- [ ] **I2. Its printers** (DEPLOYMENT.md section 6): in HC360 Desktop, user menu › Printers on this computer, a printer
  for each kind of print and a test print of each. To stop users changing them, a `printers` entry in `policy.json`.
  At the vCloud terminals (section 6, *Terminals*), the same at each terminal, on Printers on this terminal: its own
  name there, different at every terminal, and the printers beside it (or a `terminals` entry in `policy.json`).
  *Pass:* each terminal's test prints come out beside it.
- [ ] **I3. Leave Windows Hello off** (`ui.biometricUnlock`) wherever staff share a Windows login (section 5).
- [ ] **I4. Run the certificate probe from IT's machine every day**, so that a server that is off, or serves the wrong
  certificate, is noticed from outside it ([CA-ROLLOVER.md](CA-ROLLOVER.md), *The certificate probe*).
- [ ] **I5. Later waves, the same way:** a queue TV or kiosk with `-Kiosk -StartPath '/display/queue' -StartWithWindows`
  (wave 2); a tablet with the hospital CA installed as a trusted root and the staff address bookmarked (section 5,
  *Tablets and browsers*).
- [ ] **I6. The lab PC and its analysers, in the laboratory's wave (4)** (section 6, *Lab analysers*;
  [NANA-THENI-ANSWERS-LAB.md](NANA-THENI-ANSWERS-LAB.md), *The analysers and the lab PC*; readiness section 7):
  - Windows with the November 2026 security update, and activated (readiness section 7, *Its Windows*), as at H2;
  - HC360 Desktop as at I1. The lab agent is installed and enrolled since H2, for the backups: the same agent relays
    the analysers, so it is not installed again;
  - Lab setup › Analysers: the Yumizen H500 (`YumizenH500`, 38400 baud) and C150 (`YumizenC150`, 9600 baud), both 8
    data bits, no parity, 1 stop bit, no handshake, each on the COM port Device Manager shows, checked against the
    analyser's own settings.

  *Pass:* `powercfg /requests` lists the agent under SYSTEM; with the PC's mains switched off and on, the agent is
  online in Lab setup › Analysers within a minute, with nobody signed in; one sample from each analyser reaches the
  worklist.

**Gate I.** Every wave 1 workstation reaches the server and prints. Signed by the hospital IT officer: __________
Date: __________

## J. Wave 1 ready (pharmacy and stores), and go or no-go

- [ ] **J1. Build the item master** (readiness section 2 and step 9; release report, section 5): each drug's schedule
  set from its molecule against the H1 list, not from the current software's class (it puts tramadol in H); its
  manufacturer; and each narcotic's generic name as Form 3H names it. *Pass:* the pharmacist-in-charge reviews the H1
  and X list.
- [ ] **J2. Decide how the opening stock comes in. Open.** HC360 has no opening-stock screen and no import. A stock
  count or an adjustment changes batches HC360 already holds; only a goods receipt brings in a batch HC360 has never
  held, and a goods receipt posted into stock becomes a purchase in the Tally day book. The rollout plan expects
  "opening stock from a physical count, by batch" ([MODULE-ROLLOUT-PLAN.md](MODULE-ROLLOUT-PLAN.md), section 5).
  *Owner:* HyFib with the pharmacist-in-charge and the accountant. *Pass:* the way chosen, written down, and the count
  entered by batch, expiry and MRP on the eve of go-live.
- [ ] **J3. Decide how the stores return stock to suppliers in wave 1**, and write it down (release report, section 5).
- [ ] **J4. Tally, if wave 1 posts to it:** the accountant's steps 1 to 7 (NANA-THENI-ANSWERS-ACCOUNTS.md, section 3),
  the last of them one day posted and checked.
- [ ] **J5. Put out the downtime kit:** the pre-downtime pack printed and current, the downtime numbers, and the paper
  forms at each counter ([downtime.md](../modules/downtime.md)).
- [ ] **J6. Have the journeys accepted:** wave 1's staff ran a day's work on a training server (E5), with a downtime
  drill, and each department's in-charge signed it.
- [ ] **J7. Have the ASVS L2 checklist signed** by the hospital's security officer (SEC-06;
  [ASVS-L2.md](../security/ASVS-L2.md)).
- [ ] **J8. Go or no-go:** every row of the release report's section 7 signed, and every gate of this list.

**Go.** Signed by the hospital's named decision-maker: __________ Date: __________

## K. Go-live and the parallel run

- [ ] **K1. The morning of go-live:** System health with nothing red; last night's backup in the OneDrive folder, whole
  on the lab PC (its report in Administration › Backups) and off site; the on-call phone at hand; the downtime kit at
  the counters; HyFib support reachable.
- [ ] **K2. Run in parallel for three working days**, one of them with ward issues: every bill in both systems. Each
  day, HC360's H and H1 registers (CSV) beside the current software's printouts, matched by bill, drug and batch, the
  total quantities compared, and the reason for each difference written down (readiness section 2, *How to know HC360's
  registers are right*).
- [ ] **K3. The way back, if it is needed** (release report, section 6): the current software alone again, and the day's
  HC360 register entries printed and entered there by hand. Decided by the decision-maker who signed the go.
- [ ] **K4. The pharmacist-in-charge signs** that HC360's registers replace the printouts, which are shown to the Drugs
  Inspector at the next inspection.

## L. The first month, and every quarter

- [ ] **Every day:** System health; the Backups screen (second copy Yes, off site Yes, and the lab PC's report holding
  last night's backup whole); each critical alert acknowledged.
- [ ] **Every week:** on the server and the lab PC, the OneDrive icon in the notification area: signed in, syncing, not
  paused and not full; both Windows users still signed in, the screens locked.
- [ ] **Every month:** in OneDrive on the web, signed in with the backups' account, empty the recycle bin: its first
  stage counts against the OneDrive's 1 TB (DEPLOYMENT.md section 8, *Sizes, the recycle bin and version history*).
  Compare the storage it shows as used with the sizes there.
- [ ] **After the first month:** `.\Measure-HC360BackupSizing.ps1 -MeasureDump`, and its figures in place of the
  assumed ones in readiness section 3.
- [ ] **Every quarter:** the restore drill (H3, H4) from the bucket, and from a copy of the OneDrive folder and from
  the lab PC's vault in turn; an alert drill (G11); and both holders type in the recovery key again.
- [ ] **Before the first year ends:** the lab PC's 2 TB disk, the whole folder synced, and its installer run again
  with `-BackupVaultQuotaGb 900` and without `-BackupDatabaseOnly` (H2).
- [ ] **Before each upgrade:** rehearsed on a restored copy, and never on the day a department goes live
  (MODULE-ROLLOUT-PLAN.md, section 4; DEPLOYMENT.md section 7).

## The evidence, and what vouches for it

None of these rests on HyFib's word, or on this list's:

| Evidence | Step | Vouched for by |
|---|---|---|
| The checksums compared, two ways | A5, C1, D1 | IT's own `Get-FileHash`, against values sent by a second channel |
| Three preflight reports | C2, C6, D4 | Windows, read by the preflight |
| `pg_test_fsync` figures | D3 | PostgreSQL's own tool |
| `load-test.md`, `peak.md` | E4 | The load test's exit code against SRS PERF-01 |
| The removal check | E6, H4 | PostgreSQL's catalogue and Windows |
| The installation checks | F2, F3 | Windows' services, scheduled tasks, firewall and network cards |
| The guided installer's record (`deployment-state.json`, `evidence\`) | D1 to F3 | What the scripts and Windows returned on the machine, with who ran each step and when |
| The *Install test* workflow's run | D, E1, E6 | A new Windows machine that installed HC360 from the bundle alone, with the guided installer's record kept as the run's artifact |
| The drill's times and the monitor's alarm | G11 | IT's phone, and a monitor outside the hospital |
| The lab PC's report of the night's backup | H2 | The lab PC, which read every file of it from OneDrive against the manifest |
| Three restore drill reports, with their times | H4 | A restore on other hardware, from each copy |
| Each workstation's `Test-NetConnection` | I1 | Windows, on that workstation |
| The ASVS L2 sign-off | J7 | The hospital's security officer |
| The register reconciliation | K2, K4 | The pharmacist-in-charge, then the Drugs Inspector |

Left to their own documents, for later: upgrades (DEPLOYMENT.md section 7), a warm standby (section 9), several servers
(section 10), PACS, card terminals, BI and the executive dashboard outside the hospital (section 6), and the waves
after the first (MODULE-ROLLOUT-PLAN.md).
