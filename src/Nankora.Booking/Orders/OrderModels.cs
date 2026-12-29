namespace Nankora.Booking.Orders;

public record OrderPhoto(string Key, string ContentType);

/// <summary><c>From</c>: <c>studio</c>, <c>client</c> ou <c>decline</c> (o motivo da recusa do orçamento).</summary>
public record OrderMessage(string From, string Text, DateTimeOffset At);

/// <summary><c>ClientName</c> é o nome civil; havendo <c>SocialName</c>, é este que aparece (ADR 0029).</summary>
public record OrderData(string? ClientName, string? Idea, string? BodyPart, decimal WidthCm, decimal HeightCm,
    bool Color, bool Shading, string? Phone, DateOnly? BirthDate, string? SocialName = null);

public record OrderView(Guid Id, string StudioSlug, string StudioName, string ClientName, string ClientEmail, string Idea,
    string BodyPart, decimal WidthCm, decimal HeightCm, bool Color, bool Shading, decimal MinPrice, decimal MaxPrice,
    int EstimatedMinutes, string Status, decimal? Price, int? Minutes, string? Note, int Photos,
    IReadOnlyList<OrderMessage> Messages, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, DateTimeOffset? BookBy,
    OrderBooking? Booking, int Sessions, IReadOnlyList<OrderBooking> History, bool Released, string? Phone, DateOnly? BirthDate, string? LegalName);

/// <summary>A reserva viva do pedido, com os horários no fuso do estúdio.</summary>
public record OrderBooking(Guid Id, string Status, DateTimeOffset StartsAt, DateTimeOffset EndsAt, decimal? Deposit,
    DateTimeOffset ProofDeadline, string? RejectionNote, int SessionNumber, DateTimeOffset? ProposedStartsAt,
    DateTimeOffset? ProposedEndsAt);

public record OrderPage(IReadOnlyList<OrderView> Items, int Page, bool HasNext, Dictionary<string, int> Counts);

public record Approval(decimal Price, int Minutes, string? Message, int? Sessions = null);

public record TextRequest(string? Text);

public record OrderContact(string ClientName, string ClientEmail, string TattooerName, string TattooerEmail,
    string ClientLink, string PanelLink, decimal? Price, IReadOnlyList<string> Muted);

public static class OrderStatus
{
    public const string Sent = "Enviado";
    public const string InfoRequested = "InfoPedida";
    public const string Approved = "Aprovado";
    public const string Rejected = "Recusado";
    /// <summary>O cliente recusou o orçamento aprovado.</summary>
    public const string Declined = "Desistido";
    /// <summary>Horário escolhido e comprovante enviado.</summary>
    public const string Reviewing = "EmAnalise";
    public const string ProofRejected = "ComprovanteRecusado";
    public const string Confirmed = "Confirmada";
    /// <summary>Aprovado, mas o cliente não marcou a tempo.</summary>
    public const string Lapsed = "Vencido";
    /// <summary>O tatuador não respondeu dentro do prazo que ele mesmo informou.</summary>
    public const string Expired = "Expirado";
    /// <summary>Todas as sessões foram feitas.</summary>
    public const string Done = "Concluido";
    /// <summary>A última sessão terminou em falta do cliente.</summary>
    public const string NoShow = "Falta";

    public const int MaxSessions = 10;

    /// <summary>Quanto tempo o cliente tem para marcar depois de aprovado.</summary>
    public static readonly TimeSpan BookingWindow = TimeSpan.FromDays(7);
}

public static class BookingStatus
{
    public const string Reviewing = "EmAnalise";
    public const string Confirmed = "Confirmada";
    public const string Rejected = "Recusada";
    public const string Expired = "Expirada";
    public const string Canceled = "Cancelada";
    public const string Done = "Concluida";
    public const string NoShow = "Falta";

    /// <summary>Reserva que não vale mais e libera o horário.</summary>
    public static bool IsDead(string status) => status is Expired or Canceled;
}
