using Nankora.Notification.Email;

namespace Nankora.Notification.Events;

public class BookingExpiredHandler
{
    public static async Task Handle(
        BookingExpired message,
        IBookingContacts contacts,
        IEmailSender sender,
        ISentEmails sentEmails,
        CancellationToken ct)
    {
        if (await sentEmails.ContainsAsync(message.EventId, ct))
            return;

        var contact = await contacts.GetAsync(message.TenantId, message.BookingId, ct);
        await sender.SendAsync(new Email.Email(
            message.EventId,
            contact.ClientEmail,
            "Seu horário foi liberado",
            $"""
             Olá, {contact.ClientName}.

             O prazo para enviar o comprovante venceu, e o horário com {contact.TattooerName} foi liberado.
             Se ainda quiser a sessão, escolha outro horário:
             {contact.ClientLink}
             """), ct);

        await sentEmails.AddAsync(message.EventId, ct);
    }
}
