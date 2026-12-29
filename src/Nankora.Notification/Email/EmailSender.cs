using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace Nankora.Notification.Email;

/// <summary><c>Copy</c> separa o Message-ID quando o mesmo evento gera um segundo e-mail.</summary>
public record Email(Guid EventId, string To, string Subject, string Body, string? Copy = null);

public interface IEmailSender
{
    Task SendAsync(Email email, CancellationToken ct);
}

/// <summary>SMTP: Mailpit no desenvolvimento; o provedor de produção também aceita SMTP.</summary>
public class SmtpEmailSender(IConfiguration configuration) : IEmailSender
{
    public async Task SendAsync(Email email, CancellationToken ct)
    {
        var message = new MimeMessage
        {
            Subject = email.Subject,
            Body = new TextPart("plain") { Text = email.Body },
            MessageId = $"{email.EventId}{email.Copy}@nankora"
        };
        message.From.Add(MailboxAddress.Parse(configuration["Smtp:From"]!));
        message.To.Add(MailboxAddress.Parse(email.To));

        using var client = new SmtpClient();
        await client.ConnectAsync(configuration["Smtp:Host"]!, configuration.GetValue<int>("Smtp:Port"),
            SecureSocketOptions.StartTlsWhenAvailable, ct);
        if (configuration["Smtp:User"] is { Length: > 0 } user)
            await client.AuthenticateAsync(user, configuration["Smtp:Password"]!, ct);
        await client.SendAsync(message, ct);
        await client.DisconnectAsync(true, ct);
    }
}
