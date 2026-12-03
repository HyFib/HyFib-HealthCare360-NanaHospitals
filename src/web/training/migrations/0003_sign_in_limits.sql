-- Limits on wrong passwords beyond the one account's, an expiry for temporary passwords, and one quiz attempt open at a
-- time (src/web/training/README.md, "Accounts"). Applied by the Demo site workflow after 0002, and by node/server.mjs on
-- start. Times are milliseconds since 1970 (UTC).

-- Each wrong password, at sign-in or at a password change: the user name typed (lower case, as looked up, even when no
-- account has it) and the address it came from (CF-Connecting-IP; an IPv6 address by its /64). A try is written here
-- before its password is checked, and taken back when it was right or was refused unchecked. The Worker counts these
-- over the last 15 minutes: by user name and address, by user name, and by address (worker.mjs, LIMITS). Rows older
-- than a day are deleted. (users.failed_count is no longer used; users.locked_until is still read, but nothing in the
-- portal sets it any more.)
CREATE TABLE sign_in_failures (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  at INTEGER NOT NULL,
  username TEXT NOT NULL,
  ip TEXT NOT NULL
);
CREATE INDEX sign_in_failures_by_time ON sign_in_failures (at);
CREATE INDEX sign_in_failures_by_user ON sign_in_failures (username, at);
CREATE INDEX sign_in_failures_by_ip ON sign_in_failures (ip, at);

-- Until when a temporary password (must_change = 1) signs in: 72 hours after HR made it in the portal, 7 days after the
-- roster script made it (a first roll-out takes longer). NULL for a password the person chose; for the roster's accounts
-- of the administrator and of those who look after staff accounts (nobody in the portal could give them a new one); and
-- for temporary passwords made before this migration, which keep working until HR gives a new one (their accounts are
-- listed as "Never signed in").
ALTER TABLE users ADD COLUMN password_expires_at INTEGER;

-- Browsers that have signed in to an account (the cookie hc360d holds a random token; only its SHA-256 is kept): wrong
-- passwords from many addresses, which lock the account everywhere else, do not keep these out. Kept 180 days.
CREATE TABLE known_devices (
  token_hash TEXT PRIMARY KEY,
  username TEXT NOT NULL,
  created_at INTEGER NOT NULL,
  expires_at INTEGER NOT NULL
);
CREATE INDEX known_devices_by_expiry ON known_devices (expires_at);

-- 1 while a post of progress is being checked: its rows count against the posts made at the same time, but not yet
-- towards what the person has watched. Taken back if the check fails, else set to 0.
ALTER TABLE views ADD COLUMN pending INTEGER NOT NULL DEFAULT 0;

-- At most one attempt of a module's quiz open (started, not submitted) for each person: two starts at once cannot both
-- make one. Attempts left open twice before this migration are closed first, all but the newest, as if never submitted.
DELETE FROM attempts
 WHERE submitted_at IS NULL
   AND id NOT IN (SELECT MAX(id) FROM attempts WHERE submitted_at IS NULL GROUP BY user_id, module);
CREATE UNIQUE INDEX attempts_one_open ON attempts (user_id, module) WHERE submitted_at IS NULL;
