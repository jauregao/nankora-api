using Nankora.Notification.Email;

namespace Nankora.Notification.Events;

public class ProofReviewReminderDueHandler
{
    public static async Task Handle(
        ProofReviewReminderDue message,
        IBookingContacts contacts,
        IEmailSender sender,
        ISentEmails sentEmails,
        CancellationToken ct)
    {
        if (await sentEmails.ContainsAsync(message.EventId, ct))
            return;

        var contact = await contacts.GetAsync(message.TenantId, message.BookingId, ct);
        // O tatuador desligou este e-mail nas configurações (ADR 0031).
        if (contact.Muted?.Contains("proofReminder") == true)
            return;
        await sender.SendAsync(new Email.Email(
            message.EventId,
            contact.TattooerEmail,
            "Lembrete: comprovante esperando sua resposta",
            $"""
             O comprovante de {contact.ClientName} está esperando desde {LocalTime.Format(message.WaitingSince, contact.TimeZone)}.

             Valide no painel: {contact.PanelLink}
             """), ct);

        await sentEmails.AddAsync(message.EventId, ct);
    }
}
