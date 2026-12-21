# Invoxify email verification service

Customers set up nothing for email. The desktop program asks the Invoxify email service for codes, and the service sends them
through a transactional email provider (Brevo at first). This document is for whoever runs that service.

## Architecture

```
Invoxify desktop program (WPF, every customer)
   │  HTTPS, JSON. Sends only: an email address, the purpose, an opaque binding, the typed code.
   ▼
Invoxify email service  (server/Invoxify.OtpService, ASP.NET Core, one small process)
   │  makes the 8-digit codes, stores only keyed hashes, enforces limits, signs receipts
   │  HTTPS, provider API key (server only)
   ▼
Transactional email provider (Brevo; replaceable)
```

- **The desktop program never holds a provider key, an SMTP password or a signing key.** It holds the service address and the
  service's *public* receipt key, both built in at publish time, plus its own installation id and secret (issued by the service
  on first use, stored with Windows DPAPI in `config\messaging.secrets.json`).
- **Business data stays local.** Invoices, customers, items, payments, logins, password hashes and the SQLite database never
  leave the computer. The service sees an email address for as long as a code for it can still be resent (at most 30 minutes),
  then erases it.
- **The service does not trust the desktop, and the desktop does not take "verified" on trust.** The service alone decides
  whether a code is right. A right code earns a *receipt*, signed with the service's private ECDSA P-256 key. The desktop accepts a
  verification only when the receipt's signature is valid and it names this installation, the purpose, the address, and the
  desktop's own verification (the binding), has not expired, and has not been used before (a unique index on `receipt_id`).
  Only then may it activate a login, change a password or save a new email.

## Flows (desktop side unchanged for the user)

| Desktop step | Purpose sent | Then, locally, with a valid receipt |
|---|---|---|
| Administrator adds a person, person verifies email | `registration` | login activated |
| Forgot password: enter email, code, new password | `password-recovery` | password replaced (local hash) |
| Settings › Reset password with codes | `identity-check` | password replaced |
| Settings › Change contact details | `identity-check`, then `email-change` to the new address | new email saved |
| Password changed, contacts changed, recovery requested or approved | notice only | — |

Forgot password stays private about which addresses exist: the desktop asks the service for a code only when the address
belongs to a verified login in its own database, and shows the same screen either way.

## API (version 1)

All requests are `POST` with a JSON body, except the health check. All except registration carry
`Authorization: Bearer {installationId}.{installationSecret}`. Errors are `{ "error": code, "message": sentence, "attemptsLeft"?, "retryAfterSeconds"? }`.

| Endpoint | Body | Success | Notable errors |
|---|---|---|---|
| `/v1/installations` | `{}` | 201 `{ installationId, installationSecret }` | 429 too many from this IP today |
| `/v1/challenges` | `{ purpose, email, binding }` | 202 `{ challengeId, expiresAt, resendAfterSeconds, attemptsLeft, codeLength }` | 400 invalid, 401, 429 cooldown/limits, 502 delivery failed |
| `/v1/challenges/{id}/resend` | `{}` | 202 as above (new code replaces the old) | 404/410 ended, 429 cooldown/limits |
| `/v1/challenges/{id}/verify` | `{ code }` | 200 `{ receipt, expiresAt }` | 400 `incorrect` with `attemptsLeft`, 410 `locked` / `expired` / `used` |
| `/v1/notices` | `{ kind, email }` | 202 | 400, 429, 502 |
| `GET /healthz` | — | 200 `{ status: "ok" }` | 503 database unavailable |

Purposes: `registration`, `password-recovery`, `identity-check`, `email-change`.
Notices: `password-changed`, `contact-details-changed`, `recovery-requested`, `contact-details-replaced`. The service owns the
wording of every email, so it cannot be used to send arbitrary text.

A receipt is `base64url(JSON) "." base64url(ECDSA P-256 SHA-256 signature, IEEE P1363)`, with claims
`typ` (`invoxify.otp-receipt.v1`), `rid` (challenge id), `iid` (installation), `pur`, `eml`, `bnd` (binding), `iat`, `exp` (10 minutes).

## Security rules

