# Email and SMS setup

**Easiest:** an administrator fills in Settings › Security and account › Email and SMS service, then sends a test email and a test SMS from there. The Gmail app password and the MSG91 key are encrypted for the Windows user. The rest of this page describes the file behind that form, for other providers.

Verification codes, password notices and recovery notices are sent by email and SMS. Until both are set up, nothing can be verified: new logins cannot be activated and "Forgot password" with codes does not work. Existing logins still sign in with their password.

## Where the settings live

`config\messaging.json` in the program's data folder (the folder with `gst-billing.root`; next to `database` and `backups`). The program reads it on every send, so changes apply without a restart. Settings › Security and account shows whether each channel is ready.

The file holds **no passwords or keys**. It names Windows environment variables that hold them. Set those for your Windows user:

```powershell
[Environment]::SetEnvironmentVariable('BILLING_SMTP_PASSWORD', '<your SMTP or app password>', 'User')
```

```powershell
[Environment]::SetEnvironmentVariable('BILLING_SMS_KEY', '<your SMS provider key>', 'User')
```

Restart the program after setting them.

## Example file

Copy `docs\messaging.example.json` to `config\messaging.json` and fill it in.

### Email by SMTP

Works with any SMTP relay: Gmail or Google Workspace (with an app password), Zoho Mail, Microsoft 365, or the SMTP relay of a transactional service such as Brevo, Amazon SES, SendGrid or Mailgun.

| Field | Meaning |
|---|---|
| `provider` | `Smtp` |
| `host`, `port` | The SMTP server, usually port 587 |
| `useTls` | `true` for STARTTLS (port 587) |
| `username` | The SMTP login |
| `passwordVariable` | The environment variable with the SMTP password, `BILLING_SMTP_PASSWORD` by default |
| `from`, `fromName` | The sender address and name |

### Email by a web request

For a transactional service's HTTP API: `"provider": "Http"` and an `http` section, in the same form as for SMS below. Use `{to}`, `{subject}` and `{text}`.

### SMS by a web request

Indian SMS needs DLT registration: a registered sender ID and approved message templates, done through your provider. The `http` section describes the provider's API request:

| Field | Meaning |
|---|---|
| `url` | The provider's https address |
| `method` | `POST` or `GET` |
| `headers` | Request headers, such as the key |
| `contentType` | `application/json` or `application/x-www-form-urlencoded` |
| `body` | The request body |
| `secretVariable` | The environment variable with the provider key |
| `successContains` | Text the provider's reply must contain to count as accepted |

Placeholders replaced in the address, headers and body: `{to}` (+91 and 10 digits), `{mobile10}` (10 digits), `{mobile91}` (91 and 10 digits), `{code}` (the 8-digit code), `{text}` (the full message), `{subject}`, `{secret}` (the key). Values are escaped for JSON in a JSON body, and for URLs elsewhere.

The example shows the shape of an MSG91 "flow" request. **Check it against your provider's current API documentation**: field names and addresses differ between providers and change over time.

## What "sent" means

A code counts as sent only when the provider accepted the request: SMTP accepted the message, or the web service answered with success (and with `successContains`, if set). The screen says "accepted by the mail service" or "accepted by the SMS service". Providers do not report final delivery to a desktop program. A failure is shown on screen, the code is cancelled at once, and the audit log records it. Codes are never written to the log or the database.

## Notices by SMS

Codes use the `http` template. Password-change and contact-change notices need a second template that takes the whole text: add `noticeHttp` to the `sms` section, in the same form, with `{text}` in place of `{code}` and your notice template's ID. Without it, notices go by email only, and the audit log records that the SMS notice was not sent.

## This installation: Gmail and MSG91

`config\messaging.json` is filled in for Gmail and MSG91. Still to do:

1. In the file, replace `YOUR-ADDRESS@gmail.com` (twice) with the Gmail address that sends the codes, and `YOUR_MSG91_TEMPLATE_ID` with your DLT-approved MSG91 template ID. The template's variable must be named `otp` (`##otp##`), or change `"otp"` in the body to its name.
2. Turn on 2-Step Verification for that Google account and create an app password at https://myaccount.google.com/apppasswords. A normal Gmail password does not work.
3. Set the app password and the MSG91 auth key for your Windows user, then restart the program:

```powershell
[Environment]::SetEnvironmentVariable('BILLING_SMTP_PASSWORD', '<16-letter Gmail app password>', 'User')
```

```powershell
[Environment]::SetEnvironmentVariable('BILLING_SMS_KEY', '<MSG91 auth key>', 'User')
```

Gmail limits how many messages an account sends per day (about 500 for a personal account), which is far above what codes for a few logins need.
