using System.Net;
using System.Net.Mail;
using ExamProctoring.Application.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ExamProctoring.Infrastructure.Email;

// Delivers through the configured mode. The message body (which can hold a reset link) is never logged.
public sealed class ConfiguredEmailSender(IOptions<EmailOptions> options, ILogger<ConfiguredEmailSender> logger) : IEmailSender
{
    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        switch (settings.Mode)
        {
            case EmailDeliveryMode.Disabled:
                logger.LogWarning("Email delivery is disabled (Email:Mode); an email was not sent.");
                return;

            case EmailDeliveryMode.Pickup:
            {
                var directory = Path.GetFullPath(settings.PickupDirectory);
                Directory.CreateDirectory(directory);
                using var client = new SmtpClient
                {
                    DeliveryMethod = SmtpDeliveryMethod.SpecifiedPickupDirectory,
                    PickupDirectoryLocation = directory
                };
                using var mail = Build(message, settings);
                await client.SendMailAsync(mail, cancellationToken);
                logger.LogInformation("Email written to the pickup directory.");
                return;
            }

            case EmailDeliveryMode.Smtp:
            {
                using var client = new SmtpClient(settings.Smtp.Host, settings.Smtp.Port)
                {
                    EnableSsl = settings.Smtp.EnableSsl,
                    Timeout = settings.Smtp.TimeoutSeconds * 1000,
                    DeliveryMethod = SmtpDeliveryMethod.Network
                };
                if (!string.IsNullOrEmpty(settings.Smtp.UserName))
                {
                    client.Credentials = new NetworkCredential(settings.Smtp.UserName, settings.Smtp.Password);
                }

                using var mail = Build(message, settings);
                await client.SendMailAsync(mail, cancellationToken);
                logger.LogInformation("Email sent through SMTP.");
                return;
            }
        }
    }

    private static MailMessage Build(EmailMessage message, EmailOptions settings)
    {
        var mail = new MailMessage
        {
            From = new MailAddress(settings.FromAddress, settings.FromName),
            Subject = message.Subject,
            Body = message.TextBody,
            IsBodyHtml = false
        };
        mail.To.Add(message.To);
        if (message.HtmlBody is not null)
        {
            mail.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(message.HtmlBody, null, "text/html"));
        }

        return mail;
    }
}
