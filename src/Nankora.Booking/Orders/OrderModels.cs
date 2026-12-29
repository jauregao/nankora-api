namespace Nankora.Booking.Orders;

public record OrderPhoto(string Key, string ContentType);

/// <summary><c>From</c>: <c>studio</c> ou <c>client</c>.</summary>
public record OrderMessage(string From, string Text, DateTimeOffset At);

public record OrderData(string? ClientName, string? Idea, string? BodyPart, decimal WidthCm, decimal HeightCm,
    bool Color, bool Shading, bool AdultConfirmed);

public record OrderView(Guid Id, string StudioSlug, string StudioName, string ClientName, string ClientEmail, string Idea,
    string BodyPart, decimal WidthCm, decimal HeightCm, bool Color, bool Shading, decimal MinPrice, decimal MaxPrice,
    int EstimatedMinutes, string Status, decimal? Price, int? Minutes, string? Note, int Photos,
    IReadOnlyList<OrderMessage> Messages, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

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
}
