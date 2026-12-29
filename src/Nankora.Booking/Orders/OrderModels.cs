namespace Nankora.Booking.Orders;

public record OrderPhoto(string Key, string ContentType);

/// <summary><c>From</c>: <c>studio</c> ou <c>client</c>.</summary>
public record OrderMessage(string From, string Text, DateTimeOffset At);

public record OrderData(string? ClientName, string? Idea, string? BodyPart, decimal WidthCm, decimal HeightCm,
    bool Color, bool Shading, bool AdultConfirmed);

public record OrderView(Guid Id, string StudioSlug, string StudioName, string ClientName, string ClientEmail, string Idea,
    string BodyPart, decimal WidthCm, decimal HeightCm, bool Color, bool Shading, decimal MinPrice, decimal MaxPrice,
    int EstimatedMinutes, string Status, decimal? Price, int? Minutes, string? Note, int Photos,
    IReadOnlyList<OrderMessage> Messages, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, DateTimeOffset? BookBy,
    OrderBooking? Booking);

/// <summary>A reserva viva do pedido, com os horários no fuso do estúdio.</summary>
public record OrderBooking(Guid Id, string Status, DateTimeOffset StartsAt, DateTimeOffset EndsAt, decimal? Deposit,
    DateTimeOffset ProofDeadline, string? RejectionNote);

public record OrderPage(IReadOnlyList<OrderView> Items, int Page, bool HasNext, Dictionary<string, int> Counts);

public record Approval(decimal Price, int Minutes, string? Message);

public record TextRequest(string? Text);

public record OrderContact(string ClientName, string ClientEmail, string TattooerName, string TattooerEmail,
    string ClientLink, string PanelLink, decimal? Price);

public static class OrderStatus
{
    public const string Sent = "Enviado";
    public const string InfoRequested = "InfoPedida";
    public const string Approved = "Aprovado";
    public const string Rejected = "Recusado";
    /// <summary>Horário escolhido e comprovante enviado.</summary>
    public const string Reviewing = "EmAnalise";
    public const string ProofRejected = "ComprovanteRecusado";
    public const string Confirmed = "Confirmada";
    /// <summary>Aprovado, mas o cliente não marcou a tempo.</summary>
    public const string Lapsed = "Vencido";

    /// <summary>Quanto tempo o cliente tem para marcar depois de aprovado.</summary>
    public static readonly TimeSpan BookingWindow = TimeSpan.FromDays(7);
}

public static class BookingStatus
{
    public const string Reviewing = "EmAnalise";
    public const string Confirmed = "Confirmada";
    public const string Rejected = "Recusada";
    public const string Expired = "Expirada";
}
