# Changelog

## 0.1.0

First version of GST Billing, a Windows desktop program for GST invoices.

- Invoices with automatic numbering (for example INV-01), GST split into CGST and SGST or IGST by state, discounts, and PDF, preview and print.
- Drafts, editing with a kept history, deleting the newest invoice of a series, and cancelling older ones.
- Customers, items (goods and services, with HSN/SAC, GST rate and unit), and payments, including part-payments and outstanding balances.
- Dashboard and reports.
- Its own SQLite database, daily backups, backup before every upgrade, and restore.
- Logins with Admin or User access. Deleting a login keeps every invoice and payment it made.
- Email and mobile verification with 8-digit codes, password reset with both codes, contact changes, and administrator-reviewed account recovery.
- Email by Gmail or any SMTP server, SMS by MSG91 or any web-request provider, set up in the program.
