using System.Globalization;
using Nankora.Notification.Email;

namespace Nankora.Notification.Events;

public class StudioFeeReminderDueHandler
{
    public static async Task Handle(
        StudioFeeReminderDue message,
        IStudioFeeContacts contacts,
        IEmailSender sender,
        ISentEmails sentEmails,
        CancellationToken ct)
    {
        if (await sentEmails.ContainsAsync(message.EventId, ct))
            return;

        var fee = await contacts.GetAsync(message.TenantId, message.ChargeId, ct);
        // Marcada como paga entre o pedido do lembrete e o envio: nada sai.
        if (fee.Open)
        {
            var brazil = CultureInfo.GetCultureInfo("pt-BR");
            var date = fee.DueOn.ToString("dddd, dd/MM", brazil);
            var when = message.Kind == "due" ? "vence hoje" : $"vence {date}";
            await sender.SendAsync(new Email.Email(
                message.EventId,
                fee.TattooerEmail,
                $"Lembrete: a taxa do {fee.Place} {when}",
                $"""
                 {fee.Amount.ToString("C", brazil)} ao {fee.Place}, com vencimento {date}.

                 O Nankora só faz a conta: o pagamento é feito por você. Depois de pagar, marque como pago:
                 {fee.PanelLink}
                 """), ct);
        }

        await sentEmails.AddAsync(message.EventId, ct);
    }
}
