-- Format 3: email and optional mobile contact details, one-time codes, and account recovery requests.
-- Existing logins keep working: they have no contact details yet and are asked to add and verify them.
ALTER TABLE users ADD COLUMN email TEXT NOT NULL DEFAULT '';
ALTER TABLE users ADD COLUMN mobile TEXT NOT NULL DEFAULT '';
ALTER TABLE users ADD COLUMN email_verified_at TEXT;
ALTER TABLE users ADD COLUMN mobile_verified_at TEXT;
-- Legacy pending-verification flag. Current authentication requires email verification only.
ALTER TABLE users ADD COLUMN awaiting_verification INTEGER NOT NULL DEFAULT 0;

-- One verification: a set of codes, one per channel, for one purpose. The screen holds the token; only its SHA-256 is kept.
CREATE TABLE otp_flows (
  token_hash TEXT PRIMARY KEY, user_id INTEGER NOT NULL REFERENCES users(id) ON DELETE CASCADE,
  purpose TEXT NOT NULL CHECK (purpose IN ('Activate', 'ResetPassword', 'ConfirmIdentity', 'NewContact')),
  new_email TEXT, new_mobile TEXT, created_at TEXT NOT NULL, expires_at TEXT NOT NULL, used_at TEXT
) STRICT;
CREATE INDEX otp_flows_by_user ON otp_flows (user_id, created_at);

-- Each code sent. Keep the historical Sms value in this constraint so existing format-3 databases remain compatible;
-- current code delivery and verification use Email only. The code itself is never stored: only a salted PBKDF2 hash.
CREATE TABLE otp_codes (
  id INTEGER PRIMARY KEY, flow_hash TEXT NOT NULL REFERENCES otp_flows(token_hash) ON DELETE CASCADE, user_id INTEGER NOT NULL,
  channel TEXT NOT NULL CHECK (channel IN ('Email', 'Sms')), destination TEXT NOT NULL, code_hash TEXT NOT NULL,
  created_at TEXT NOT NULL, expires_at TEXT NOT NULL, attempts INTEGER NOT NULL DEFAULT 0,
  sent INTEGER NOT NULL DEFAULT 0, problem TEXT NOT NULL DEFAULT '', verified_at TEXT, closed_at TEXT
) STRICT;
CREATE INDEX otp_codes_by_flow ON otp_codes (flow_hash, channel);
CREATE INDEX otp_codes_by_user ON otp_codes (user_id, channel, created_at);

-- For a person who has lost access to email. Mobile remains ordinary contact information. Only an administrator can approve one.
CREATE TABLE recovery_requests (
  id INTEGER PRIMARY KEY, username TEXT NOT NULL, user_id INTEGER REFERENCES users(id) ON DELETE SET NULL, full_name TEXT NOT NULL,
  new_email TEXT NOT NULL, new_mobile TEXT NOT NULL, reason TEXT NOT NULL, submitted_at TEXT NOT NULL,
  status TEXT NOT NULL DEFAULT 'Open' CHECK (status IN ('Open', 'Approved', 'Rejected')),
  reviewed_by INTEGER REFERENCES users(id), reviewed_at TEXT, identity_check TEXT NOT NULL DEFAULT '', review_note TEXT NOT NULL DEFAULT ''
) STRICT;
