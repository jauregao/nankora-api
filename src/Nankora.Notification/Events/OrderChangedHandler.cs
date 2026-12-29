using System.Globalization;
using Nankora.Notification.Email;

namespace Nankora.Notification.Events;

public class OrderChangedHandler
{
    public static async Task Handle(
        OrderChanged message,
        IOrderContacts contacts,
        IEmailSender sender,
        ISentEmails sentEmails,
        CancellationToken ct)
    {
        if (await sentEmails.ContainsAsync(message.EventId, ct))
            return;

        var order = await contacts.GetAsync(message.TenantId, message.OrderId, ct);
        var price = order.Price?.ToString("C", CultureInfo.GetCultureInfo("pt-BR"));
        // Pergunta, motivo e recado não vão no e-mail: são texto livre, lido só com login.
        (string To, string Subject, string Body)? email = message.Change switch
        {
            "submitted" => (order.TattooerEmail, "Novo pedido de orçamento",
                $"{order.ClientName} pediu um orçamento.\n\nResponda no painel: {order.PanelLink}"),
            "answered" => (order.TattooerEmail, "O cliente respondeu",
                $"{order.ClientName} respondeu à sua pergunta.\n\nVeja no painel: {order.PanelLink}"),
            "info_requested" => (order.ClientEmail, "Uma pergunta sobre o seu pedido",
                $"Olá, {order.ClientName}.\n\n{order.TattooerName} tem uma pergunta sobre o seu pedido. Responda aqui:\n{order.ClientLink}"),
            "approved" => (order.ClientEmail, "Seu orçamento foi aprovado",
                $"Olá, {order.ClientName}.\n\n{order.TattooerName} aprovou o seu pedido por {price}. Veja os detalhes:\n{order.ClientLink}"),
            "rejected" => (order.ClientEmail, "Resposta ao seu pedido",
                $"Olá, {order.ClientName}.\n\n{order.TattooerName} não vai fazer este pedido. Veja o motivo:\n{order.ClientLink}"),
            "expired" => (order.ClientEmail, "Seu pedido expirou",
                $"Olá, {order.ClientName}.\n\n{order.TattooerName} não respondeu a tempo. Você pode pedir de novo:\n{order.ClientLink}"),
            "reschedule_proposed" => (order.ClientEmail, "Novo horário para a sua sessão",
                $"Olá, {order.ClientName}.\n\n{order.TattooerName} propôs outro horário. Aceite ou mantenha o atual:\n{order.ClientLink}"),
            "reschedule_accepted" => (order.TattooerEmail, "O cliente aceitou o novo horário",
                $"{order.ClientName} aceitou o novo horário.\n\nVeja no painel: {order.PanelLink}"),
            "reschedule_declined" => (order.TattooerEmail, "O cliente manteve o horário",
                $"{order.ClientName} prefere o horário que já estava marcado.\n\nVeja no painel: {order.PanelLink}"),
            "session_canceled" => (order.ClientEmail, "Sessão cancelada",
                $"Olá, {order.ClientName}.\n\n{order.TattooerName} cancelou a sessão. Veja o motivo e marque outro horário:\n{order.ClientLink}"),
            "session_scheduled" => (order.ClientEmail, "Sua próxima sessão foi marcada",
                $"Olá, {order.ClientName}.\n\n{order.TattooerName} marcou a próxima sessão. Veja o dia e a hora:\n{order.ClientLink}"),
            "declined" => (order.TattooerEmail, "O cliente recusou o orçamento",
                $"{order.ClientName} não vai seguir com o orçamento.\n\nVeja no painel: {order.PanelLink}"),
            "client_canceled" => (order.TattooerEmail, "O cliente cancelou a sessão",
                $"{order.ClientName} cancelou a sessão. Se o sinal for devolvido, o Pix é direto entre vocês.\n\nVeja no painel: {order.PanelLink}"),
            "client_rescheduled" => (order.TattooerEmail, "O cliente remarcou a sessão",
                $"{order.ClientName} mudou o horário da sessão.\n\nVeja na agenda: {order.PanelLink}"),
            // Mudança que este consumidor ainda não conhece: sem e-mail (ADR 0005).
            _ => null
        };
        // O que o tatuador desligou não sai; o que vai para o cliente, sempre (ADR 0031).
        var choice = message.Change switch
        {
            "submitted" => "newOrder",
            "reschedule_accepted" or "reschedule_declined" or "client_canceled" or "client_rescheduled" => "changes",
            _ => null
        };
        var muted = choice is not null && order.Muted?.Contains(choice) == true;
        if (email is { } send && !muted)
            await sender.SendAsync(new Email.Email(message.EventId, send.To, send.Subject, send.Body), ct);

        // O cliente também fica sabendo que o pedido chegou. Se este falhar, a nova tentativa repete o de cima.
        if (message.Change == "submitted")
            await sender.SendAsync(new Email.Email(message.EventId, order.ClientEmail, "Recebemos seu pedido de orçamento",
                $"Olá, {order.ClientName}.\n\nSeu pedido foi para {order.TattooerName}. Acompanhe aqui:\n{order.ClientLink}", Copy: "-cliente"), ct);

        await sentEmails.AddAsync(message.EventId, ct);
    }
}
