using System.Text.Json;
using Nankora.Notification.Email;
using Nankora.Notification.Events;

namespace Nankora.Tests;

public class NotificationTests
{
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
            TestContext.Current.CancellationToken);

        Assert.Equal("ana@nankora.test", Assert.Single(sender.Sent).To);
    }

    [Fact]
    public async Task Aprovacao_e_recusa_avisam_o_cliente()
    {
        T Example<T>(string name) => JsonSerializer.Deserialize<T>(
            File.ReadAllText(Repository.File($"docs/events/examples/{name}.json")), JsonSerializerOptions.Web)!;
        var sender = new FakeSender();
        var ct = TestContext.Current.CancellationToken;

        await BookingConfirmedHandler.Handle(Example<BookingConfirmed>("BookingConfirmed"), new FakeContacts(), sender, new FakeSentEmails(), ct);
        await ProofRejectedHandler.Handle(Example<ProofRejected>("ProofRejected"), new FakeContacts(), sender, new FakeSentEmails(), ct);

        Assert.All(sender.Sent, email => Assert.Equal("cliente@nankora.test", email.To));
        Assert.Contains("confirmou", sender.Sent[0].Body);
        Assert.Contains("http://web.test/meus-pedidos/1", sender.Sent[1].Body);
        // 22:00 UTC no exemplo são 19:00 em São Paulo.
        Assert.Contains("01/02/2027 às 19:00", sender.Sent[1].Body);
    }

    [Fact]
    public async Task Lembrete_vai_para_o_tatuador_no_horario_dele()
    {
        var message = JsonSerializer.Deserialize<ProofReviewReminderDue>(
            File.ReadAllText(Repository.File("docs/events/examples/ProofReviewReminderDue.json")), JsonSerializerOptions.Web)!;
        var sender = new FakeSender();

        await ProofReviewReminderDueHandler.Handle(message, new FakeContacts(), sender, new FakeSentEmails(),
            TestContext.Current.CancellationToken);

        Assert.Equal("ana@nankora.test", Assert.Single(sender.Sent).To);
    }

    [Theory]
    [InlineData("submitted", "Novo pedido de orçamento", "Recebemos seu pedido de orçamento")]
    [InlineData("approved", "Seu orçamento foi aprovado", null)]
    [InlineData("algo_novo", null, null)]
    public async Task Pedido_avisa_quem_precisa_uma_vez_so(string change, string? subject, string? second)
    {
        var sender = new FakeSender();
        var sent = new FakeSentEmails();
        var message = JsonSerializer.Deserialize<OrderChanged>(
            File.ReadAllText(Repository.File("docs/events/examples/OrderChanged.json")), JsonSerializerOptions.Web)! with { Change = change };

        for (var i = 0; i < 2; i++)
            await OrderChangedHandler.Handle(message, new FakeOrderContacts(), sender, sent, TestContext.Current.CancellationToken);

        Assert.Equal(new[] { subject, second }.OfType<string>(), sender.Sent.Select(e => e.Subject));
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task Lembrete_da_taxa_para_quando_ja_nao_ha_o_que_pagar(bool open, int emails)
    {
        var sender = new FakeSender();
        var sent = new FakeSentEmails();
        var message = JsonSerializer.Deserialize<StudioFeeReminderDue>(
            File.ReadAllText(Repository.File("docs/events/examples/StudioFeeReminderDue.json")), JsonSerializerOptions.Web)!;

        for (var i = 0; i < 2; i++)
            await StudioFeeReminderDueHandler.Handle(message, new FakeFeeContacts(open), sender, sent,
                TestContext.Current.CancellationToken);

        Assert.Equal(emails, sender.Sent.Count);
        Assert.All(sender.Sent, e => Assert.Equal("Lembrete: a taxa do Galpão 9 vence sexta-feira, 15/01", e.Subject));
    }

    private sealed class FakeFeeContacts(bool open) : IStudioFeeContacts
    {
        public Task<StudioFeeContact> GetAsync(Guid tenantId, Guid chargeId, CancellationToken ct) =>
            Task.FromResult(new StudioFeeContact("Ana", "ana@nankora.test", "Galpão 9", 720, new DateOnly(2027, 1, 15),
                open, "http://web.test/painel/faturamento/taxa"));
    }

    [Theory]
    [InlineData("submitted", "newOrder", "caio@exemplo.test")]
    [InlineData("client_canceled", "changes", null)]
    [InlineData("answered", "newOrder", "ana@nankora.test")]
    [InlineData("approved", "newOrder", "caio@exemplo.test")]
    public async Task O_tatuador_nao_recebe_o_que_desligou(string change, string muted, string? only)
    {
        var sender = new FakeSender();
        var message = JsonSerializer.Deserialize<OrderChanged>(
            File.ReadAllText(Repository.File("docs/events/examples/OrderChanged.json")), JsonSerializerOptions.Web)! with { Change = change };

        await OrderChangedHandler.Handle(message, new FakeOrderContacts(muted), sender, new FakeSentEmails(),
            TestContext.Current.CancellationToken);

        Assert.Equal(new[] { only }.OfType<string>(), sender.Sent.Select(e => e.To));
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task Resumo_da_agenda_lista_as_sessoes_do_dia(bool wanted, int count)
    {
        var message = JsonSerializer.Deserialize<DailyAgendaDue>(
            File.ReadAllText(Repository.File("docs/events/examples/DailyAgendaDue.json")), JsonSerializerOptions.Web)!;
        var sender = new FakeSender();
        var sent = new FakeSentEmails();

        for (var delivery = 0; delivery < 2; delivery++)
            await DailyAgendaDueHandler.Handle(message, new FakeAgendas(wanted), sender, sent, TestContext.Current.CancellationToken);

        Assert.Equal(count, sender.Sent.Count);
        if (wanted)
            Assert.Contains("14:00  Caio", sender.Sent[0].Body);
    }

    private sealed class FakeAgendas(bool wanted) : IStudioAgendas
    {
        public Task<StudioAgenda?> GetAsync(Guid tenantId, DateOnly date, CancellationToken ct) =>
            Task.FromResult<StudioAgenda?>(new StudioAgenda("ana@nankora.test", "http://web.test/painel/calendario",
                "America/Sao_Paulo", wanted, [new AgendaEntry(DateTimeOffset.Parse("2027-02-01T14:00:00-03:00"), "Caio")]));
    }

    private sealed class FakeOrderContacts(string? muted = null) : IOrderContacts
    {
        public Task<OrderContact> GetAsync(Guid tenantId, Guid orderId, CancellationToken ct) =>
            Task.FromResult(new OrderContact("Caio", "caio@exemplo.test", "Ana", "ana@nankora.test",
                "http://web.test/meus-pedidos/1", "http://web.test/painel/orcamentos/1", 600,
                muted is null ? null : [muted]));
    }

    private sealed class FakeContacts : IBookingContacts
    {
        public Task<BookingContact> GetAsync(Guid tenantId, Guid bookingId, CancellationToken ct) =>
            Task.FromResult(new BookingContact("Cliente", "cliente@nankora.test", "Ana Tattoo", "ana@nankora.test",
                "http://web.test/meus-pedidos/1", "http://web.test/painel/orcamentos/1", "America/Sao_Paulo"));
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
