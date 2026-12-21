CREATE TABLE schema_info (
  id INTEGER PRIMARY KEY CHECK (id = 1), product TEXT NOT NULL, database_id TEXT NOT NULL, created_at TEXT NOT NULL
) STRICT;

CREATE TABLE company (
  id INTEGER PRIMARY KEY CHECK (id = 1), name TEXT NOT NULL, tagline TEXT NOT NULL, address TEXT NOT NULL, state_code TEXT NOT NULL,
  phone TEXT NOT NULL, email TEXT NOT NULL, gstin TEXT NOT NULL,
  bank_name TEXT NOT NULL, bank_account TEXT NOT NULL, bank_ifsc TEXT NOT NULL, terms TEXT NOT NULL
) STRICT;

CREATE TABLE settings (key TEXT PRIMARY KEY, value TEXT NOT NULL) STRICT;

CREATE TABLE users (
  id INTEGER PRIMARY KEY, username TEXT NOT NULL UNIQUE COLLATE NOCASE, display_name TEXT NOT NULL,
  role TEXT NOT NULL CHECK (role IN ('Administrator', 'Billing', 'ViewOnly')), password_hash TEXT NOT NULL, recovery_hash TEXT,
  active INTEGER NOT NULL DEFAULT 1 CHECK (active IN (0, 1)), failed_attempts INTEGER NOT NULL DEFAULT 0, locked_until TEXT, created_at TEXT NOT NULL
) STRICT;

CREATE TABLE customers (
  id INTEGER PRIMARY KEY, name TEXT NOT NULL CHECK (length(name) > 0), gstin TEXT NOT NULL, phone TEXT NOT NULL, email TEXT NOT NULL,
  address TEXT NOT NULL, state_code TEXT NOT NULL, notes TEXT NOT NULL, active INTEGER NOT NULL DEFAULT 1 CHECK (active IN (0, 1)), created_at TEXT NOT NULL
) STRICT;
CREATE UNIQUE INDEX customers_gstin ON customers (gstin) WHERE gstin <> '';
CREATE INDEX customers_name ON customers (name COLLATE NOCASE);

CREATE TABLE categories (id INTEGER PRIMARY KEY, name TEXT NOT NULL UNIQUE COLLATE NOCASE CHECK (length(name) > 0)) STRICT;

CREATE TABLE items (
  id INTEGER PRIMARY KEY, name TEXT NOT NULL UNIQUE COLLATE NOCASE CHECK (length(name) > 0), kind TEXT NOT NULL CHECK (kind IN ('Service', 'Goods')),
  category_id INTEGER REFERENCES categories (id) ON DELETE SET NULL, hsn_sac TEXT NOT NULL, unit TEXT NOT NULL,
  rate_paise INTEGER NOT NULL CHECK (rate_paise >= 0), gst_bp INTEGER NOT NULL CHECK (gst_bp BETWEEN 0 AND 10000),
  notes TEXT NOT NULL, active INTEGER NOT NULL DEFAULT 1 CHECK (active IN (0, 1)), created_at TEXT NOT NULL
) STRICT;

CREATE TABLE number_series (series TEXT PRIMARY KEY COLLATE NOCASE, last_number INTEGER NOT NULL CHECK (last_number >= 0)) STRICT;

CREATE TABLE invoices (
  id INTEGER PRIMARY KEY, number TEXT UNIQUE COLLATE NOCASE, status TEXT NOT NULL CHECK (status IN ('Draft', 'Issued', 'Cancelled')),
  work_type TEXT NOT NULL CHECK (work_type IN ('JobWork', 'Supply')), invoice_date TEXT NOT NULL CHECK (invoice_date = date(invoice_date)),
  due_date TEXT CHECK (due_date IS NULL OR due_date = date(due_date)),
  customer_id INTEGER NOT NULL REFERENCES customers (id), customer_name TEXT NOT NULL, customer_gstin TEXT NOT NULL, customer_phone TEXT NOT NULL,
  customer_address TEXT NOT NULL, customer_state TEXT NOT NULL, place_of_supply TEXT NOT NULL,
  po_number TEXT NOT NULL, challan_number TEXT NOT NULL, vehicle_number TEXT NOT NULL, notes TEXT NOT NULL,
  supply_type TEXT NOT NULL CHECK (supply_type IN ('IntraState', 'InterState')), pricing_mode TEXT NOT NULL CHECK (pricing_mode IN ('GstExtra', 'GstIncluded')),
  discount_type TEXT NOT NULL CHECK (discount_type IN ('Percent', 'Amount')), discount_value INTEGER NOT NULL CHECK (discount_value >= 0),
  round_to_rupee INTEGER NOT NULL CHECK (round_to_rupee IN (0, 1)),
  subtotal INTEGER NOT NULL, line_discounts INTEGER NOT NULL, invoice_discount INTEGER NOT NULL, taxable INTEGER NOT NULL,
  cgst INTEGER NOT NULL, sgst INTEGER NOT NULL, igst INTEGER NOT NULL, round_off INTEGER NOT NULL, grand_total INTEGER NOT NULL CHECK (grand_total >= 0),
  company_snapshot TEXT NOT NULL, submission_token TEXT NOT NULL UNIQUE, revision INTEGER NOT NULL DEFAULT 1,
  created_by INTEGER NOT NULL REFERENCES users (id), created_at TEXT NOT NULL, updated_at TEXT NOT NULL, cancelled_at TEXT, cancel_reason TEXT,
  CHECK ((status = 'Draft') = (number IS NULL)),
  CHECK ((status = 'Cancelled') = (cancelled_at IS NOT NULL)),
  CHECK (taxable + cgst + sgst + igst + round_off = grand_total)
) STRICT;
CREATE INDEX invoices_date ON invoices (invoice_date DESC, id DESC);
CREATE INDEX invoices_customer ON invoices (customer_id, invoice_date);

