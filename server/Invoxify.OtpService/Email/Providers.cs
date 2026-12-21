using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace Invoxify.OtpService.Email;

public sealed record EmailMessage(string To, string Subject, string Text, string Html);

/// <summary>The provider refused the message or could not be reached. The message never contains a code, an address or a key.</summary>
public sealed class EmailDeliveryException(string message) : Exception(message);

/// <summary>
/// A transactional email provider. Only the service talks to it; its key never leaves the server.
/// Changing provider means adding one class here and choosing it in Email:Provider.
/// </summary>
public interface IEmailProvider
{
    Task SendAsync(EmailMessage message, CancellationToken cancel);
}

/// <summary>Brevo's transactional email API: POST https://api.brevo.com/v3/smtp/email with the "api-key" header.</summary>
public sealed class BrevoEmailProvider(HttpClient http, ServiceSettings settings, ILogger<BrevoEmailProvider> log) : IEmailProvider
{
    public async Task SendAsync(EmailMessage message, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.brevo.com/v3/smtp/email")
        {
            Content = JsonContent.Create(new
            {
                sender = new { name = settings.SenderName, email = settings.SenderAddress },
                to = new[] { new { email = message.To } },
                subject = message.Subject,
                htmlContent = message.Html,
                textContent = message.Text,
                tags = new[] { "invoxify-security" },
            }),
        };
        request.Headers.Add("api-key", settings.BrevoApiKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        HttpResponseMessage response;
        try { response = await http.SendAsync(request, cancel); }
        catch (Exception problem) when (problem is HttpRequestException or TaskCanceledException)
        {
            log.LogWarning("Brevo could not be reached: {Kind}", problem.GetType().Name);
            throw new EmailDeliveryException("The email provider could not be reached.");
        }
        using (response)
        {
            if (response.IsSuccessStatusCode) return;
            // The reply names the problem (bad key, unverified sender, quota). It holds no code or key; it is logged, not returned.
            var reply = await response.Content.ReadAsStringAsync(cancel);
            log.LogError("Brevo refused a message: {Status} {Reply}", (int)response.StatusCode, reply.Length > 300 ? reply[..300] : reply);
            throw new EmailDeliveryException("The email provider refused the message.");
        }
    }
}

/// <summary>Development only: writes each email to a file instead of sending it. Refused outside the Development environment.</summary>
public sealed class DevelopmentDropProvider(ServiceSettings settings) : IEmailProvider
{
    public async Task SendAsync(EmailMessage message, CancellationToken cancel)
    {
        Directory.CreateDirectory(settings.DropFolder!);
        var file = Path.Combine(settings.DropFolder!, $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(file, $"To: {message.To}\nSubject: {message.Subject}\n\n{message.Text}\n", cancel);
    }
}
