-- The training portal's database (D1 "hc360-training"; src/web/training/README.md). Times are milliseconds since
-- 1970 (UTC); video positions are seconds. Applied by the Demo site workflow with
-- `wrangler d1 migrations apply hc360-training --remote`, which records it in d1_migrations.

-- Staff accounts, loaded from users.sql (scripts/roster.mjs). roles: the person's HC360 roles as a JSON list, from
-- their department (content/departments.json); their modules follow from these (content/roles.json).
CREATE TABLE users (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  username TEXT NOT NULL UNIQUE,
  name TEXT NOT NULL,
  department TEXT NOT NULL,
  roles TEXT NOT NULL DEFAULT '[]',
  is_admin INTEGER NOT NULL DEFAULT 0,
  can_report INTEGER NOT NULL DEFAULT 0,
  -- "pbkdf2$100000$<salt, base64>$<hash, base64>"
  password_hash TEXT NOT NULL,
  -- 1 while the password is a temporary one: everything but changing it is refused.
  must_change INTEGER NOT NULL DEFAULT 1,
  -- Wrong passwords in a row; at 5 the account locks until locked_until.
  failed_count INTEGER NOT NULL DEFAULT 0,
  locked_until INTEGER,
  active INTEGER NOT NULL DEFAULT 1,
  created_at INTEGER NOT NULL
);

-- Signed-in browsers. The cookie holds a random token; only its SHA-256 (hex) is kept. created_at is when the
-- person signed in, which the progress check counts from.
CREATE TABLE sessions (
  token_hash TEXT PRIMARY KEY,
  user_id INTEGER NOT NULL REFERENCES users (id) ON DELETE CASCADE,
  expires_at INTEGER NOT NULL,
  created_at INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX sessions_by_user ON sessions (user_id);
CREATE INDEX sessions_by_expiry ON sessions (expires_at);

-- What the player reported watched: one row for each range of a post, all of a post's ranges at the same time (at).
CREATE TABLE views (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  user_id INTEGER NOT NULL REFERENCES users (id) ON DELETE CASCADE,
  module TEXT NOT NULL,
  from_s REAL NOT NULL,
  to_s REAL NOT NULL,
  at INTEGER NOT NULL
);
CREATE INDEX views_by_user_module ON views (user_id, module, at);
CREATE INDEX views_by_user_time ON views (user_id, at);

-- The union of a person's views of a module, kept up to date with each post.
CREATE TABLE progress (
  user_id INTEGER NOT NULL REFERENCES users (id) ON DELETE CASCADE,
  module TEXT NOT NULL,
  watched_seconds REAL NOT NULL DEFAULT 0,
  duration REAL NOT NULL,
  updated_at INTEGER NOT NULL,
  PRIMARY KEY (user_id, module)
);

-- Quiz attempts: the questions drawn when it starts; the answers, score (percent) and pass when it is submitted.
CREATE TABLE attempts (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  user_id INTEGER NOT NULL REFERENCES users (id) ON DELETE CASCADE,
  module TEXT NOT NULL,
  question_ids TEXT NOT NULL,
  answers TEXT,
  score INTEGER,
  passed INTEGER,
  started_at INTEGER NOT NULL,
  submitted_at INTEGER
);
CREATE INDEX attempts_by_user_module ON attempts (user_id, module, started_at);
CREATE INDEX attempts_by_module ON attempts (module, submitted_at);
