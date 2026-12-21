# Email verification

Invoxify sends login verification codes, password recovery codes and security notices by email, through the Invoxify email
service. **There is nothing to set up:** no SMTP server, Gmail App Password, sender address or email provider.

A login with an email address cannot be used until that email has been verified. Mobile numbers are optional contact
information and are not used for verification.

## For people using Invoxify

1. Enter your registered email address (for example, on **Forgot password**).
2. Ask for a code.
3. Open the email from Invoxify and type the 8-digit code. It works once and expires after five minutes.
4. Set your new password.

Settings › Security and account › **Email verification** shows "Managed by Invoxify". If it says "Not available", the copy of
the program was built without the service address: contact Invoxify support.

The computer needs internet access to send and check codes. Everything else, invoices, customers, items, payments, logins and
passwords, stays on this computer. Only the address a code goes to is sent to the service.

## Upgrading from a version with email settings

The earlier `config\messaging.json` and any saved SMTP password in `config\messaging.secrets.json` are no longer used. They are
left in place untouched; an administrator may delete `config\messaging.json`. Codes that were open during the upgrade stop
working: ask for a new one.

## For the people who run the service

See [EMAIL_SERVICE.md](EMAIL_SERVICE.md).
