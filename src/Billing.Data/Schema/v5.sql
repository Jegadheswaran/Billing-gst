-- Format 5: email codes are made, sent and checked by the Invoxify email service. A code row now names the service's challenge,
-- and, once verified, the receipt that proved it, which can be used only once. Nothing is removed; existing logins, passwords
-- and records are unchanged. Codes still open from the earlier program can no longer be checked, so they are closed.
ALTER TABLE otp_codes ADD COLUMN challenge_id TEXT;
ALTER TABLE otp_codes ADD COLUMN receipt_id TEXT;
CREATE UNIQUE INDEX otp_codes_by_receipt ON otp_codes (receipt_id) WHERE receipt_id IS NOT NULL;
UPDATE otp_codes SET closed_at = strftime('%Y-%m-%dT%H:%M:%SZ', 'now') WHERE closed_at IS NULL;
