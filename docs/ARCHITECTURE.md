# Architecture

GST Billing is a Windows desktop program in C# with WPF on .NET 10, with its own SQLite database.

## Parts

| Project | Responsibility | May use |
|---|---|---|
| `Billing.Core` | Tax, discounts, numbering, money, validation, passwords, permissions | Nothing else |
| `Billing.Data` | SQLite database, saving, login, backup and restore | Core |
| `Billing.Documents` | Invoice page for preview, PDF and print, drawn once for all three | Core |
| `Billing.App` | Windows screens | All |

Screens never contain tax rules or SQL. Permissions are checked in `Billing.Data`, so hiding a button is never the only protection.

## Where data lives

`database`, `config`, `invoices`, `backups` and `logs` sit in one data folder:

- while developing: the project folder, marked by the file `gst-billing.root`
- in a copy moved elsewhere: the program's own folder

The program looks for that marker only in its own folder and the three folders above it. The marker keeps your live data outside `dist`, so rebuilding the program cannot erase it.

## Start-up checks, in order

1. Another copy already running: bring that one forward and stop. If it is still closing, wait for it.
2. Data folder inside a protected location of the old software: refuse to start.
3. Database file present: read its ownership mark **without opening it as a database**. Refuse a file that is not ours. If it is ours but of an earlier format, back it up, then upgrade it.
4. Database missing although this installation had one: say so and offer to restore. Never silently start empty.
5. Nothing present: first-run setup.

## Database rules

| Subject | Rule |
|---|---|
| Money | Whole paise |
| Quantity and size | Whole thousandths |
| GST and discount rates | Hundredths of a percent |
| Invoice date | Plain calendar date, never converted between time zones |
| Saving | One transaction, flushed to disk before success is reported |
| Invoices | Only the newest of a series can be deleted, with its payments and its own PDF, and its number is used again, so the numbers have no gap. The database refuses any other deletion of an issued invoice: the program must first write a permit for that invoice in the same transaction (format 2). Older invoices are cancelled instead: they keep their number and record, and lose their PDF. The audit log records every deletion. |
| Drafts | Have no number, so an abandoned draft leaves no gap. Not counted as sales. Can be deleted. |
| Item description on a bill | Stored in the line's description after a line break: first line the item name, then the description. No new column. |
| Price on a bill | Copied from the item when chosen and changed for that bill only. Only the Items page changes an item's saved price. |
| Invoice PDF | Always `invoices\<financial year>\<number>.pdf`, worked out from the number and date, never stored. Removed only after checking it is a `.pdf` directly inside a year folder of this program's own invoices folder, with no links in the path. |
| Edits | The earlier version is kept in `invoice_history` |
| Two edits at once | The second is refused instead of overwriting the first |
| Double click on Save | Creates one invoice |

## Tables

Format 1: `schema_info`, `company`, `settings`, `users`, `customers`, `categories`, `items`, `invoices`, `invoice_lines`, `invoice_history`, `number_series`, `payments`, `audit_log`

Format 2 adds `invoice_delete_permit` and changes the trigger that guards issued invoices (`Schema/v2.sql`). On start, a database of format 1 is backed up (kind "Before an upgrade"), then upgraded in one transaction. A backup of format 1 is upgraded as it is restored; the backup file itself is not changed.

Quotations, delivery challans and stock are left out, as you decided. Suppliers and purchases are not built and await your decision.

## Email verification (formats 3 and 5)

Codes are made, emailed and checked by the Invoxify email service (`server/Invoxify.OtpService`); see [EMAIL_SERVICE.md](EMAIL_SERVICE.md).
The desktop program never sees a code and holds no email credentials.

| Subject | Rule |
|---|---|
| Codes | 8 digits from the service's secure random source, stored there only as a keyed hash. Never logged, never sent to the desktop. |
| Life | 5 minutes, one use, 5 wrong tries, then it stops working (enforced by the service) |
| New code | 60 seconds after the last at the earliest; it ends the earlier code. At most 6 per login per hour and 6 verifications per login per hour here, plus the service's own limits per address, installation and network. |
| Verification | One email code. The screen holds a random 256-bit token; only its SHA-256 is stored. It lasts 15 minutes and is used once. A code for one purpose never completes another. |
| Receipt | A right code earns a receipt signed by the service (ECDSA P-256). It counts only if its signature checks against the public key built into the program and it names this installation, the purpose, the address and this verification, is unexpired, and was not used before (`otp_codes.receipt_id` is unique). |
| Sign-in | A login with an unverified email gets no session, even with the right password, until the email code is verified. Existing logins with no email can sign in to add one; any email they add must be verified. |
| Contact change | Current email is verified first, then a new email; it is saved only after its code is verified. Mobile is contact information and has no verification state. Earlier verified email addresses are told. |
| Recovery | A request changes nothing. Only another administrator can approve it, with a recorded identity check. The new email is saved unverified and must be verified before sign-in. A mobile number remains optional contact information. |
| Sending | The service address and public receipt key are built in at publish time. The installation's own service id and secret are kept with Windows DPAPI in `config\messaging.secrets.json`. Only the email address, purpose and an opaque binding leave the computer. |
| Audit | Codes sent or not, wrong codes, verifications, refused receipts, resets, contact changes and recovery decisions, with masked email addresses and never a code |

Tables: `otp_flows`, `otp_codes`, `recovery_requests`, and `email`, `mobile`, `email_verified_at`, `mobile_verified_at`, `awaiting_verification` on `users` (`Schema/v3.sql`). Format 5 (`Schema/v5.sql`) only adds `challenge_id` and `receipt_id` to `otp_codes`, with a unique index on `receipt_id`, and closes codes left open by the earlier program. Nothing is removed; logins and password hashes are unchanged.

Password recovery starts from the registered email address, sends only a purpose-specific email code, and changes the password only after that code is consumed. OTPs are single-use and purpose-bound; changing a password closes unfinished flows for that user. Password recovery, administrator password reset, account disable/delete, role changes, and administrator-assisted account recovery invalidate the affected login's in-process session handles. This desktop application has no persistent server session store; sign-in sessions exist only in the running application process. Administrator-assisted account recovery requires an independent identity check and a second administrator's approval; the replacement email must still be verified before sign-in.

## Invoice numbers

A series has a prefix, an optional financial year and a counter, for example `INV-01`, or `INV/26-27/01` with the year. GST law allows at most 16 characters: letters, digits, `-` and `/`. The program enforces this. The prefix and the starting number are set by you.

## Roles

| | Administrator | Billing | View only |
|---|---|---|---|
| View invoices and customers | Yes | Yes | Yes |
| Create and edit invoices, record payments | Yes | Yes | No |
| Manage customers and items | Yes | Yes | No |
| Cancel invoices | Yes | No | No |
| Reports | Yes | No | No |
| Users, company details, backup and restore | Yes | No | No |

Administrators can add Administrator or Billing (User) logins through the screens. The View only role exists in the rules but is not offered there.

## Passwords

Passwords are stored as PBKDF2-SHA256 hashes with 600,000 rounds. Five wrong attempts lock the login for one minute, and longer after that. At setup the administrator receives a recovery code, shown once.

## Backups

Made automatically once a day at start, refreshed on closing so that it holds the whole day, and kept for 30 days. Also made by hand at any time.

A backup is one file containing the database and a description with its fingerprint. Restore checks the fingerprint, the ownership mark and the database's internal integrity, takes a safety backup, and only then replaces the file. PDFs are not included, because every invoice can produce its PDF again.
