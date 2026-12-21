using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Mail;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Billing.Core;

namespace Billing.Data;

/// <summary>What is sent by the configured email service.</summary>
public sealed record OutgoingMessage(string Subject, string Text, string? Code = null, string? Html = null);

/// <summary>Sending failed, or was not accepted. Its message never contains a code.</summary>
public sealed class DeliveryException(string message) : BillingException(message);

/// <summary>Sends email. Success means the provider accepted the message; providers do not report delivery to a desktop program.</summary>
public interface IMessenger
{
    /// <summary>Whether email has been set up, and if not, why.</summary>
    string? WhyNotReady(Channel channel);

    /// <exception cref="DeliveryException">Not set up, refused, or not reached.</exception>
    void Send(Channel channel, string destination, OutgoingMessage message);
}

/// <summary>
/// Reads <c>config\messaging.json</c> in the data folder on every send, so a change applies without restarting.
/// The file holds no passwords or keys: it names the environment variables that do.
/// </summary>
public sealed class ConfiguredMessenger(string file) : IMessenger
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, Converters = { new JsonStringEnumConverter() } };

    public string File => file;

    /// <summary>The program's own encrypted store of passwords and keys, looked in before the environment variables.</summary>
    public static Func<string, string?>? SecretStore { get; set; }

    /// <summary>The settings as saved, or null when there are none yet.</summary>
    public MessagingSettings? Current() => System.IO.File.Exists(file) ? Read() : null;

    /// <summary>Saves the settings. Passwords and keys are never written here.</summary>
    public void Save(MessagingSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temporary = file + ".tmp";
        System.IO.File.WriteAllText(temporary, JsonSerializer.Serialize(settings, new JsonSerializerOptions(Options) { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull }));
        System.IO.File.Move(temporary, file, overwrite: true);
    }

    public string? WhyNotReady(Channel channel)
    {
        try { return Problem(channel, Read()); }
        catch (DeliveryException problem) { return problem.Message; }
    }

    public void Send(Channel channel, string destination, OutgoingMessage message)
    {
        if (channel != Channel.Email) throw new DeliveryException("Only email delivery is supported.");
        var settings = Read();
        if (Problem(channel, settings) is { } problem) throw new DeliveryException(problem);
        var email = settings.Email!;
        if (email.Provider == EmailProvider.Smtp) SendSmtp(email, destination, message);
        else SendHttp(email.Http!, "email", destination, message);
    }

    private MessagingSettings Read()
    {
        if (!System.IO.File.Exists(file)) throw new DeliveryException("Email is not set up yet. An administrator can set it up in Settings › Security and account.");
        try { return JsonSerializer.Deserialize<MessagingSettings>(System.IO.File.ReadAllText(file), Options) ?? new MessagingSettings(); }
        catch (JsonException problem) { throw new DeliveryException($"{file} cannot be read: {problem.Message}"); }
    }

    private static string? Problem(Channel channel, MessagingSettings settings)
    {
        if (channel == Channel.Email)
        {
            if (settings.Email is not { } email) return "Email is not set up. Add an \"email\" section to the messaging settings.";
            if (email.Provider == EmailProvider.Smtp)
            {
                if (string.IsNullOrWhiteSpace(email.Host) || string.IsNullOrWhiteSpace(email.From)) return "Email is not set up: the SMTP host and the From address are needed.";
                if (Placeholder(email.From) || Placeholder(email.Username)) return "Email is not set up: enter the Gmail address in Settings › Security and account.";
                if (!string.IsNullOrWhiteSpace(email.Username) && Secret(email.PasswordVariable) is null)
                    return "Email is not set up: the email password has not been entered. Enter it in Settings › Security and account.";
                return null;
            }
            return email.Http is null ? "Email is not set up: the \"http\" section for the email service is missing." : HttpProblem(email.Http, "Email");
        }
        throw new DeliveryException("Only email delivery is supported.");
    }

    /// <summary>A value from the example file that was not filled in.</summary>
    private static bool Placeholder(string? value) => value?.Contains("YOUR", StringComparison.Ordinal) == true;

    private static string? HttpProblem(HttpTemplate x, string name)
    {
        if (Placeholder(x.Url) || Placeholder(x.Body)) return $"{name} is not set up: enter the template ID in Settings › Security and account.";
        if (!Uri.TryCreate(x.Url, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps) return $"{name} is not set up: the service address must start with https://.";
        if (!string.IsNullOrWhiteSpace(x.SecretVariable) && Secret(x.SecretVariable) is null) return $"{name} is not set up: the service key has not been entered. Enter it in Settings › Security and account.";
        return null;
    }

    /// <summary>From the program's encrypted store, then an environment variable of this process, the Windows user or the computer. Never from the settings file.</summary>
    private static string? Secret(string? variable)
    {
        if (string.IsNullOrWhiteSpace(variable)) return null;
        if (SecretStore?.Invoke(variable) is { Length: > 0 } stored) return stored;
        foreach (var target in new[] { EnvironmentVariableTarget.Process, EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine })
            if (Environment.GetEnvironmentVariable(variable, target) is { Length: > 0 } value) return value;
        return null;
    }

    /// <summary>
    /// Sends one email by SMTP, step by step: connect, secure the connection, sign in, send. A refusal names the step and
    /// quotes the mail server's answer, so the cause is known instead of guessed. The password goes only over the secured
    /// connection, and is never logged or shown.
    /// </summary>
    private static void SendSmtp(EmailSettings x, string to, OutgoingMessage message)
    {
        var host = x.Host!;
        var port = x.Port ?? 587;
        var step = "connecting to " + host;
        string? password = null;
        string? authPayload = null;
        try
        {
            using var tcp = new System.Net.Sockets.TcpClient { ReceiveTimeout = 30_000, SendTimeout = 30_000 };
            if (!tcp.ConnectAsync(host, port).Wait(20_000)) throw new TimeoutException("No answer in 20 seconds.");
            Stream stream = tcp.GetStream();
            if (port == 465) stream = Secure(stream, host); // port 465 is secured from the start; 587 asks first
            var smtp = new SmtpTalk(stream);
            smtp.Expect(220);
            step = "greeting the mail server";
            var features = smtp.Command("EHLO gst-billing", 250);
            if (port != 465 && (x.UseTls ?? true))
            {
                step = "securing the connection";
                if (!features.Contains("STARTTLS", StringComparison.OrdinalIgnoreCase)) throw new SmtpRefusal("The mail server does not offer a secure connection.");
                smtp.Command("STARTTLS", 220);
                smtp = new SmtpTalk(Secure(stream, host));
                features = smtp.Command("EHLO gst-billing", 250);
            }
            if (!string.IsNullOrWhiteSpace(x.Username))
            {
                step = "signing in";
                if (!(stream is System.Net.Security.SslStream || smtp.Secured)) throw new SmtpRefusal("Signing in needs a secure connection.");
                password = Secret(x.PasswordVariable) ?? throw new SmtpRefusal("No password is saved.");
                authPayload = Convert.ToBase64String(Encoding.UTF8.GetBytes("\0" + x.Username + "\0" + password));
                smtp.Command("AUTH PLAIN " + authPayload, 235); // never logged or shown
            }
            step = "checking the sender address";
            smtp.Command($"MAIL FROM:<{x.From}>", 250);
            step = "checking the recipient address";
            smtp.Command($"RCPT TO:<{to}>", 250, 251);
            step = "starting the email content transfer";
            smtp.Command("DATA", 354);
            step = "sending the email content";
            smtp.Command(Compose(x, to, message) + "\r\n.", 250);
            try { smtp.Command("QUIT", 221); } catch (Exception problem) when (problem is IOException or SmtpRefusal) { } // already accepted
        }
        catch (Exception problem) when (problem is SmtpRefusal or IOException or System.Net.Sockets.SocketException or TimeoutException
            or System.Security.Authentication.AuthenticationException or AggregateException or InvalidOperationException)
        {
            var cause = problem is AggregateException { InnerException: { } inner } ? inner : problem;
            var reason = cause.Message;
            var safe = Clean(reason, password, authPayload);
            throw new DeliveryException($"The email could not be sent while {step}: {safe}{Advice(host, step, safe, cause)}");
        }
    }

    private static System.Net.Security.SslStream Secure(Stream stream, string host)
    {
        var ssl = new System.Net.Security.SslStream(stream, leaveInnerStreamOpen: false); // the certificate must be valid for host
        ssl.AuthenticateAsClient(host);
        return ssl;
    }

    private static string Advice(string host, string step, string reason, Exception problem)
    {
        bool Has(string words) => reason.Contains(words, StringComparison.OrdinalIgnoreCase);
        if (Has("5.7.8") || Has("BadCredentials") || Has("not accepted"))
            return host.Equals("smtp.gmail.com", StringComparison.OrdinalIgnoreCase)
                ? " Gmail rejected the credentials. Confirm the username is the intended complete Gmail address, then create a new App Password for that same account at myaccount.google.com/apppasswords and save it here. An ordinary Gmail password will not work."
                : " Check the SMTP username and password, then save the provider's current SMTP credentials.";
        if (Has("5.7.9") || Has("5.7.14") || Has("WebLogin") || Has("InvalidSecondFactor"))
            return " Google wants the account checked: sign in to this Gmail account in a browser, confirm any security alert, then try again. An app password needs 2-Step Verification.";
        if (step == "signing in" && Has("closed"))
            return " Google closed the connection at sign-in, which it does when it distrusts the computer's address (often a VPN) or the account is restricted. Check for a security alert in the Gmail account.";
        if (step == "checking the sender address") return " The provider rejected the sender address. Use the authenticated address or a sender alias already authorized by the provider.";
        if (step == "checking the recipient address") return " Check the recipient address and the provider's recipient restrictions.";
        if (step == "securing the connection") return " The server did not complete STARTTLS. Confirm the host, port and encryption setting required by the provider; credentials were not sent.";
        if (Has("421") || Has("450") || Has("451") || Has("454") || Has("4.7.0") || Has("rate limit") || Has("too many"))
            return " The provider may be throttling email. Wait before retrying and check the provider's sending limits.";
        if (problem is System.Security.Authentication.AuthenticationException || Has("certificate"))
            return " The secure TLS connection or certificate validation failed. Check the computer's date, network inspection settings, and provider TLS requirements.";
        if (problem is System.Net.Sockets.SocketException socket && socket.SocketErrorCode == System.Net.Sockets.SocketError.HostNotFound)
            return " The SMTP host could not be found. Check the host name and DNS/network access.";
        if (problem is TimeoutException or TaskCanceledException) return " The SMTP server did not respond in time. Check network access and try again later.";
        if (problem is System.Net.Sockets.SocketException) return " The SMTP server connection failed. Check the host, port, firewall and provider availability.";
        return "";
    }

    /// <summary>A UTF-8 plain text email, with an optional HTML alternative.</summary>
    private static string Compose(EmailSettings x, string to, OutgoingMessage message)
    {
        static string Word(string text) => "=?UTF-8?B?" + Convert.ToBase64String(Encoding.UTF8.GetBytes(text)) + "?=";
        var boundary = "invoxify_" + Guid.NewGuid().ToString("N");
        var body = Convert.ToBase64String(Encoding.UTF8.GetBytes(message.Text.Replace("\r\n", "\n").Replace("\n", "\r\n")), Base64FormattingOptions.InsertLineBreaks);
        var domain = x.From!.Split('@')[^1];
        return string.Join("\r\n",
            $"From: {(string.IsNullOrWhiteSpace(x.FromName) ? "" : Word(x.FromName) + " ")}<{x.From}>",
            $"To: <{to}>",
            $"Subject: {Word(message.Subject)}",
            "Date: " + DateTimeOffset.Now.ToString("ddd, dd MMM yyyy HH:mm:ss ", System.Globalization.CultureInfo.InvariantCulture) + DateTimeOffset.Now.ToString("zzz", System.Globalization.CultureInfo.InvariantCulture).Replace(":", ""),
            $"Message-ID: <{Guid.NewGuid():N}@{domain}>",
            "MIME-Version: 1.0",
            message.Html is null ? "Content-Type: text/plain; charset=utf-8" : $"Content-Type: multipart/alternative; boundary=\"{boundary}\"",
            message.Html is null ? "Content-Transfer-Encoding: base64" : "",
            "",
            message.Html is null ? body : string.Join("\r\n",
                $"--{boundary}", "Content-Type: text/plain; charset=utf-8", "Content-Transfer-Encoding: base64", "", body,
                $"--{boundary}", "Content-Type: text/html; charset=utf-8", "Content-Transfer-Encoding: base64", "",
                Convert.ToBase64String(Encoding.UTF8.GetBytes(message.Html.Replace("\r\n", "\n").Replace("\n", "\r\n")), Base64FormattingOptions.InsertLineBreaks),
                $"--{boundary}--"));
    }

    private sealed class SmtpRefusal(string message) : Exception(message);

    /// <summary>Line-by-line SMTP commands and replies.</summary>
    private sealed class SmtpTalk(Stream stream)
    {
        private readonly StreamReader reader = new(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
        public bool Secured => stream is System.Net.Security.SslStream;

        public string Expect(params int[] codes)
        {
            var lines = new List<string>();
            string line;
            do
            {
                line = reader.ReadLine() ?? throw new IOException("The mail server closed the connection.");
                lines.Add(line);
            } while (line.Length > 3 && line[3] == '-');
            var reply = string.Join(" ", lines.Select(l => l.Length > 4 ? l[4..] : l));
            if (!int.TryParse(line.AsSpan(0, Math.Min(3, line.Length)), out var code) || !codes.Contains(code))
                throw new SmtpRefusal($"the mail server answered {line[..Math.Min(3, line.Length)]} {reply}");
            return reply;
        }

        public string Command(string command, params int[] codes)
        {
            stream.Write(Encoding.UTF8.GetBytes(command + "\r\n"));
            stream.Flush();
            return Expect(codes);
        }
    }

    private static void SendHttp(HttpTemplate x, string name, string to, OutgoingMessage message)
    {
        var json = (x.ContentType ?? "application/json").Contains("json", StringComparison.OrdinalIgnoreCase);
        var secret = Secret(x.SecretVariable) ?? "";
        // Address: each value escaped for a URL. Header: as it is. Body: escaped for JSON, or for a form.
        string Fill(string template, string part)
        {
            var values = new Dictionary<string, string>
            {
                ["{to}"] = to,
                ["{subject}"] = message.Subject, ["{text}"] = message.Text, ["{html}"] = message.Html ?? "", ["{code}"] = message.Code ?? "", ["{secret}"] = secret,
            };
            foreach (var (key, value) in values)
                template = template.Replace(key, part switch
                {
                    "header" => value,
                    "body" when json => JsonEncodedText.Encode(value, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString(),
                    _ => Uri.EscapeDataString(value),
                }, StringComparison.Ordinal);
            return template;
        }
        HttpResponseMessage response;
        string reply;
        try
        {
            using var request = new HttpRequestMessage(new HttpMethod(x.Method ?? "POST"), Fill(x.Url!, "url"));
            foreach (var (header, value) in x.Headers ?? []) request.Headers.TryAddWithoutValidation(header, Fill(value, "header"));
            if (!string.IsNullOrEmpty(x.Body)) request.Content = new StringContent(Fill(x.Body, "body"), Encoding.UTF8, MediaTypeHeaderValue.Parse(x.ContentType ?? "application/json").MediaType!);
            response = Http.Send(request);
            using var reader = new StreamReader(response.Content.ReadAsStream());
            reply = reader.ReadToEnd();
        }
        catch (Exception problem) when (problem is HttpRequestException or TaskCanceledException or IOException or UriFormatException or FormatException)
        {
            var cause = problem is HttpRequestException { InnerException: { } inner } ? inner : problem;
            var detail = cause switch
            {
                TaskCanceledException => "timed out",
                System.Security.Authentication.AuthenticationException => "failed TLS certificate validation",
                System.Net.Sockets.SocketException { SocketErrorCode: System.Net.Sockets.SocketError.HostNotFound } => "could not resolve the provider host",
                System.Net.Sockets.SocketException => "could not connect to the provider",
                UriFormatException or FormatException => "has an invalid endpoint or content type",
                IOException => "ended unexpectedly",
                _ => "could not be reached",
            };
            // Do not include the raw exception: HttpRequestException can include a URL containing {secret} or {code}.
            throw new DeliveryException($"The {name} service request {detail}. Check the HTTPS endpoint and network, then try again.");
        }
        using (response)
        {
            if (!response.IsSuccessStatusCode) throw new DeliveryException($"The {name} service refused the message ({(int)response.StatusCode} {response.ReasonPhrase}).");
            if (!string.IsNullOrEmpty(x.SuccessContains) && !reply.Contains(x.SuccessContains, StringComparison.OrdinalIgnoreCase))
                throw new DeliveryException($"The {name} service did not confirm that it accepted the message.");
        }
    }

    /// <summary>Error text from a provider, shortened. It never holds the code: the code is only in the message body.</summary>
    private static string Clean(string text, params string?[] secrets)
    {
        foreach (var secret in secrets.Where(s => !string.IsNullOrEmpty(s))) text = text.Replace(secret!, "[redacted]", StringComparison.Ordinal);
        text = text.Replace("\r", " ").Replace("\n", " ");
        return text.Length > 240 ? text[..240] + "…" : text;
    }
}

public enum EmailProvider { Smtp, Http }

public sealed class MessagingSettings
{
    public EmailSettings? Email { get; set; }
}

public sealed class EmailSettings
{
    public EmailProvider Provider { get; set; } = EmailProvider.Smtp;
    public string? Host { get; set; }
    public int? Port { get; set; }
    public bool? UseTls { get; set; }
    public string? Username { get; set; }
    /// <summary>The name of the environment variable holding the SMTP password.</summary>
    public string? PasswordVariable { get; set; } = "BILLING_SMTP_PASSWORD";
    public string? From { get; set; }
    public string? FromName { get; set; }
    /// <summary>For a transactional email service reached by a web request instead of SMTP.</summary>
    public HttpTemplate? Http { get; set; }
}

/// <summary>
/// A web request to a provider. In the address and headers, and in the body, these are replaced:
/// {to}, {subject}, {text}, {html}, {code} and {secret}, the value of <see cref="SecretVariable"/>.
/// </summary>
public sealed class HttpTemplate
{
    public string? Url { get; set; }
    public string? Method { get; set; } = "POST";
    public Dictionary<string, string>? Headers { get; set; }
    public string? ContentType { get; set; } = "application/json";
    public string? Body { get; set; }
    /// <summary>The name of the environment variable holding the provider's key.</summary>
    public string? SecretVariable { get; set; }
    /// <summary>Text the provider's reply must contain for the message to count as accepted, such as "success".</summary>
    public string? SuccessContains { get; set; }
}
