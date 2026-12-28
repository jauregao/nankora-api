using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Nankora.Notification.Email;
using Nankora.Notification.Events;

namespace Nankora.Tests;

public class NotificationTests
{
    [Fact]
    public async Task Exemplo_do_contrato_vira_um_unico_email_mesmo_entregue_duas_vezes()
    {
        var message = JsonSerializer.Deserialize<BookingRequested>(
            File.ReadAllText(Repository.File("docs/events/examples/BookingRequested.json")), JsonSerializerOptions.Web)!;
        var sender = new FakeSender();
        var sent = new FakeSentEmails();

        for (var delivery = 0; delivery < 2; delivery++)
            await BookingRequestedHandler.Handle(message, new FakeContacts(), sender, sent, TestContext.Current.CancellationToken);

        var email = Assert.Single(sender.Sent);
        Assert.Equal("cliente@nankora.test", email.To);
        // 17:00 UTC no exemplo são 14:00 em São Paulo.
        Assert.Contains("10/02/2027 às 14:00", email.Body);
        Assert.Contains("http://web.test/comprovante#token", email.Body);
    }

    [Fact]
    public async Task Reserva_expirada_avisa_o_cliente_uma_vez()
    {
        var message = JsonSerializer.Deserialize<BookingExpired>(
            File.ReadAllText(Repository.File("docs/events/examples/BookingExpired.json")), JsonSerializerOptions.Web)!;
        var sender = new FakeSender();
        var sent = new FakeSentEmails();

        for (var delivery = 0; delivery < 2; delivery++)
            await BookingExpiredHandler.Handle(message, new FakeContacts(), sender, sent, TestContext.Current.CancellationToken);

        var email = Assert.Single(sender.Sent);
        Assert.Equal("cliente@nankora.test", email.To);
        Assert.Contains("foi liberado", email.Body);
    }

    [Fact]
    public async Task Comprovante_enviado_avisa_o_tatuador_sem_anexo()
    {
        var message = JsonSerializer.Deserialize<ProofSubmitted>(
            File.ReadAllText(Repository.File("docs/events/examples/ProofSubmitted.json")), JsonSerializerOptions.Web)!;
        var sender = new FakeSender();

        await ProofSubmittedHandler.Handle(message, new FakeContacts(), sender, new FakeSentEmails(),
            new ConfigurationBuilder().Build(), TestContext.Current.CancellationToken);

        Assert.Equal("ana@nankora.test", Assert.Single(sender.Sent).To);
    }

    private sealed class FakeContacts : IBookingContacts
    {
        public Task<BookingContact> GetAsync(Guid tenantId, Guid bookingId, CancellationToken ct) =>
            Task.FromResult(new BookingContact("Cliente", "cliente@nankora.test", "Ana Tattoo", "ana@nankora.test", "http://web.test/comprovante#token"));
    }

    private sealed class FakeSender : IEmailSender
    {
        public List<Email> Sent { get; } = [];

        public Task SendAsync(Email email, CancellationToken ct)
        {
            Sent.Add(email);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeSentEmails : ISentEmails
    {
        private readonly HashSet<Guid> _ids = [];

        public Task EnsureCreatedAsync() => Task.CompletedTask;
        public Task<bool> ContainsAsync(Guid eventId, CancellationToken ct) => Task.FromResult(_ids.Contains(eventId));

        public Task AddAsync(Guid eventId, CancellationToken ct)
        {
            _ids.Add(eventId);
            return Task.CompletedTask;
        }
    }
}
