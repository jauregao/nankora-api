using Microsoft.EntityFrameworkCore;
using Nankora.Booking.Data;
using Nankora.Booking.Proofs;

namespace Nankora.Booking.Privacy;

/// <summary>
/// O que sai de um pedido, na exclusão a pedido e no fim do prazo (ADR 0028). Valores, datas e situação ficam,
/// para o faturamento do estúdio não mudar. Exige a transação do estúdio; apagar de novo não muda nada.
/// </summary>
public static class Eraser
{
    public const string Name = "Cliente removido";
    public const string User = "removido";

    /// <summary>Fotos, ideia, mensagens e recados: o texto livre do pedido.</summary>
    public static async Task ContentAsync(Order order, IEnumerable<Data.Booking> bookings, ProofStorage storage,
        CancellationToken ct)
    {
        await storage.DeleteAllAsync($"{order.TenantId}/pedidos/{order.Id}/", ct);
        order.Idea = "";
        order.Note = null;
        order.Photos = [];
        order.Messages = [];
        foreach (var booking in bookings)
            booking.RejectionNote = null;
    }

    /// <summary>Os arquivos do comprovante, de todos os envios. A reserva fica.</summary>
    public static async Task ProofAsync(Data.Booking booking, ProofStorage storage, CancellationToken ct)
    {
        await storage.DeleteAllAsync($"{booking.TenantId}/{booking.Id}/", ct);
        booking.ProofKey = null;
        booking.ProofContentType = null;
    }

    /// <summary>Quem pediu: depois disto o pedido não aparece mais para a pessoa.</summary>
    public static async Task IdentityAsync(BookingDbContext db, Order order, IEnumerable<Data.Booking> bookings,
        CancellationToken ct)
    {
        order.UserId = User;
        order.ClientName = Name;
        order.ClientEmail = "";
        order.LegalName = null;
        order.Phone = null;
        order.BirthDate = null;
        foreach (var booking in bookings)
        {
            booking.ClientName = Name;
            booking.ClientEmail = "";
        }
        await db.ClientOrders.Where(c => c.OrderId == order.Id).ExecuteDeleteAsync(ct);
    }
}
