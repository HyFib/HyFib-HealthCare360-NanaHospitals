# The training portal on a computer of HyFib's own

The staff training portal ([../README.md](../README.md)) is a Cloudflare Worker with a D1 database and an R2 bucket of
videos. This folder runs **the same Worker under Node.js** instead, on one computer that stays on, with:

- the database as one SQLite file (`training.sqlite`), migrated on start;
- the videos as a folder: the unzipped video package, as it is;
- **https://hc360.hyfib.com/training** reaching it through a **Cloudflare Tunnel**: the demo's Worker sends `/training`
  and `/training/*` to the tunnel (`../proxy.mjs`), and everything else on hc360.hyfib.com stays as it is.

```
staff browser ──▶ hc360.hyfib.com (Cloudflare) ──/training──▶ training-origin.hyfib.com (Tunnel) ──▶ this computer
                     the demo's Worker                                cloudflared ─────▶ 127.0.0.1:8790 (server.mjs)
```

Nothing listens on the internet on this computer: `cloudflared` connects out to Cloudflare, and the portal answers on
127.0.0.1 only. The portal is offline while the computer is (staff then see a short "offline" page). Use a computer that
stays on, with a wired connection; the videos are about 1.5 GB and each person streams their own.

## What you need

- **Node.js 22.16 or newer** (it has SQLite built in; the portal needs `statement.columns()`, new in 22.16, and refuses
  to start on an older one): <https://nodejs.org> (LTS). On Windows, installed for all users in Program Files, as its
  installer does: `setup-windows.ps1` does not use one in a person's own folders (nvm, fnm, scoop), nor nvm's link at
  `C:\Program Files\nodejs`, as anyone who can change it could run code as the start-up tasks.
- **cloudflared**:
  <https://developers.cloudflare.com/cloudflare-one/connections/connect-networks/downloads/> (Windows: the `.msi`, which
  installs it in Program Files; the same rule).
- A **Cloudflare login** that can manage the **hyfib.com** zone (only in the browser, in step 4; no token is stored here).
- This repository (`git clone`, or **Code › Download ZIP** of `main`), and the **video package** (the six zip parts).

Windows PowerShell commands are shown; on Linux or macOS use the same commands with `export NAME=value` for `$env:NAME =
"value"` and `/` paths.

## On Windows: setup-windows.ps1

On a Windows computer, one script does every step below but step 5 (a run of the Demo site workflow). In an
**administrator** PowerShell, from the repository's folder:

```powershell
powershell -ExecutionPolicy Bypass -File src\web\training\node\setup-windows.ps1 -ZipFolder C:\hc360-zips -Roster C:\hc360-accounts\staff.csv -InstallPrerequisites
```

with `-ZipFolder` the folder holding the six zip parts of the video package, and `-Roster` HR's staff list (put a path
with spaces in quotes). An administrator window does not see the drives mapped in your normal session (a network drive,
for one): copy the zips to a folder on `C:` first. It:

1. checks Node.js and cloudflared (with `-InstallPrerequisites` it installs them with winget);
2. sets up the tunnel: a browser opens for the Cloudflare login (choose **hyfib.com**), then it creates the tunnel
   `hc360-training`, points `training-origin.hyfib.com` at it and writes its `config.yml`;
3. makes the accounts from the staff list into `C:\hc360-accounts\credentials.csv` (once: HR adds later staff in the
   portal);
4. copies the portal to `C:\hc360-training\app`, so that the running portal does not change when the repository's
   folder does;
5. unzips the video package while the portal still runs (a damaged part changes nothing), puts it in place of the
   videos unzipped before in `C:\hc360-training\videos`, checks that every module's video is there, then makes
   `C:\hc360-training\Videos by department`: a folder per department with its videos in the order to watch them,
   captions beside them (see "1. The videos");
