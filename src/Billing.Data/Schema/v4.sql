-- Format 4: a login can be deleted. Its row stays, because invoices, their history and payments name who made them:
-- it is marked deleted, can never sign in, loses its password and contact details, and its username becomes free again.
ALTER TABLE users ADD COLUMN deleted_at TEXT;
