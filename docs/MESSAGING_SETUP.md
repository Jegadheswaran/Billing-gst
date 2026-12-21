# Email setup

Invoxify sends login verification codes, password recovery codes, and security notices by email. A login with an email address cannot be used until that email has been verified. Mobile numbers are optional contact information and are not used for verification or message delivery.

## Gmail quick setup

1. Sign in to the Google account that will send the messages and enable 2-Step Verification.
2. Create an App Password for that same account at [Google App Passwords](https://myaccount.google.com/apppasswords). Google may hide this option for managed accounts or accounts that do not meet its requirements.
3. In Invoxify, open **Settings → Security and account**. Enter `smtp.gmail.com`, port `587`, enable STARTTLS, and use the complete Gmail address as the SMTP username. The sender address must be that account or a sender alias authorized by Google.
4. Enter the App Password (spaces shown by Google may be omitted), save, then send a test email. Saving only stores settings; it does not confirm that Google accepts them.

An ordinary Google account password is not accepted for Gmail SMTP. If Gmail reports `535 5.7.8`, confirm that the SMTP username and App Password belong to the same account, then create and save a new App Password. Workspace administrators may restrict App Passwords.

## Where settings live

Email settings are stored in `config\messaging.json` in the program's own data folder (the folder with `gst-billing.root`; next to `database` and `backups`). The program reads the file on every send. It contains no password or key.

SMTP passwords are read first from the application secret store, then from the named environment variable or Windows environment variables. The default name is `BILLING_SMTP_PASSWORD`. In the settings screen, the password is encrypted with Windows DPAPI for the current Windows user in `config\messaging.secrets.json`; the settings file contains only the variable name. Re-enter it in Settings if the secret file was made by another Windows account, is unavailable, or the provider rejected a revoked/incorrect password. Saving a new password replaces the stored value.

```powershell
[Environment]::SetEnvironmentVariable('BILLING_SMTP_PASSWORD', '<your SMTP or app password>', 'User')
```

Restart the program after setting a Windows environment variable.

## Example file

Copy `docs\messaging.example.json` to `config\messaging.json` and fill in the email provider settings. Never put a password or API key in this file.

### Email by SMTP

Use SMTP with STARTTLS or the SMTP settings supplied by your email provider. Gmail uses `smtp.gmail.com`, port `587`, STARTTLS, the complete Gmail address, and an App Password. The username and sender address must be authorized by the provider. A test email reports whether the provider accepts a message; it cannot confirm final delivery.

| Field | Meaning |
|---|---|
| `provider` | `Smtp` |
| `host`, `port` | The SMTP server and port, usually 587 |
| `useTls` | `true` for STARTTLS |
| `username` | The SMTP login, normally the complete email address |
| `passwordVariable` | Name used to retrieve the password; defaults to `BILLING_SMTP_PASSWORD` (the settings screen uses the DPAPI secret store) |
| `from`, `fromName` | Sender address and optional display name |

### Email by a web request

A transactional email provider can be used with `"provider": "Http"` and an `http` section under `email`. The request template supports `{to}`, `{subject}`, `{text}`, `{html}`, `{code}` and `{secret}`. The optional `secretVariable` names an environment variable or encrypted secret-store entry. Request data is escaped for the configured content type. The provider must use HTTPS.

## What accepted means

A code counts as sent when SMTP or the HTTPS provider accepts the message. The provider may not report final delivery. A send failure is shown, the code is cancelled, and the audit log records the failure. Codes and secrets are never written to logs.

Common SMTP diagnostics identify the failing stage. `535 5.7.8` means credentials were rejected; check the exact account and password, especially Gmail App Password ownership. A STARTTLS or certificate error means the secure connection failed before authentication. Sender rejection requires an authorized sender address; recipient rejection requires checking the destination and provider policy. DNS, connection, timeout and throttling messages indicate their respective network/provider conditions.

## Existing settings

Older `messaging.json` files may contain an obsolete `sms` section. The application ignores that unknown field and continues to use the `email` section. Saving settings removes obsolete fields from the JSON it writes. Old SMS credentials are not read or deleted. The application does not change Windows environment variables. Email verification, password recovery and email changes use purpose-specific, single-use codes; administrator-assisted recovery remains separately audited and does not bypass verification of the replacement email.