6. brings the database, `C:\hc360-training\database\training.sqlite`, up to date and puts the accounts in;
7. registers scheduled tasks (Task Scheduler, folder **HyFib\Training**) that run from Windows' start-up, whether or not
   anyone signs in, and start each again 10 seconds after it stops: the portal as **LOCAL SERVICE** and the tunnel as
   SYSTEM; a backup of the database every night at 02:30 (the newest 30 kept) as **NETWORK SERVICE**; and keeps the
   computer from sleeping on mains power. The portal answers the internet, so it runs with an identity of its own (its
   task SID) and no privileges, and may change only the database and its logs, and read only its copy and the videos:
   it cannot read the tunnel's credentials or the accounts' files. That makes a fault in the portal much less useful
   to whoever finds one than SYSTEM was, but not harmless: the process is still LOCAL SERVICE, in the groups Users and
   Authenticated Users, and such a process can get the account's usual privileges back by registering a task of its
   own, then SYSTEM with a known "potato" attack. A standard user account of its own would close that; it is not done
   here. A later run never sets the rules of a folder the portal may change again, and stops if it finds a link there;
8. checks the portal on this computer, then through the tunnel at `https://training-origin.hyfib.com/training`.

`C:\hc360-training` and `C:\hc360-accounts` are made private to SYSTEM, the Administrators and you. The logs are in
`C:\hc360-training\logs` (the portal's in `logs\portal`, the backup's in `logs\backup`). A database the script set up
before, at `C:\hc360-training\training.sqlite`, is moved into `database` by its next run. Then do step 5 below (the Demo site run), once.

