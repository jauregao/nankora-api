using Nankora.Notification.Email;

namespace Nankora.Notification.Events;

public class ProofSubmittedHandler
{
    public static async Task Handle(
        ProofSubmitted message,
        IBookingContacts contacts,
        IEmailSender sender,
        ISentEmails sentEmails,
        IConfiguration configuration,
        CancellationToken ct)
    {
        if (await sentEmails.ContainsAsync(message.EventId, ct))
            return;

        var contact = await contacts.GetAsync(message.TenantId, message.BookingId, ct);
        // Sem anexo: o arquivo só é aberto no painel, com login.
        await sender.SendAsync(new Email.Email(
            message.EventId,
            contact.TattooerEmail,
            "Comprovante para validar",
            $"""
             {contact.ClientName} enviou um comprovante.

             Confira no seu banco e valide no painel: {configuration["Web:BaseUrl"]}/painel
             """), ct);

        await sentEmails.AddAsync(message.EventId, ct);
    }
}
