# HC360 staff training portal

A small website at **https://hc360.hyfib.com/training** where Nana Hospitals staff sign in, watch the HC360 training
videos for their department ([training/README.md](../../../training/README.md)), and take a short quiz after each video.
HR and the training team see who has finished, by person, by department and by question.

It is part of the demo's Cloudflare Worker, `hc360-demo` ([src/web/demo/README.md](../demo/README.md)). The Worker's
script runs only for `/training` and `/training/*`; everything else is the demo, served by the static assets exactly as
before. Accounts, sessions and quiz results are kept in a D1 database, `hc360-training`; the videos are in an R2
bucket, `hc360-training-videos`. Nothing about a person is kept in this repository.

## The rules

**Who watches what.** Each person's department gives their HC360 roles (`content/departments.json`, to be confirmed by
the hospital), and each role gives its videos, in two lists. The rule is written once, in
[training/pipeline/paths.mjs](../../../training/pipeline/paths.mjs).

- **Required videos** must be watched and passed: the two shared videos for everyone (`00-getting-started`,
  `01-everyday-tools`), `02-find-patient` for roles whose menu has a patient list, the role's own videos, and the videos
  that name the role as also theirs.
- **Optional videos** are other roles' videos that show a screen of the role's menu. A person may watch them and take
  their quizzes, with the same rules, but they are never needed.

A department with two roles (OT: OT coordinator and nurse) gets both roles' videos. A person with several roles gets
the union of their required videos; a video that any of their roles requires is required, not optional. Both lists are
in `content/roles.json` (`{ "Role": { "required": [ids], "optional": [ids] } }`), the shared videos first and then by
go-live wave.

**Completion counts the required videos only.** A person has finished when every required video is passed. What they do
with an optional video (watch it, pass it, fail it) never changes their total, their percentage, their status or any
count in the report. A person who passed only optional videos is at 0. The report shows the optional videos apart.

| Department                                        | HC360 roles           | Required videos                                                                        |
| ------------------------------------------------- | --------------------- | -------------------------------------------------------------------------------------- |
| OP, IP, ICU, ER                                   | Nurse                 | 00, 01, 02, `w5-nurse`                                                                 |
| OT                                                | OT coordinator, Nurse | 00, 01, 02, `w5-ot-coordinator`, `w5-nurse`                                            |
| LAB                                               | Lab technician        | 00, 01, 02, `w4-lab-technician`                                                        |
| PHARMACY                                          | Pharmacist            | 00, 01, 02, `w1-pharmacist`, `w1-pharmacy-counter-sales`, `w1-stores-stock-and-ledger` |
| RECEPTION, RECEPTIONIST                           | Front office          | 00, 01, 02, `w2-front-office`                                                          |
| ACCOUNTS, ACCOUNTANT                              | Accountant            | 00, 01, 02, `w2-accountant`                                                            |
| HR                                                | HR manager            | 00, 01, `w6-hr-manager`                                                                |
| and 22 more (the whole catalogue is listed below) | one role each         | the shared videos, then the role's own videos                                          |

The table shows the required videos. The optional ones, and every role's whole list as it is now, are on the
**Curriculum** page (see "Reading the report").

The catalogue is `content/departments.json`: 34 departments, each with the HC360 roles a new person of that department
gets (HR may tick other roles for a person, up to four). **The hospital should confirm it**: a department or role that
is wrong is a change to that one file (then `content/build.mjs`, which checks it, and a commit). The departments:
OP, IP, ICU, ER, OT, DOCTORS, LAB, PATHOLOGY, RADIOLOGY, CARDIOLOGY, BLOOD BANK, DIALYSIS, PHYSIOTHERAPY, DIETARY,
PHARMACY, STORES, PURCHASE, RECEPTION, RECEPTIONIST, BILLING, CASH COUNTER, INSURANCE, ACCOUNTS, ACCOUNTANT, HR, MRD,
QUALITY, CSSD, BIOMEDICAL, CANTEEN, CRM, MIS, ADMINISTRATION and IT. RECEPTIONIST and ACCOUNTANT stay because accounts
already use them.

**Who may do what.** There are two rights besides learning, kept apart so that the training administrator can give
either one to someone who is not in HR:

