-- Format 2: an issued invoice can be deleted only with a permit, written by the program in the same transaction
-- after it has checked that the invoice is the newest of its series. Anything else is still refused.
CREATE TABLE invoice_delete_permit (invoice_id INTEGER PRIMARY KEY) STRICT;
DROP TRIGGER invoices_keep_issued;
CREATE TRIGGER invoices_keep_issued BEFORE DELETE ON invoices WHEN old.status <> 'Draft' AND old.id NOT IN (SELECT invoice_id FROM invoice_delete_permit)
BEGIN SELECT RAISE(ABORT, 'Issued invoices cannot be deleted.'); END;
