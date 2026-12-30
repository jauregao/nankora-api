using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Confluent.Kafka;
using Microsoft.Extensions.DependencyInjection;
using Nankora.Booking.Endpoints;
using Nankora.Booking.Expiration;
using Nankora.Booking.Studio;

namespace Nankora.Tests;

/// <summary>Os interruptores das configurações: chat e e-mails (ADR 0031).</summary>
public class PreferenceTests(BookingApp app) : IClassFixture<BookingApp>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private HttpClient Internal() => app.ClientWith(new Claim("sub", "servico"), new Claim("roles", "booking-internal"));

    private async Task Save(Guid studio, bool chat, EmailChoices emails) =>
        (await app.ClientFor(studio).PutAsJsonAsync("/v1/studio/preferences", new Preferences(chat, emails), Ct))
            .EnsureSuccessStatusCode();

    private async Task<bool> ChatOf(string slug) =>
        (await app.CreateClient().GetFromJsonAsync<PublicStudio>($"/v1/public/{slug}", Ct))!.Chat;

    [Fact]
    public async Task Comeca_com_chat_e_e_mails_ligados_e_o_resumo_desligado()
    {
        var found = await app.ClientFor(BookingApp.Bruno).GetFromJsonAsync<Preferences>("/v1/studio/preferences", Ct);

        Assert.Equal(new Preferences(true, new EmailChoices(true, true, true, true, false)), found);
    }

    [Fact]
    public async Task O_que_o_tatuador_desliga_vale_so_para_o_estudio_dele()
    {
        await Save(BookingApp.Ana, chat: false, new EmailChoices(NewOrder: false, Changes: false));
        var (_, order) = await app.Reserve();

        Assert.False(await ChatOf("ana"));
        Assert.True(await ChatOf("bruno"));

        var contact = await Internal().GetFromJsonAsync<BookingContact>(
            $"/internal/v1/bookings/{order.Booking!.Id}/contact?tenantId={BookingApp.Ana}", Ct);
        Assert.Equal(["newOrder", "changes"], contact!.Muted);

        using var zip = new ZipArchive(await app.ClientFor(BookingApp.Ana).GetStreamAsync("/v1/studio/data", Ct));
        using var reader = new StreamReader(zip.GetEntry("dados.json")!.Open());
        var exported = await reader.ReadToEndAsync(Ct);
        Assert.Contains("\"chatEnabled\": false", exported);
        Assert.Contains("\"newOrder\": false", exported);

        await Save(BookingApp.Ana, chat: true, new EmailChoices());
    }

    [Fact]
    public async Task Sem_os_dois_campos_nada_muda_e_sem_estudio_nao_ha_o_que_mudar()
    {
        var response = await app.ClientFor(BookingApp.Ana).PutAsJsonAsync("/v1/studio/preferences",
            new { chatEnabled = false }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True(await ChatOf("ana"));
        Assert.Equal(HttpStatusCode.Forbidden, (await app.Customer().GetAsync("/v1/studio/preferences", Ct)).StatusCode);
    }

    [Fact]
    public async Task O_resumo_da_agenda_sai_uma_vez_de_manha_e_so_para_quem_ligou()
    {
        var (_, order) = await app.Reserve();
        await app.Review(order.Booking!.Id, "approve");
        await app.Sql($"UPDATE bookings SET starts_at = '2027-03-10 14:00-03', ends_at = '2027-03-10 15:00-03', blocked_until = '2027-03-10 15:30-03', client_name = 'Maria da Silva' WHERE id = '{order.Booking.Id}'");
        Task<object?> SentOn() => app.Sql($"SELECT agenda_summary_sent_on::text FROM tenants WHERE id = '{BookingApp.Ana}'");
        Task RunAt(string moment) => ActivatorUtilities
            .CreateInstance<ExpirationService>(app.Services, new ClockAt(DateTimeOffset.Parse(moment)))
            .ExpireDueAsync(Ct);

        await RunAt("2027-03-10T08:00:00-03:00");
        Assert.IsType<DBNull>(await SentOn()); // desligado

        await Save(BookingApp.Ana, chat: true, new EmailChoices(AgendaSummary: true));
        await RunAt("2027-03-10T06:00:00-03:00");
        await RunAt("2027-03-10T13:00:00-03:00");
        Assert.IsType<DBNull>(await SentOn()); // fora da manhã

        // Suspenso pela administração (ADR 0033): nem o resumo sai, nem o conteúdo dele é entregue.
        await app.Sql($"UPDATE tenants SET suspended_at = now(), blocked_at = now() WHERE id = '{BookingApp.Ana}'");
        await RunAt("2027-03-10T08:00:00-03:00");
        Assert.IsType<DBNull>(await SentOn());
        Assert.Equal(HttpStatusCode.NotFound,
            (await Internal().GetAsync($"/internal/v1/studios/{BookingApp.Ana}/agenda?date=2027-03-10", Ct)).StatusCode);
        await app.Sql($"UPDATE tenants SET suspended_at = NULL, blocked_at = NULL WHERE id = '{BookingApp.Ana}'");

        await RunAt("2027-03-10T08:00:00-03:00");
        await RunAt("2027-03-10T09:00:00-03:00");
        Assert.Equal("2027-03-10", await SentOn());

        var agenda = await Internal().GetFromJsonAsync<StudioAgenda>(
            $"/internal/v1/studios/{BookingApp.Ana}/agenda?date=2027-03-10", Ct);
        Assert.True(agenda!.Wanted);
        Assert.Equal(14, Assert.Single(agenda.Sessions).StartsAt.Hour);
        // Só o primeiro nome vai no e-mail.
        Assert.Equal("Maria", Assert.Single(agenda.Sessions).ClientName);

        using var consumer = new ConsumerBuilder<string, string>(new ConsumerConfig
        {
            BootstrapServers = app.KafkaServers,
            GroupId = Guid.NewGuid().ToString(),
            AutoOffsetReset = AutoOffsetReset.Earliest
        }).Build();
        consumer.Subscribe("booking.events");
        var deadline = DateTime.UtcNow.AddSeconds(60);
        var events = new List<string>();
        while (events.Count == 0 && DateTime.UtcNow < deadline)
        {
            var next = consumer.Consume(TimeSpan.FromSeconds(1));
            if (next?.Message.Key == BookingApp.Ana.ToString() && next.Message.Value.Contains("DailyAgendaDue"))
                events.Add(next.Message.Value);
        }
        Contract.AssertValid("DailyAgendaDue", Assert.Single(events));
    }

    private sealed class ClockAt(DateTimeOffset moment) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => moment.ToUniversalTime();
    }
}