| What                                                   | Learner | HR (report + staff accounts) | Administrator                                    |
| ------------------------------------------------------ | ------- | ---------------------------- | ------------------------------------------------ |
| Watch the required and optional videos of their roles  | yes     | yes                          | no videos                                        |
| Take the quizzes of those videos                       | yes     | yes                          | no videos                                        |
| Read the report and each person's page                 | no      | yes (the report right)       | yes                                              |
| Read the curriculum page                               | no      | yes (either right)           | yes                                              |
| See the staff accounts page and its activity list      | no      | yes (the staff accounts)     | yes                                              |
| Add people, give a new temporary password, edit        | no      | accounts with no rights only | anyone but an administrator                      |
| Deactivate or activate an account                      | no      | accounts with no rights only | anyone but an administrator, and never their own |
| Give or take away the report and staff accounts rights | no      | no                           | yes, but not on their own account                |

Nobody can make an administrator in the portal: `is_admin` is set only by the roster script. A person with only the
staff accounts right (or only the report right) can do just that part.

Any video that is neither required nor optional for a person is refused (403) for them: its page, its file, their
progress and its quiz. A person with the report right may watch every video.

**Watching.** The player tells the server which parts of the video were played: every 15 seconds, and when the video
is paused or ends or the page is closed. The server keeps the union of those parts, so watching a part twice counts
once. It refuses a report of more video than could have been watched in the time: no more seconds of video than twice
the wall-clock seconds since the person's previous report (or since they signed in), plus 5. The same limit holds over
every stretch of the last ten minutes, so many small reports cannot add up to more than one large one. The player
plays at most at double speed.

**The quiz** opens when 90% of the video has been watched. Each module has a bank of 8 questions
([training/quizzes](../../../training/quizzes)); an attempt asks 5 of them, at least one for each of the video's
objectives, and avoids the questions of the previous attempt where it can. The answers stay on the server: the browser
gets each question's stem and options only, and the explanations only after the attempt is sent.

- **Pass:** 80% or more, which is 4 of 5. The module is complete (passed, and 90% watched). The rules are the same for
  an optional video; it only never counts towards finishing.
- **Not passed:** for each wrong answer, the page shows why the right answer is right and a button **Watch again from
  2:35**: the moment of the video that teaches it. The next attempt stays locked until, after the failed attempt, the
  person has watched each of those parts again: at least 30 seconds (or up to the next step, if that comes sooner),
  starting within 5 seconds of the step's start. Their home page says which parts remain ("Watch again: 2:35 and 4:10").
- **After a pass**, a person may take the quiz again for practice. The best score is kept.

**Accounts.** HR (in the portal, below) gives each person a user name (`kavya.op`) and a temporary password (`K7QH-M3XP-9RTD`). At the first
sign-in the portal asks for a new password, and refuses everything else until it has one: at least 10 characters, not
the temporary one, without the person's user name or name, and not one that people often choose (`Password@2026`,
`Nana#Hospital1`, only digits: `lib/accounts.mjs`, `isCommonPassword`). A temporary password HR gives in the portal
works for 3 days (72 hours), and one the roster script makes for 7 days from when it was made (a first roll-out takes
longer); after that, sign-in says so and HR gives a new one. The roster's passwords for the administrator and for HR
(who look after staff accounts) do not expire: nobody in the portal could give them a new one. A sign-in lasts 12 hours from the last use.

