-- Staff accounts made and looked after in the portal (src/web/training/README.md, "Staff accounts (HR)"). Applied by
-- the Demo site workflow after 0001. Times are milliseconds since 1970 (UTC).

-- The right to create and look after staff accounts: given to HR by the roster, and by the administrator to anyone else.
ALTER TABLE users ADD COLUMN can_manage INTEGER NOT NULL DEFAULT 0;

-- When the person last signed in; NULL until the first sign-in. With must_change it tells a person who has never
-- signed in from one who has chosen a password.
ALTER TABLE users ADD COLUMN last_login_at INTEGER;

-- The user id of whoever made the account in the portal; NULL for an account the roster script made.
ALTER TABLE users ADD COLUMN created_by INTEGER;

-- Who did what to which account. A password is never written here. There are no foreign keys, and the user names are
-- copied in: the record must outlive an account.
CREATE TABLE account_events (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  at INTEGER NOT NULL,
  actor_id INTEGER,
  actor_username TEXT NOT NULL,
  -- created, updated, password_reset, deactivated, activated or rights_changed
  action TEXT NOT NULL,
  target_id INTEGER,
  target_username TEXT NOT NULL,
  -- What changed, in words: the department and roles of a new account, or old to new.
  detail TEXT NOT NULL DEFAULT ''
);
CREATE INDEX account_events_by_time ON account_events (at);
