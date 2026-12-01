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
  to start on an older one): <https://nodejs.org> (LTS).
- **cloudflared**:
  <https://developers.cloudflare.com/cloudflare-one/connections/connect-networks/downloads/> (Windows: the `.msi`).
- A **Cloudflare login** that can manage the **hyfib.com** zone (only in the browser, in step 4; no token is stored here).
- This repository (`git clone`, or **Code › Download ZIP** of `main`), and the **video package** (the six zip parts).

Windows PowerShell commands are shown; on Linux or macOS use the same commands with `export NAME=value` for `$env:NAME =
"value"` and `/` paths.

## 1. The videos

Unzip all six parts of the video package into one folder, for example `C:\hc360-training\videos`. The folder then holds
`HC360-Training-Videos\0 Before go-live\…\<id>.mp4` and so on: leave it as it is. The portal finds each video in the
folder or up to two folders down.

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

In GitHub, **Settings › Secrets and variables › Actions › Variables**, add `TRAINING_ORIGIN` =
`https://training-origin.hyfib.com` (and leave `TRAINING_D1_ID` unset). Then **Actions › Demo site › Run workflow**. It
deploys the demo with the proxy for `/training`, then checks that https://hc360.hyfib.com/training answers 200 and
`/training/api/me` 401, through the tunnel: so steps 2 and 4 must be running when it does.

Open https://hc360.hyfib.com/training and sign in as `training.admin`.

## 6. Keep it running

- **Windows:** in Task Scheduler, a task **At startup**, **Run whether user is logged on or not**, that runs `node` with
  the arguments `src\web\training\node\server.mjs`, **Start in** the repository's folder, and the two environment
  settings of step 2 set as system environment variables (System Properties › Environment Variables). Also set the
  computer never to sleep.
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

and keep the copies off this computer. To restore, stop the portal and put a copy back as `training.sqlite`.

## Updating

`git pull` (or download `main` again) and restart the portal; new migrations are applied on start. When new videos are
made, unzip the new package over the old folder.
