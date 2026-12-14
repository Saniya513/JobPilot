using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace JobPilot.Api.Services;

public record EmailMessage(string To, string Subject, string Body);

/// <summary>Sends an email. Swappable, so development and tests never send real mail.</summary>
public interface IEmailSender
{
    Task SendAsync(EmailMessage message, CancellationToken ct = default);
}

public class EmailOptions
{
    public const string Section = "Email";

    /// <summary>SMTP server, e.g. smtp.sendgrid.net or smtp.gmail.com. Leave empty to only log emails.</summary>
    public string Host { get; set; } = "";
    public int Port { get; set; } = 587;
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public string From { get; set; } = "JobPilot <no-reply@jobpilot.local>";
}

/// <summary>
/// Used when no SMTP server is configured: writes the email to the app's log instead of sending it,
/// so password reset can be tried locally by copying the link from the console.
/// </summary>
public class LogEmailSender(ILogger<LogEmailSender> logger) : IEmailSender
{
    public Task SendAsync(EmailMessage message, CancellationToken ct = default)
    {
        logger.LogWarning("Email not sent (no Email:Host configured). To: {To}\nSubject: {Subject}\n{Body}", message.To, message.Subject, message.Body);
        return Task.CompletedTask;
    }
}

/// <summary>Sends real email through any SMTP server, using MailKit.</summary>
public class SmtpEmailSender(EmailOptions options) : IEmailSender
{
    public async Task SendAsync(EmailMessage message, CancellationToken ct = default)
    {
        var mime = new MimeMessage();
        mime.From.Add(MailboxAddress.Parse(options.From));
        mime.To.Add(MailboxAddress.Parse(message.To));
        mime.Subject = message.Subject;
        mime.Body = new TextPart("plain") { Text = message.Body };

        using var smtp = new SmtpClient();
        await smtp.ConnectAsync(options.Host, options.Port, SecureSocketOptions.Auto, ct);
        if (!string.IsNullOrEmpty(options.Username)) await smtp.AuthenticateAsync(options.Username, options.Password, ct);
        await smtp.SendAsync(mime, ct);
        await smtp.DisconnectAsync(true, ct);
    }
}

/// <summary>Where the app is publicly reachable, for links in emails.</summary>
public class AppOptions
{
    public const string Section = "App";

    /// <summary>e.g. https://jobpilot.onrender.com. Falls back to the URL Render or Azure provide.</summary>
    public string PublicUrl { get; set; } = "";

    public static AppOptions From(IConfiguration config)
    {
        var options = config.GetSection(Section).Get<AppOptions>() ?? new AppOptions();
        if (string.IsNullOrWhiteSpace(options.PublicUrl))
        {
            // Render sets RENDER_EXTERNAL_URL and Azure App Service sets WEBSITE_HOSTNAME automatically.
            options.PublicUrl = config["RENDER_EXTERNAL_URL"]
                ?? (config["WEBSITE_HOSTNAME"] is { Length: > 0 } host ? $"https://{host}" : "");
        }
        options.PublicUrl = options.PublicUrl.TrimEnd('/');
        return options;
    }
}
