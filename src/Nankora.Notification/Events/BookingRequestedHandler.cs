using System.Globalization;
using Nankora.Notification.Email;

namespace Nankora.Notification.Events;

public class BookingRequestedHandler
{
    private static readonly CultureInfo Portuguese = CultureInfo.GetCultureInfo("pt-BR");

    public static async Task Handle(
        BookingRequested message,
        IBookingContacts contacts,
        IEmailSender sender,
        ISentEmails sentEmails,
        CancellationToken ct)
    {
        // O inbox descarta a mesma mensagem reentregue; isto cobre o mesmo evento publicado de novo (ADR 0011).
        if (await sentEmails.ContainsAsync(message.EventId, ct))
            return;

        var contact = await contacts.GetAsync(message.TenantId, message.BookingId, ct);

        var zone = TimeZoneInfo.FindSystemTimeZoneById(message.TimeZone);
        string Local(DateTimeOffset moment) =>
            TimeZoneInfo.ConvertTime(moment, zone).ToString("dd/MM/yyyy 'às' HH:mm", Portuguese);

        await sender.SendAsync(new Email.Email(
            message.EventId,
            contact.ClientEmail,
            "Recebemos seu pedido de reserva",
            $"""
             Olá, {contact.ClientName}.

             Seu pedido de reserva com {contact.TattooerName} para {Local(message.StartsAt)} foi registrado.
             Envie o comprovante do sinal até {Local(message.ProofDeadline)} por este link, que é só seu:
             {contact.ProofLink}
             """), ct);

        await sentEmails.AddAsync(message.EventId, ct);
    }
}
