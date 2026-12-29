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
            // Mudança que este consumidor ainda não conhece: sem e-mail (ADR 0005).
            _ => null
        };
        if (email is { } send)
            await sender.SendAsync(new Email.Email(message.EventId, send.To, send.Subject, send.Body), ct);

        // O cliente também fica sabendo que o pedido chegou. Se este falhar, a nova tentativa repete o de cima.
        if (message.Change == "submitted")
            await sender.SendAsync(new Email.Email(message.EventId, order.ClientEmail, "Recebemos seu pedido de orçamento",
                $"Olá, {order.ClientName}.\n\nSeu pedido foi para {order.TattooerName}. Acompanhe aqui:\n{order.ClientLink}", Copy: "-cliente"), ct);

        await sentEmails.AddAsync(message.EventId, ct);
    }
}