Wrong passwords, at sign-in and at a password change, are counted over the last 15 minutes by the address they come
from (Cloudflare's `CF-Connecting-IP`; an IPv6 address by its /64), in the table `sign_in_failures`. A try is written
there before its password is checked and counted with those before it, so tries sent at once cannot all be checked:

- 5 to one account from one address lock that account **for that address**: someone guessing from elsewhere cannot keep
  the person out. While it is locked, no password is checked, not even by a password change in a session already open.
- 20 to one account from any addresses lock it everywhere, except in a browser that has signed in to that account
  before (the cookie `hc360d`, kept 180 days, its token's hash in `known_devices`), so guessing from many addresses
  cannot keep the person out either.
- 50 from one address, to any user names (those no account has included), slow that address down to one password
  checked every 10 seconds (429, "Wait 10 seconds"): the right password still signs in, so the staff of a hospital
  behind one address are never all kept out.

Two ways remain for someone else to keep a person out for 15 minutes at a time: 20 wrong passwords from any addresses
keep out every browser without the account's `hc360d` cookie (a first sign-in, a new browser or phone, a private
window); and someone behind the same address (the hospital's network) can lock the account there with 5. HR clears
either at once with **Reset password** (or **Deactivate**, then **Activate**), which also clears the account's count.
A reset, a deactivation and a change of password make every other browser unknown to the account again (a change keeps
the one it was made in).

The message never says which part was wrong. The
Worker logs the `CF-Connecting-IP` of the first sign-in after each start: it should be a person's address, not
Cloudflare's. Behind the proxy to a computer of HyFib's own it is, as long as the tunnel's address is in the
hyfib.com zone, as hc360.hyfib.com is (`scripts/deploy-config.mjs` refuses another).

## How it is made

| Path                        | What it is                                                                              |
| --------------------------- | --------------------------------------------------------------------------------------- |
| `worker.mjs`                | The Worker: pages, sign-in, the API, the videos from R2 (with byte ranges), the report  |
| `lib/`                      | The rules, shared with the scripts and tested on their own: quiz, progress, passwords   |
| `content/`                  | What the Worker knows about the videos and quizzes (below), and `departments.json`      |
| `migrations/`               | The D1 tables: `users`, `sessions`, `views`, `progress`, `attempts`, `account_events`   |
| `ui/`                       | The pages, scripts and style, served at `/training/static/` (nothing from other sites)  |
| `scripts/roster.mjs`        | Makes the accounts from HR's staff list: `users.sql` for D1, `credentials.csv` for HR   |
| `scripts/upload-videos.sh`  | Puts the videos in R2                                                                   |
| `scripts/deploy-config.mjs` | The Wrangler configuration the _Demo site_ workflow deploys the portal with             |
| `wrangler.local.jsonc`      | For local runs: `wrangler dev` with a local D1 and R2                                   |
| `test/`, `e2e/`             | The unit tests (the Worker's rules too), and the end-to-end test against `wrangler dev` |

`content/build.mjs` writes `modules.json` (each video's objectives, length, chapters and where each step starts),
`quiz.json` (every bank with its answers: bundled into the Worker, never served) and `roles.json` (each role's
required and optional videos, from `training/pipeline/paths.mjs`; only videos that are made), from the storyboards, the
made videos (`training/out/<id>/compose.json`) and the quiz banks, and checks `departments.json`. `lib/accounts.mjs`
joins a person's roles into their two lists (`videosForRoles`).

What is kept: a password only as a PBKDF2-SHA256 hash (100,000 iterations, the most Workers allows, with a 16-byte
random salt); a session only as the SHA-256 of its cookie (`hc360t`: HttpOnly, Secure, SameSite=Strict, Path=/training);
the parts of each video played, and each quiz attempt's questions, answers and score. Every portal response has
`Content-Security-Policy: default-src 'self'; media-src 'self'; frame-ancestors 'none'`, `X-Content-Type-Options:
nosniff`, `Referrer-Policy: no-referrer` and (except the static files) `Cache-Control: no-store`. The API takes JSON
only, from the site itself.

When a video is made again, or a quiz bank changes, run `node src/web/training/content/build.mjs` (it needs the made
videos in `training/out`), commit the JSON it writes, and upload the new video (below): the step times move with the
video.

## One-time setup (the Cloudflare account administrator)

To run the portal on a computer of HyFib's own instead of on Cloudflare's D1 and R2, with hc360.hyfib.com/training
reaching it through a Cloudflare Tunnel, follow [node/README.md](node/README.md) instead of these steps.

The portal needs the demo's deploy to work first ([src/web/demo/README.md](../demo/README.md), "Publishing at
hc360.hyfib.com"). Until the variable in step 4 is set, the workflow deploys the demo alone and says so in its summary.

The commands use the repository's pinned Wrangler (`npm ci --prefix .github/demo-site --ignore-scripts --no-audit
--no-fund`) as `wrangler`, signed in to the account with `wrangler login` (or with `CLOUDFLARE_API_TOKEN` and
`CLOUDFLARE_ACCOUNT_ID` set).

0. **The plan.** A sign-in computes a PBKDF2 hash of 100,000 iterations: about 15 ms of CPU on a fast server (a
   password change takes two), more than the 10 ms a request of the Workers Free plan. The account needs **Workers
   Paid**. D1, R2 (about 550 MB of video) and the traffic of a hospital's staff fit within their included use.
1. **The database:** `wrangler d1 create hc360-training --location apac`. Note the `database_id` it prints.
2. **The video bucket:** `wrangler r2 bucket create hc360-training-videos --location apac`.
3. **The deploy token.** In **Manage Account › Account API Tokens**, edit the demo's token and add two permissions:
   _Account › D1 › Edit_ (the workflow applies the database's migrations) and _Account › Workers R2 Storage › Edit_ (the
   Worker is deployed with the bucket bound to it).
4. **The variable.** In this repository's **Settings › Secrets and variables › Actions › Variables**, add
   `TRAINING_D1_ID`, set to the `database_id` of step 1.
5. **The videos:** `src/web/training/scripts/upload-videos.sh training/out`, or from the video package: unzip all its
   parts in one place and give the script the `HC360-Training-Videos` folder they make. It uploads each video of
   `content/modules.json` as `videos/<id>.mp4` (found in the folder or up to two folders down), lists any it did not
   find, and uploads neither copy of a video it finds twice.
6. **Deploy:** run the _Demo site_ workflow (**Actions › Demo site › Run workflow**). It applies the migrations, deploys,
   and checks that `/training` answers 200 and `/training/api/me` 401. Its summary lists each check.
7. **The first accounts.** The roster script makes the first accounts, and the training administrator, once. With HR's
   staff list as a CSV file (columns `name,department`; `sno`, `date` and `list` may be there too; `employee_id` and
   `mobile` are copied to the credentials file), on a computer HR trusts:

   ```bash
   node src/web/training/scripts/roster.mjs staff.csv ~/hc360-accounts
   wrangler d1 execute hc360-training --remote --file ~/hc360-accounts/users.sql
   ```

   The folder must be outside the repository (the script refuses one inside it, and never overwrites a file). A
   department that is not in `content/departments.json` stops the script and is named: add it there (with the
   hospital's agreement), run `content/build.mjs`, and commit. The people of the HR department get the report right
   and the staff accounts right; the administrator, `training.admin`, has both and may give them to others.
   `credentials.csv` says so in its `report_access` column (`Report + staff accounts`, or `Admin + report + staff
accounts`). Give the administrator's password to the person who runs the training. **After this, staff who join
   later are added by HR in the portal** (Staff accounts, below), not with the script; `--no-admin` is for the rare
   second roster.

## Staff accounts (HR)

**https://hc360.hyfib.com/training/staff**, for HR and the administrator (a link **Staff accounts** at the top of
their pages). Give each person their own password on paper or in person, never in a group message. Tell them:

1. Open **https://hc360.hyfib.com/training** on a phone or computer.
2. Type the user name and the temporary password exactly as printed, with the dashes.
3. Choose a new password of at least 10 characters that only you know.

- **Add one person.** Type the name, choose the department (its roles are ticked; change them if the person has other
  work) and choose **Create the account**. The page shows the user name (`kavya.op`) and the temporary password
  **once**, with **Print slip** and **Copy**. If the same name already has an account in that department, the page asks
  whether to make a second one (`kavya2.op`). It says how many videos the person has, required and optional.
- **Add several people.** Paste a list from a spreadsheet, or choose a `.csv` or `.txt` file: one person on each line,
  the name, the department and, only when it is not the department's usual, the roles (separate with a tab or comma; a
  first line naming the columns `name`, `department`, `roles` is used when there is one). At most 100 at a time.
  **Check the list** shows each person's user name, roles, number of videos ("6 required · 3 optional") and any
  problem, and writes nothing.
  **Create N accounts** is open only when no line has a problem (a repeated person needs a tick, "create anyway"), and
  makes all of them or none. Then **Download the passwords (CSV)** (made in the browser: name, department, the address
  to sign in at, user name, temporary password; the server keeps no copy) and **Print slips** (a few small slips to a
  page, each with the address, the person's name, department, user name and password). Delete the file, or keep it
  locked away: an unused temporary password still opens the account.
- **Everyone.** Search by name or user name, filter by department. Badges say Deactivated, Never signed in, Report,
  Staff accounts and Administrator; the last sign-in is in India time. For an account HR may change: **Reset password**
  (a new temporary password, shown once, with Print slip; the person is signed out everywhere and must choose a new
  one), **Deactivate** or **Activate** (for someone who has left; their record stays in the report) and **Edit** (name,
  department, roles; the user name never changes). HR may change only accounts with no rights; the administrator also
  ticks **Report** and **Staff accounts** for a person.
- **Recent account activity.** The last 50 things done to accounts, newest first, with **Show more**: when, who, what,
  to whom, and what changed (for example `department: ER to ICU`). It never holds a password. It is kept after an
  account is gone.

A person who forgets their password asks HR for **Reset password**. Someone with a right (HR, the administrator) cannot
be reset by HR: they change their own password with **Change password**.

## Reading the report

**https://hc360.hyfib.com/training/report**, for HR and the training administrator (a link **Report** at the top of
their pages).

Everything that says "modules", "completed" or a percentage counts the **required** videos only (see "The rules").

- **Departments:** staff, how many have completed every required module, are in progress or have not started, required
  modules passed of required modules given, and the average best score (of the quizzes taken). Deactivated accounts are
  not counted.
- **Staff:** each person's status (_Not started_: nothing of the required videos watched and no quiz on them;
  _In progress_; _Completed_: every required module passed with 90% watched), modules passed, "Optional: 2 of 5
  passed", average best score and last activity. Search by name or user name, and filter by status (All, Completed, In
  progress, Not started, Never signed in). Open a line for each required video (watched, attempts, best score,
  first-attempt score and the date it was passed), then the optional ones. Choose the name for the person's own page.
- **Modules and questions:** for each module, how many people it is required of have passed it, how many have it as
  optional, attempts, average best score and the share who passed at the first attempt; open it for each question: how
  many times it was asked and the share answered right. These statistics count every attempt, whoever made it, a
  person who was offered the video as optional included. After the pilot, a question that few answer right needs a
  look: a clearer question, or a clearer step in the video.
- **Department** filters the page and the CSV. **Download CSV** gives one row for each person and required module
  (times in India time), for a spreadsheet; the columns after **Account created (IST)**, **Optional videos** and
  **Optional videos passed** (the person's totals, repeated on each of their rows), were added after the others, which
  keep their name and order. The optional videos have no rows of their own: a "Yes" under Passed is always a required
  video.

**The curriculum page** (`/training/curriculum`, a link **Curriculum** at the top of the pages of HR and the
administrator; anyone with the report right or the staff accounts right): what each department is given. Choose a
department (or **All roles**). For each of its roles the page lists the required videos, numbered in order, with their
lengths and the total time, then the optional videos the same way. **Print this page** prints it. The page holds nothing
about a person (`GET /api/curriculum`), and a learner who opens it gets the forbidden page.

**A person's page** (`/training/report/person/<user name>`): the person's totals and last sign-in, and for each video the
share watched, when it was last watched, the first and best score and when it was passed, then every quiz attempt, oldest
first, with the questions answered wrongly (their words and objective number). The optional videos follow the required
ones under **Optional videos**, marked _Optional_, with the same detail. It has a **Print this page** button. It
never shows an option, the right answer or the explanation: whoever reads the report is also a learner.

**Never signed in** means the account has never been signed in to and its temporary password has never been changed, and
nothing was watched. The list is HR's reminder of who still needs their slip or a call.

## Running it locally

```bash
npm ci --prefix .github/demo-site --ignore-scripts --no-audit --no-fund
cd src/web/training
rm -rf dist && cp -R ../../demo/site dist && mkdir dist/training && cp -R ui dist/training/static
cp ../../../.github/demo-site/_headers dist/
W=../../../.github/demo-site/node_modules/.bin/wrangler
$W d1 migrations apply hc360-training --local --config wrangler.local.jsonc
node scripts/roster.mjs my-test-roster.csv /tmp/hc360-accounts      # a made-up list
$W d1 execute hc360-training --local --config wrangler.local.jsonc --file /tmp/hc360-accounts/users.sql
scripts/upload-videos.sh ../../../training/out --local --config wrangler.local.jsonc
$W dev --config wrangler.local.jsonc                                # http://127.0.0.1:8787/training
```

## Tests

```bash
node --test src/web/training/test/                 # the rules: 168 tests, about a minute
node --test src/web/training/e2e/portal.e2e.mjs    # the portal under wrangler dev: 24 tests, about six minutes
```

The unit tests cover the quiz draw (5 questions, every objective, the previous attempt avoided), the score and the 80%
pass, the lock after a failed attempt and what unlocks it, the progress union and plausibility, the user names
(two people called Kavya become `kavya.op` and `kavya.ot`), that a hash made by `roster.mjs` (node:crypto) is one
the Worker (Web Crypto) accepts, the rights each account gets from the roster, the staff accounts' rules (`lib/staff.mjs`:
a name, a department and roles, a pasted list or CSV file, and the whole table of who may change whose account), how a
person's roles give their required and optional videos (`videosForRoles`), and the committed content (each storyboard
has its module and its bank, each role's lists hold known videos and share none, the patient has nothing optional, the
34 departments).

`test/worker.test.mjs` runs the Worker itself with an in-memory SQLite (`node:sqlite`) in place of D1, the real
migrations and a few bytes in place of R2. It proves the rules for optional videos: a learner may open, watch, post
progress for and take the quiz of every required or optional video of theirs and no other; `/me` gives `modules` (the
required videos) and `optional`; every required video passed and an optional one failed is complete, and only optional
videos passed is at 0; the report, its CSV and a person's page; the statistics of a video counting every attempt; the
staff routes' two counts; and `/api/curriculum` and its page for HR, the administrator and no learner.
`test/limits.test.mjs` runs it the same way (`test/harness.mjs`, where each call to the database takes a turn of the
event loop, as a round trip to D1 does, so that requests sent at once interleave): the sign-in limits by address and
user name, a locked account's password change, the expiry of HR's temporary passwords, and two quiz starts, or two
progress posts, sent at once.

The end-to-end test runs `wrangler dev` with `wrangler.local.jsonc`, a local D1 and R2 in a temporary folder, the
migrations, accounts made by `roster.mjs` from a small roster, and three real videos from `training/out`. Chromium signs
in with a temporary password, is made to change it, sees its modules, fails a quiz on purpose (from `quiz.json`), gets
the explanations and the parts to watch again, and passes the retake; HR reads the report page. Through the API it
checks the video's byte ranges and who may have them, progress to 90% at the speed the rule allows (headless Chromium
may not play H.264), the quiz refused before 90%, the retake locked and then unlocked by watching the parts again, the
report and its CSV (with each question's counts), that a learner may not read the report, the lock after five wrong
passwords, the administrator's reset and deactivation, and that the demo at `/` is still the static site. It also
proves the staff accounts: HR adds one person in Chromium and that person signs in, changes the password and sees their
videos; a list with an unknown department makes nothing, the corrected list makes the accounts, and a repeated name needs
"create anyway"; HR gets 403 on the administrator and on any account with a right, and on the rights; a learner gets 403
from every `/staff` route and the forbidden page; the administrator gives and takes away the report right and cannot
change their own; the activity list is newest first and holds no password; a person's page shows both quiz attempts in
order with the wrong questions and nothing that gives away an answer; and a new account is "Never signed in" until its
first sign-in.

For optional videos, the end-to-end test takes the lab technician `meena.lab`, who has `w4-pathologist` as an optional
video. Through the API she may open it, have its bytes, post progress and take its quiz (she passes it, then fails a
practice attempt), while a video that is neither (`w4-radiographer`) is still refused (403); it is in `optional`, not in
`modules`; and neither her total, her line in the report, her department's numbers nor the CSV's rows change, while the
report, the CSV and her page show her optional count. In Chromium her home page shows the optional videos under the
closed "Optional videos" heading, HR opens the Curriculum page, chooses LAB and sees the lab technician's required and
optional videos, and a learner gets the forbidden page there.
