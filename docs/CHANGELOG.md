# Changelog

## Unreleased — Invoxify email service

- Email codes and security notices now go through the Invoxify email service. Customers no longer enter SMTP hosts, Gmail App Passwords or any provider details; the email settings form is replaced by a "Managed by Invoxify" status.
- The service (`server/Invoxify.OtpService`) makes, sends (Brevo) and checks the codes, and returns a signed receipt; the program accepts a verification only with a valid, unused receipt for this installation, purpose, address and verification.
- Database format 5 adds two columns and an index to `otp_codes` (backed up first, nothing removed).

## Unreleased — email verification and SMTP

- Added SMTP host, port, STARTTLS, username and sender configuration in email settings; changing SMTP usernames requires entering credentials again.
- Improved safe SMTP diagnostics for Gmail credential rejection, TLS, sender/recipient, DNS, connection and timeout failures. SMTP secrets are redacted from displayed failure text.
- Added branded plain-text and HTML alternatives for email codes and security notices.
- Password recovery now starts with the registered email address. Existing purpose-specific OTP security and account recovery records remain in place.
- Gmail setup guidance now explains 2-Step Verification and App Password requirements.

## 0.1.0

First version of GST Billing, a Windows desktop program for GST invoices.

- Invoices with automatic numbering (for example INV-01), GST split into CGST and SGST or IGST by state, discounts, and PDF, preview and print.
- Drafts, editing with a kept history, deleting the newest invoice of a series, and cancelling older ones.
- Customers, items (goods and services, with HSN/SAC, GST rate and unit), and payments, including part-payments and outstanding balances.
- Dashboard and reports.
- Its own SQLite database, daily backups, backup before every upgrade, and restore.
- Logins with Admin or User access. Deleting a login keeps every invoice and payment it made.
- Email-only verification with 8-digit codes, password reset, contact changes, and administrator-reviewed account recovery. Mobile numbers are optional contact information.
- Email by Gmail or any SMTP server, or by a configured HTTPS email provider.