Run the script again at any time, without `-ZipFolder` and `-Roster`: after a `git pull` it copies the new version,
backs up the database, applies the new migrations and starts the portal again. A later run changes nothing at
Cloudflare, so it needs neither the Cloudflare login nor the network for the tunnel; `-OverwriteDns` sets the tunnel up
there again (and may replace the DNS record of `training-origin.hyfib.com`). With `-Remove` it stops the portal and the
tunnel and removes the tasks (the data, the accounts' files and the tunnel stay). `-SkipTunnel` sets up the portal
alone, to try it on this computer first, and leaves a tunnel set up before as it is.
`Get-Help src\web\training\node\setup-windows.ps1 -Full` lists every option. CI runs it on a Windows runner, in Windows
PowerShell 5.1 and PowerShell 7 (`tests/deploy/Test-TrainingPortalSetup.ps1`).

The steps below are what it does, for Linux or macOS, or to do them by hand.

## 1. The videos

Unzip all six parts of the video package into one folder, for example `C:\hc360-training\videos`. The folder then holds
`HC360-Training-Videos\0 Before go-live\…\<id>.mp4` and so on: leave it as it is. The portal finds each video in the
folder or up to two folders down.

A folder per department, with the videos the portal gives that department in the order to watch them (the optional
ones in `Optional`), each with its captions, and a `README.txt`:

```powershell
node src/web/training/scripts/department-folders.mjs C:\hc360-training\videos "C:\hc360-training\Videos by department"
```

The files are hard links to the unzipped videos, so the folders take no more disk space (as copies, every department's
videos would take 13.4 GB); a department's folder copied to a USB stick or a share is a folder of ordinary files.
Watching them there counts for nothing: the quizzes and each person's progress are in the portal.

## 2. Start the portal

From the repository's folder:

```powershell
$env:HC360_TRAINING_DATA = "C:\hc360-training"
$env:HC360_TRAINING_VIDEOS = "C:\hc360-training\videos\HC360-Training-Videos"
node src/web/training/node/server.mjs
```

It creates `C:\hc360-training\training.sqlite`, applies the migrations and says
`Training portal for https://hc360.hyfib.com/training on http://127.0.0.1:8790`. Leave it running (step 6 makes it start
by itself).

| Setting                 | Default                   | What it is                                                              |
| ----------------------- | ------------------------- | ----------------------------------------------------------------------- |
| `HC360_TRAINING_DATA`   | `~/hc360-training`        | Folder for `training.sqlite`                                            |
| `HC360_TRAINING_VIDEOS` | `<data>/videos`           | Folder of the videos (or the unzipped package)                          |
| `HC360_TRAINING_ORIGIN` | `https://hc360.hyfib.com` | The address staff use; the portal checks forms and builds links with it |
| `HC360_TRAINING_PORT`   | `8790`                    | Port on 127.0.0.1                                                       |

## 3. The first accounts

With HR's staff list as a CSV file (columns `name,department`; see "One-time setup", step 7, in ../README.md), on this
computer, with the folder for the accounts **outside** the repository:

```powershell
node src/web/training/scripts/roster.mjs staff.csv C:\hc360-accounts
node src/web/training/node/server.mjs --apply C:\hc360-accounts\users.sql
```

(with the same `HC360_TRAINING_DATA` as in step 2). `C:\hc360-accounts\credentials.csv` holds each person's user name
and temporary password, and the training administrator's (`training.admin`): give them to HR and keep the file safe.
Staff who join later are added by HR in the portal.

## 4. The tunnel

Once, in a terminal on this computer:

```powershell
cloudflared tunnel login
cloudflared tunnel create hc360-training
cloudflared tunnel route dns hc360-training training-origin.hyfib.com
```

`login` opens the browser: choose **hyfib.com**. `create` prints the tunnel's id and writes its credentials file
(`C:\Users\<you>\.cloudflared\<id>.json`). `route dns` makes `training-origin.hyfib.com` point at the tunnel.

Then write `C:\Users\<you>\.cloudflared\config.yml` (on Linux or macOS `~/.cloudflared/config.yml`):

```yaml
tunnel: hc360-training
credentials-file: C:\Users\<you>\.cloudflared\<id>.json
ingress:
  - hostname: training-origin.hyfib.com
    path: ^/training(/.*)?$
    service: http://127.0.0.1:8790
  - service: http_status:404
```

and start it: `cloudflared tunnel run hc360-training`. To have Windows start it by itself, run
`cloudflared service install` in an administrator PowerShell (it uses the same `config.yml`; copy it and the credentials
file to `C:\Windows\System32\config\systemprofile\.cloudflared\` if the service does not find them).

## 5. Send hc360.hyfib.com/training to it

**Actions › Demo site › Run workflow** in GitHub. It deploys the demo with the proxy that sends `/training` to
`https://training-origin.hyfib.com`, the tunnel of step 4, then checks that https://hc360.hyfib.com/training answers 200
and `/training/api/me` 401, through the tunnel: so steps 2 and 4 must be running when it does. It also runs by itself
when the demo or the portal changes on `main`. A tunnel at another address (in the hyfib.com zone, so that the portal
sees each person's own address: `deploy-config.mjs` refuses another) goes in the repository variable
`TRAINING_ORIGIN` (Settings › Secrets and variables › Actions › Variables, as a repository variable); `none` there
deploys the demo without `/training`. Leave `TRAINING_D1_ID` unset.

Open https://hc360.hyfib.com/training and sign in as `training.admin`.

## 6. Keep it running

- **Windows:** `setup-windows.ps1` does it (above). By hand: in Task Scheduler, a task **At startup**, **Run whether user
  is logged on or not**, that runs `node` with the arguments `src\web\training\node\server.mjs`, **Start in** the
  repository's folder, and the two environment settings of step 2 set as system environment variables (System
  Properties › Environment Variables). Also set the computer never to sleep.
- **Linux:** a systemd unit:

  ```ini
  [Unit]
  Description=HC360 training portal
  After=network-online.target

  [Service]
  WorkingDirectory=/opt/hc360
  Environment=HC360_TRAINING_DATA=/var/lib/hc360-training
  Environment=HC360_TRAINING_VIDEOS=/var/lib/hc360-training/videos
  ExecStart=/usr/bin/node src/web/training/node/server.mjs
  Restart=always
  User=hc360

  [Install]
  WantedBy=multi-user.target
  ```

## 7. Back up the database

Each person's progress and quiz attempts are in `training.sqlite` only. Copy it every day, while the portal runs:

```powershell
node src/web/training/node/server.mjs --backup "D:\backups\training-$(Get-Date -Format yyyy-MM-dd).sqlite"
```

and keep the copies off this computer (`setup-windows.ps1` does it every night, into `C:\hc360-training\backups` or
`-BackupDir`: a share there must let the computer's own account write, as NETWORK SERVICE reaches it as the computer).
To restore, stop the portal and put a copy back as `training.sqlite` (with `setup-windows.ps1`,
`C:\hc360-training\database\training.sqlite`), then run the script again.

## Updating

`git pull` (or download `main` again) and restart the portal; new migrations are applied on start
(`node src/web/training/node/server.mjs --migrate` applies them without starting it). On Windows, run
`setup-windows.ps1` again instead: it does all of that. When new videos are made, unzip the new package over the old
folder (or run the script with `-ZipFolder`).
