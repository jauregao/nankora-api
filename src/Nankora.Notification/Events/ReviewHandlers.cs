using System.Globalization;
using Nankora.Notification.Email;

namespace Nankora.Notification.Events;

internal static class LocalTime
{
    public static string Format(DateTimeOffset moment, string timeZone) =>
        TimeZoneInfo.ConvertTime(moment, TimeZoneInfo.FindSystemTimeZoneById(timeZone))
            .ToString("dd/MM/yyyy 'às' HH:mm", CultureInfo.GetCultureInfo("pt-BR"));
}

public class BookingConfirmedHandler
{
    public static async Task Handle(
        BookingConfirmed message,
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
            "Sua reserva está confirmada",
            $"""
             Olá, {contact.ClientName}.

             {contact.TattooerName} confirmou a sua sessão de {LocalTime.Format(message.StartsAt, message.TimeZone)}.
             """), ct);

        await sentEmails.AddAsync(message.EventId, ct);
    }
}

public class ProofRejectedHandler
{
    public static async Task Handle(
        ProofRejected message,
        IBookingContacts contacts,
        IEmailSender sender,
        ISentEmails sentEmails,
        CancellationToken ct)
    {
        if (await sentEmails.ContainsAsync(message.EventId, ct))
            return;

        var contact = await contacts.GetAsync(message.TenantId, message.BookingId, ct);
        // Motivo desconhecido é tratado como "other", como manda o contrato.
        var reason = message.ReasonCode switch
        {
            "payment_not_found" => "o pagamento não foi encontrado",
            "wrong_amount" => "o valor não confere",
            "unreadable" => "não foi possível ler o arquivo",
            _ => "ele não pôde ser aceito"
        };
        await sender.SendAsync(new Email.Email(
            message.EventId,
            contact.ClientEmail,
            "Seu comprovante foi recusado",
            $"""
             Olá, {contact.ClientName}.

             {contact.TattooerName} não aceitou o comprovante: {reason}.
             Envie outro até {LocalTime.Format(message.ResubmitUntil, contact.TimeZone)} por este link:
             {contact.ProofLink}
             """), ct);

        await sentEmails.AddAsync(message.EventId, ct);
    }
}
