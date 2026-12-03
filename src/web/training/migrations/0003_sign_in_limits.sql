-- Limits on wrong passwords beyond the one account's, an expiry for temporary passwords, and one quiz attempt open at a
-- time (src/web/training/README.md, "Accounts"). Applied by the Demo site workflow after 0002, and by node/server.mjs on
-- start. Times are milliseconds since 1970 (UTC).

-- Each wrong password, at sign-in or at a password change: the user name typed (lower case, as looked up, even when no
-- account has it) and the address it came from (CF-Connecting-IP). The Worker counts these over the last 15 minutes:
-- by user name and address, by user name, by address, and all together. Rows older than a day are deleted.
CREATE TABLE sign_in_failures (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  at INTEGER NOT NULL,
  username TEXT NOT NULL,
  ip TEXT NOT NULL
);
CREATE INDEX sign_in_failures_by_time ON sign_in_failures (at);
CREATE INDEX sign_in_failures_by_user ON sign_in_failures (username, at);
CREATE INDEX sign_in_failures_by_ip ON sign_in_failures (ip, at);

-- Until when a temporary password (must_change = 1) signs in: 72 hours after HR or the roster made it. NULL for a
-- password the person chose, and for the temporary passwords made before this migration, which keep working until HR
-- gives a new one (their accounts are listed as "Never signed in").
ALTER TABLE users ADD COLUMN password_expires_at INTEGER;

-- 1 while a post of progress is being checked: its rows count against the posts made at the same time, but not yet
-- towards what the person has watched. Taken back if the check fails, else set to 0.
ALTER TABLE views ADD COLUMN pending INTEGER NOT NULL DEFAULT 0;

-- At most one attempt of a module's quiz open (started, not submitted) for each person: two starts at once cannot both
-- make one. Attempts left open twice before this migration are closed first, all but the newest, as if never submitted.
DELETE FROM attempts
 WHERE submitted_at IS NULL
   AND id NOT IN (SELECT MAX(id) FROM attempts WHERE submitted_at IS NULL GROUP BY user_id, module);
CREATE UNIQUE INDEX attempts_one_open ON attempts (user_id, module) WHERE submitted_at IS NULL;
