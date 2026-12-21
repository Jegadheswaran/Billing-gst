using System.Net;

namespace Invoxify.OtpService.Email;

/// <summary>
/// Every email the service sends. The wording is fixed here: a desktop program chooses only which notice and to whom,
/// never the text, so the service cannot be used to send arbitrary mail.
/// </summary>
public static class Templates
{
    public static EmailMessage Code(string product, string to, Purpose purpose, string code)
    {
        var why = purpose switch
        {
            Purpose.Registration => "verify your new login",
            Purpose.PasswordRecovery => "reset your password",
            Purpose.IdentityCheck => "confirm it is you",
            _ => "verify your new email address",
        };
        var text = $"{code} is your {product} code to {why}. It expires in 5 minutes and works once. Do not share it with anyone. If you did not ask for it, you can ignore this email and tell your administrator.";
        return new EmailMessage(to, $"{product} verification code", text, Html(product, Capital(why), text, code));
    }

    public static EmailMessage ForNotice(string product, string to, Notice notice)
    {
        var (subject, text) = notice switch
        {
            Notice.PasswordChanged => ("Your password was changed",
                $"The password of your {product} login was just changed. If you did not do this, tell your administrator now."),
            Notice.ContactDetailsChanged => ("Your contact details were changed",
                $"The email or mobile contact information of your {product} login was changed. If you did not do this, tell your administrator now."),
            Notice.RecoveryRequested => ("Account recovery was requested",
                $"Someone asked to recover your {product} login and replace its email. If it was not you, tell your administrator now. Nothing changes until an administrator approves it."),
            _ => ("Your contact details were replaced",
                $"An administrator approved a recovery request for your {product} login and replaced its email and mobile number. If you did not ask for this, tell your administrator now."),
        };
        return new EmailMessage(to, $"{product}: {subject}", text, Html(product, subject, text));
    }

    private static string Capital(string text) => char.ToUpperInvariant(text[0]) + text[1..];

    private static string Html(string product, string heading, string text, string? code = null)
    {
        var codeBlock = code is null ? "" :
            $"<div style=\"margin:24px 0;padding:18px;text-align:center;background:#f2f5fb;border-radius:8px;font-size:30px;font-weight:700;letter-spacing:7px;color:#172b4d\">{WebUtility.HtmlEncode(code)}</div>"
            + "<p style=\"font-size:13px;color:#58677a\">This code expires in five minutes. Never share it with anyone.</p>";
        return "<!doctype html><html><body style=\"margin:0;background:#f5f7fa;font-family:Segoe UI,Arial,sans-serif;color:#26364a\">"
            + "<div style=\"max-width:560px;margin:32px auto;padding:28px;background:#fff;border:1px solid #e2e7ef;border-radius:12px\">"
            + $"<div style=\"color:#172b4d;font-size:20px;font-weight:700\">{WebUtility.HtmlEncode(product)}</div>"
            + "<div style=\"height:3px;background:#d5a93a;margin:16px 0 22px\"></div>"
            + $"<h2 style=\"font-size:20px\">{WebUtility.HtmlEncode(heading)}</h2><p style=\"line-height:1.6\">{WebUtility.HtmlEncode(text)}</p>{codeBlock}"
            + "</div></body></html>";
    }
}

/// <summary>Security notices a desktop program may ask for.</summary>
public enum Notice { PasswordChanged, ContactDetailsChanged, RecoveryRequested, ContactDetailsReplaced }
