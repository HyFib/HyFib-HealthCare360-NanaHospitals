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
the hospital), and each role gives its videos, as [training/pipeline/curriculum.mjs](../../../training/pipeline/curriculum.mjs)
chooses them: the two shared videos for everyone (`00-getting-started`, `01-everyday-tools`), `02-find-patient` for
roles whose menu has a patient list, then the role's own video. A department with two roles (OT: OT coordinator and
nurse) gets both role videos. The list is in `content/roles.json`.

| Department              | HC360 roles           | Videos                                               |
| ----------------------- | --------------------- | ---------------------------------------------------- |
| OP, IP, ICU, ER         | Nurse                 | 00, 01, 02, `w5-nurse`                               |
| OT                      | OT coordinator, Nurse | 00, 01, 02, `w5-ot-coordinator`, `w5-nurse`          |
| LAB                     | Lab technician        | 00, 01, 02, `w4-lab-technician`                      |
| PHARMACY                | Pharmacist            | 00, 01, 02, `w1-pharmacist`                          |
| RECEPTION, RECEPTIONIST | Front office          | 00, 01, 02, `w2-front-office`                        |
| ACCOUNTS, ACCOUNTANT    | Accountant            | 00, 01, 02, `w2-accountant`                          |
| HR                      | HR manager            | 00, 01, `w6-hr-manager` (and HR may read the report) |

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

- **Pass:** 80% or more, which is 4 of 5. The module is complete (passed, and 90% watched).
- **Not passed:** for each wrong answer, the page shows why the right answer is right and a button **Watch again from
  2:35**: the moment of the video that teaches it. The next attempt stays locked until, after the failed attempt, the
  person has watched each of those parts again: at least 30 seconds (or up to the next step, if that comes sooner),
  starting within 5 seconds of the step's start. Their home page says which parts remain ("Watch again: 2:35 and 4:10").
- **After a pass**, a person may take the quiz again for practice. The best score is kept.

**Accounts.** HR gives each person a user name (`kavya.op`) and a temporary password (`K7QH-M3XP-9RTD`). At the first
sign-in the portal asks for a new password, and refuses everything else until it has one: at least 10 characters, not
the temporary one, and without the person's user name or name. Five wrong passwords in a row lock the account for 15
minutes; the message never says which part was wrong. A sign-in lasts 12 hours from the last use.

## How it is made

| Path                        | What it is                                                                             |
| --------------------------- | -------------------------------------------------------------------------------------- |
| `worker.mjs`                | The Worker: pages, sign-in, the API, the videos from R2 (with byte ranges), the report |
| `lib/`                      | The rules, shared with the scripts and tested on their own: quiz, progress, passwords  |
| `content/`                  | What the Worker knows about the videos and quizzes (below), and `departments.json`     |
| `migrations/`               | The D1 tables: `users`, `sessions`, `views`, `progress`, `attempts`                    |
| `ui/`                       | The pages, scripts and style, served at `/training/static/` (nothing from other sites) |
| `scripts/roster.mjs`        | Makes the accounts from HR's staff list: `users.sql` for D1, `credentials.csv` for HR  |
| `scripts/upload-videos.sh`  | Puts the videos in R2                                                                  |
| `scripts/deploy-config.mjs` | The Wrangler configuration the _Demo site_ workflow deploys the portal with            |
| `wrangler.local.jsonc`      | For local runs: `wrangler dev` with a local D1 and R2                                  |
| `test/`, `e2e/`             | The unit tests, and the end-to-end test against `wrangler dev`                         |

`content/build.mjs` writes `modules.json` (each video's objectives, length, chapters and where each step starts),
`quiz.json` (every bank with its answers: bundled into the Worker, never served) and `roles.json`, from the storyboards,
the made videos (`training/out/<id>/compose.json`) and the quiz banks, and checks `departments.json`.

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
7. **The accounts.** With HR's staff list as a CSV file (columns `name,department`; `sno`, `date` and `list` may be there
   too; `employee_id` and `mobile` are copied to the credentials file), on a computer HR trusts:

   ```bash
   node src/web/training/scripts/roster.mjs staff.csv ~/hc360-accounts
   wrangler d1 execute hc360-training --remote --file ~/hc360-accounts/users.sql
   ```

   The folder must be outside the repository (the script refuses one inside it, and never overwrites a file). A
   department that is not in `content/departments.json` stops the script and is named: add it there (with the
   hospital's agreement), run `content/build.mjs`, and commit. The roster also makes the training administrator,
   `training.admin`, who may read the report, give new temporary passwords and deactivate accounts. Give its password
   to the person who runs the training. For staff who join later, make a list of only the new people and add
   `--no-admin`.

## Handing out the passwords (HR)

`credentials.csv` has, for each person: name, department, user name, temporary password, HC360 roles and the titles of
their videos. Give each person their own line, on paper or in person, never in a group message. Tell them:

1. Open **https://hc360.hyfib.com/training** on a phone or computer.
2. Type the user name and the temporary password exactly as printed, with the dashes.
3. Choose a new password of at least 10 characters that only you know.

Then delete `credentials.csv`, or keep it locked away: the temporary passwords stop working once changed, but an unused
one still opens the account. When someone forgets their password, the training administrator opens the report, opens
the person's name and chooses **Give a new temporary password**: it is shown once, and the person must change it at the
next sign-in. For someone who has left, choose **Deactivate account** (their record stays in the report).

## Reading the report

**https://hc360.hyfib.com/training/report**, for HR and the training administrator (a link **Report** at the top of
their pages).

- **Departments:** staff, how many have completed every module, are in progress or have not started, modules passed of
  modules given, and the average best score (of the quizzes taken). Deactivated accounts are not counted.
- **Staff:** each person's status (_Not started_: nothing watched and no quiz; _In progress_; _Completed_: every module
  passed with 90% watched), modules passed, average best score and last activity. Open a name for each module: watched,
  attempts, best score, first-attempt score and the date it was passed.
- **Modules and questions:** for each module, how many have passed it, attempts, average best score and the share who
  passed at the first attempt; open it for each question: how many times it was asked and the share answered right.
  After the pilot, a question that few answer right needs a look: a clearer question, or a clearer step in the video.
- **Department** filters the page and the CSV. **Download CSV** gives one row for each person and module (times in
  India time), for a spreadsheet.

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
node --test src/web/training/test/                 # the rules: about a second
node --test src/web/training/e2e/portal.e2e.mjs    # the portal under wrangler dev: about four minutes
```

The unit tests cover the quiz draw (5 questions, every objective, the previous attempt avoided), the score and the 80%
pass, the lock after a failed attempt and what unlocks it, the progress union and plausibility, the user names
(two people called Kavya become `kavya.op` and `kavya.ot`), that a hash made by `roster.mjs` (node:crypto) is one
the Worker (Web Crypto) accepts, and the committed content.

The end-to-end test runs `wrangler dev` with `wrangler.local.jsonc`, a local D1 and R2 in a temporary folder, the
migrations, accounts made by `roster.mjs` from a small roster, and two real videos from `training/out`. Chromium signs
in with a temporary password, is made to change it, sees its modules, fails a quiz on purpose (from `quiz.json`), gets
the explanations and the parts to watch again, and passes the retake; HR reads the report page. Through the API it
checks the video's byte ranges and who may have them, progress to 90% at the speed the rule allows (headless Chromium
may not play H.264), the quiz refused before 90%, the retake locked and then unlocked by watching the parts again, the
report and its CSV (with each question's counts), that a learner may not read the report, the lock after five wrong
passwords, the administrator's reset and deactivation, and that the demo at `/` is still the static site.