CREATE TABLE invoice_lines (
  id INTEGER PRIMARY KEY, invoice_id INTEGER NOT NULL REFERENCES invoices (id) ON DELETE CASCADE, position INTEGER NOT NULL,
  item_id INTEGER REFERENCES items (id) ON DELETE SET NULL, description TEXT NOT NULL CHECK (length(description) > 0), part_number TEXT NOT NULL,
  material TEXT NOT NULL, thickness INTEGER, length INTEGER, width INTEGER, hsn_sac TEXT NOT NULL, unit TEXT NOT NULL,
  quantity INTEGER NOT NULL CHECK (quantity > 0), rate_paise INTEGER NOT NULL CHECK (rate_paise >= 0), gst_bp INTEGER NOT NULL, discount_bp INTEGER NOT NULL,
  gross INTEGER NOT NULL, discount INTEGER NOT NULL, discount_share INTEGER NOT NULL, taxable INTEGER NOT NULL, tax INTEGER NOT NULL, total INTEGER NOT NULL,
  UNIQUE (invoice_id, position)
) STRICT;

CREATE TABLE invoice_history (
  id INTEGER PRIMARY KEY, invoice_id INTEGER NOT NULL REFERENCES invoices (id) ON DELETE CASCADE, revision INTEGER NOT NULL, snapshot TEXT NOT NULL,
  replaced_by INTEGER NOT NULL REFERENCES users (id), replaced_at TEXT NOT NULL, UNIQUE (invoice_id, revision)
) STRICT;

CREATE TABLE payments (
  id INTEGER PRIMARY KEY, invoice_id INTEGER NOT NULL REFERENCES invoices (id), paid_on TEXT NOT NULL CHECK (paid_on = date(paid_on)),
  amount INTEGER NOT NULL CHECK (amount > 0), method TEXT NOT NULL CHECK (method IN ('Cash', 'Upi', 'Card', 'BankTransfer', 'Cheque')),
  reference TEXT NOT NULL, submission_token TEXT NOT NULL UNIQUE, created_by INTEGER NOT NULL REFERENCES users (id), created_at TEXT NOT NULL,
  voided_at TEXT, void_reason TEXT
) STRICT;
CREATE INDEX payments_invoice ON payments (invoice_id);

CREATE TABLE audit_log (
  id INTEGER PRIMARY KEY, at TEXT NOT NULL, user_id INTEGER, action TEXT NOT NULL, subject TEXT NOT NULL, detail TEXT NOT NULL
) STRICT;

CREATE TRIGGER audit_log_no_update BEFORE UPDATE ON audit_log
BEGIN SELECT RAISE(ABORT, 'The audit log cannot be changed.'); END;
CREATE TRIGGER audit_log_no_delete BEFORE DELETE ON audit_log
BEGIN SELECT RAISE(ABORT, 'The audit log cannot be changed.'); END;
CREATE TRIGGER invoices_keep_issued BEFORE DELETE ON invoices WHEN old.status <> 'Draft'
BEGIN SELECT RAISE(ABORT, 'Issued invoices cannot be deleted.'); END;
CREATE TRIGGER invoices_keep_number BEFORE UPDATE OF number ON invoices WHEN old.number IS NOT NULL AND new.number IS NOT old.number
BEGIN SELECT RAISE(ABORT, 'An issued invoice number cannot be changed.'); END;