| Rule | Where |
|---|---|
| 8 digits from `RandomNumberGenerator.GetInt32` | `Keyed.Code` |
| 5-minute code life; 30-minute challenge life | `OtpEngine.CodeLife`, `ChallengeLife` |
| 5 wrong tries, then the code is locked | `OtpEngine.Verify` |
| 60-second cooldown for a new code (per challenge, and per installation + address + purpose); at most 5 codes per challenge | `RequestAsync`, `ResendAsync` |
| Single use: a verified challenge's code hash and address are erased at once; the desktop records the receipt id once | `Verify`; desktop `otp_codes.receipt_id` unique |
| Codes stored only as HMAC-SHA256 with a server pepper, bound to challenge and send number; compared in constant time | `Keyed.Hash`, `Keyed.Same` |
| Installation secrets stored only as HMAC; addresses and IPs used for limits only as HMAC | `Keyed.Hash` |
| Purpose-bound: a receipt for one purpose is refused for another | desktop `AccountSecurity.Verify` |
| Rate limits: per IP per minute (coarse), codes per address per hour and day, per installation and per IP per hour, registrations per IP per day, notices per address and per installation | `Limits` in `appsettings.json` |
| No code, address, key or secret in responses or logs (logs name challenge ids and outcomes only) | `OtpEngine`, `BrevoEmailProvider` |
| HTTPS only (HTTP refused except `/healthz`); desktop refuses non-HTTPS except `localhost` | `Program.cs`, `ManagedOtpClient.Service` |
| Request bodies limited to 8 KB | `Program.cs` |

What it cannot do: a person with full control of a customer's Windows account and database file can change that local
database directly; no online service prevents that. The receipt protects the program's own flows: nobody can complete a
verification through the program without the emailed code.

## Configuration

