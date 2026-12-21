# GST Billing

A Windows desktop program for small and medium businesses in India to make GST invoices and keep their records. It runs on its own, with its own database on the computer: no browser or server is needed. Internet access is needed to send email verification and recovery codes.

## What it does

- **Invoices:** GST-correct invoices with CGST/SGST or IGST by place of supply, HSN/SAC, discounts, amount in words, and PDF, preview and print. Automatic numbering, drafts, edits with history, and cancellation.
- **Customers and items:** searchable lists of customers and of the goods and services you sell, with GST rates and units.
- **Payments:** full and part payments, and what each customer still owes.
- **Dashboard and reports:** sales, tax and outstanding amounts by period.
- **Safety:** daily backups, a backup before every upgrade, and restore.
- **Logins:** Admin or User access for each person, with email verification codes, password reset and account recovery. Mobile numbers are optional contact information.

Each business enters its own name, address, GSTIN, bank details and logo when it sets the program up.

## Build

See [docs/BUILD_INSTRUCTIONS.md](docs/BUILD_INSTRUCTIONS.md). In short: put the .NET 10 SDK in `.tools\dotnet`, then run `bash build/publish.sh` in Git Bash. The program is `build\publish\GstBilling.exe`.

## Documentation

- [Architecture](docs/ARCHITECTURE.md)
- [Design system](docs/DESIGN_SYSTEM.md)
- [Email setup](docs/MESSAGING_SETUP.md)
- [Changelog](docs/CHANGELOG.md)

Gmail requires a Google App Password for SMTP (not the normal account password). See the email setup guide for configuration and troubleshooting.
