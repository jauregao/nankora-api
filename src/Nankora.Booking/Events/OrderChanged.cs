using Wolverine.Attributes;

namespace Nankora.Booking.Events;

/// <summary>Contrato em docs/events/schemas. Sem dados pessoais (ADR 0014).</summary>
[MessageIdentity("OrderChanged")]
public record OrderChanged(Guid EventId, DateTimeOffset OccurredAt, Guid TenantId, Guid OrderId, string Change)
{
    public const string Submitted = "submitted";
    public const string InfoRequested = "info_requested";
    public const string Answered = "answered";
    public const string Approved = "approved";
    public const string Rejected = "rejected";
    public const string Expired = "expired";
    public const string RescheduleProposed = "reschedule_proposed";
    public const string RescheduleAccepted = "reschedule_accepted";
    public const string RescheduleDeclined = "reschedule_declined";
    public const string SessionCanceled = "session_canceled";
    public const string SessionScheduled = "session_scheduled";
    public const string Declined = "declined";
    public const string ClientCanceled = "client_canceled";
    public const string ClientRescheduled = "client_rescheduled";

    public string Type => "OrderChanged";
}