Non-secret settings are in `server/Invoxify.OtpService/appsettings.json`. Secrets come only from environment variables (or the
host's secret store, exposed as environment variables):

| Variable | What |
|---|---|
| `Security__Pepper` | base64, 32+ random bytes. Changing it invalidates open codes and all installation secrets (desktops re-register automatically). |
| `Receipts__PrivateKey` | base64 PKCS#8 ECDSA P-256 private key. Its public half is built into the desktop program. |
| `Brevo__ApiKey` | Brevo API key (Transactional permission). |
| `Email__SenderAddress` | e.g. `no-reply@mail.your-domain`, on a domain verified in Brevo. |
| `Hosting__KnownProxies__0` | the reverse proxy's IP, when not on the same machine (loopback is trusted by default). |

Create the pepper and receipt key pair once: `dotnet Invoxify.OtpService.dll generate-secrets`. It prints the two secrets and the
public key. Keep the private key and pepper in a password manager as the backup.

Build the desktop program against the service:

```
dotnet publish src/Billing.App -c Release -r win-x64 --self-contained true \
  -p:InvoxifyEmailServiceUrl=https://otp.your-domain/ -p:InvoxifyEmailReceiptKey=<public key>
```

`build/publish.sh` passes `INVOXIFY_EMAIL_SERVICE_URL` and `INVOXIFY_EMAIL_RECEIPT_KEY` through when they are set. A program built
without them shows "Email verification is not available in this copy" and sends nothing. For development the same two
environment variables at run time override the built-in values (`http://localhost:...` is accepted).

## Provider: Brevo

1. Create a Brevo account for Invoxify (not per customer).
2. Senders, Domains: add a sending domain (a subdomain such as `mail.your-domain` keeps reputation separate), and publish the
   DNS records Brevo shows: its verification code, DKIM, and SPF; add a DMARC record (`p=none` at first, then `quarantine`).
3. Create an API key with Transactional email permission; set it as `Brevo__ApiKey`. If the plan offers IP allow-listing for API
   keys, restrict it to the server's address.
4. Watch Brevo's transactional logs for bounces and blocks.

To change provider, add a class implementing `IEmailProvider` in `server/Invoxify.OtpService/Email/Providers.cs`, choose it in
`Email:Provider`, and keep its key in an environment variable. Nothing in the desktop program changes.

## Hosting

The service is one process with one SQLite file. It needs: HTTPS on a domain, a persistent disk (a few MB), outbound HTTPS to
the provider, and a way to set environment variables.

| Option | Fit | Approximate cost (check current pricing) |
|---|---|---|
| **Small Linux VPS** (Hetzner, DigitalOcean, Lightsail…) with Caddy in front for automatic HTTPS, the service as a systemd unit | Recommended: cheapest, simplest, full control | about US$4–6 a month |
| Container platform with a volume (Fly.io, Railway, Render with a disk) | Less server upkeep; keep exactly one instance, since SQLite is a single file | about US$5–10 a month |
| Azure App Service / AWS App Runner | Managed; more setup; SQLite needs persistent storage (App Service `/home`) | about US$13+ a month |

Do not run more than one instance against the same database file. If you ever need more, move the store to PostgreSQL first.

Email: Brevo's free plan has a daily cap (around 300 emails a day at the time of writing); paid plans are priced by monthly
volume. Each verification is one to a few emails, so a small installed base fits the free or lowest plan.

Domain: one domain (or subdomain) for the API, such as `otp.your-domain`, and one for sending, such as `mail.your-domain`.

### Example: VPS with Caddy

```
# on the server, as a non-root user, with the .NET 10 ASP.NET Core runtime installed
dotnet publish server/Invoxify.OtpService -c Release -o /opt/invoxify-otp
# /etc/systemd/system/invoxify-otp.service
[Service]
WorkingDirectory=/var/lib/invoxify-otp
ExecStart=/usr/bin/dotnet /opt/invoxify-otp/Invoxify.OtpService.dll --urls http://127.0.0.1:5080
EnvironmentFile=/etc/invoxify-otp.env      # the secrets above, mode 600, owned by root
User=invoxify-otp
Restart=always
# /etc/caddy/Caddyfile
otp.your-domain {
  reverse_proxy 127.0.0.1:5080
}
```

The service trusts `X-Forwarded-For` and `X-Forwarded-Proto` only from loopback by default, which matches Caddy on the same host.

## Storage

`data/otp.db` (path set by `Storage:Database`), SQLite in WAL mode:

- `installations`: id, HMAC of the secret, created and last seen, disabled.
- `challenges`: id, installation, purpose, HMAC of the address, binding, HMAC of the current code, times, tries, sends, state.
  The plain address is kept only while a code can be resent; housekeeping erases addresses and code hashes after 30 minutes
  and deletes rows after 7 days.
- `events`: counters for the limits (kind, HMAC key, time), deleted after 2 days.

To block an installation: `UPDATE installations SET disabled_at = strftime('%s','now') WHERE id = '...';`

## Monitoring

- `GET /healthz` from an uptime monitor (UptimeRobot, Better Stack, or the host's own) every few minutes.
- Logs (journalctl, or the platform's log view): watch for `Brevo refused a message` (bad key, unverified sender, quota),
  `was not delivered`, and spikes of 429s.
- Brevo dashboard: delivery, bounces, blocks, quota.

## Backup and recovery

- The database holds only short-lived codes and counters. Losing it costs nothing but open codes: desktops register again
  automatically (a 401 makes them register once more). A nightly copy (`sqlite3 otp.db ".backup otp-backup.db"`) is enough.
- What must be backed up are the **secrets**: the pepper, the receipt private key and the Brevo key, in a password manager.
  Losing the receipt private key means building and shipping new desktop programs with a new public key.
- Key rotation: create a new key pair, ship a desktop release carrying the new public key, then switch the server. (Only one
  receipt key is accepted by a given desktop build.)

## Deployment and maintenance

1. Buy or pick the domain; create `otp.` and `mail.` subdomains.
2. Brevo: account, sending domain, DNS records, API key.
3. Server: runtime, service user, `/etc/invoxify-otp.env`, systemd unit, Caddy. Run `generate-secrets` once.
4. Check `https://otp.your-domain/healthz`.
5. Publish the desktop program with the service URL and public key; test with a real address.
6. Monthly: apply OS and .NET security updates (`apt upgrade`, then restart the service); glance at logs and Brevo stats.
7. On a .NET or package update: rebuild, copy, restart. The service has no database migrations to run: it creates its tables if missing.

Local development: `ASPNETCORE_ENVIRONMENT=Development`, set `Security__Pepper` and `Receipts__PrivateKey`, run the service
(`dotnet run --project server/Invoxify.OtpService --urls http://localhost:5080`); emails are written to `data/dev-mail` instead
of being sent. Point the desktop program at it with `INVOXIFY_EMAIL_SERVICE_URL=http://localhost:5080/` and
`INVOXIFY_EMAIL_RECEIPT_KEY=<public key>`.
