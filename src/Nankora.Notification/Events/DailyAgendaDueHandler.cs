using System.Globalization;
using Nankora.Notification.Email;

namespace Nankora.Notification.Events;

public class DailyAgendaDueHandler
{
    public static async Task Handle(
        DailyAgendaDue message,
        IStudioAgendas agendas,
        IEmailSender sender,
        ISentEmails sentEmails,
        CancellationToken ct)
    {
        if (await sentEmails.ContainsAsync(message.EventId, ct))
            return;

        var agenda = await agendas.GetAsync(message.TenantId, message.Date, ct);
        // Desligado depois de publicado o evento, ou sessão cancelada de lá para cá: nada a mandar.
        if (agenda is { Wanted: true, Sessions.Count: > 0 })
        {
            var brazil = CultureInfo.GetCultureInfo("pt-BR");
            var lines = agenda.Sessions.Select(s => $"{s.StartsAt.ToString("HH:mm", brazil)}  {s.ClientName}");
            await sender.SendAsync(new Email.Email(
                message.EventId,
                agenda.TattooerEmail,
                $"Sua agenda de hoje, {message.Date.ToString("dd/MM", brazil)}",
                $"{string.Join("\n", lines)}\n\nVeja na agenda: {agenda.PanelLink}"), ct);
        }

        await sentEmails.AddAsync(message.EventId, ct);
    }
}
