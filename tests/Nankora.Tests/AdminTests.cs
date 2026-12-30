using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Nankora.Booking.Admin;
using Nankora.Booking.Studio;
using Nankora.ServiceDefaults;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wolverine;
using Wolverine.Persistence.Durability;

namespace Nankora.Tests;

/// <summary>Área admin (ADR 0033): quem entra, o que vê, suspender e reativar, e a auditoria.</summary>
public class AdminTests(BookingApp app) : IClassFixture<BookingApp>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Um estúdio novo e publicado, só deste teste.</summary>
    private async Task<(HttpClient Tattooer, AdminStudioItem Studio, string Email)> StudioAsync()
    {
        var email = $"{Guid.NewGuid():N}"[..16] + "@nankora.test";
        app.Invite(email);
        var tattooer = app.ClientWith(new Claim("sub", Guid.NewGuid().ToString()), new Claim("email", email),
            new Claim("email_verified", "true", ClaimValueTypes.Boolean));
        var created = await tattooer.PutAsync("/v1/studio/me", null, Ct);
        var slug = (await created.Content.ReadFromJsonAsync<MyStudio>(Ct))!.Slug;
        await ExecuteAsync("UPDATE tenants SET published_at = now() WHERE slug = $1", slug);
        var list = await app.Admin().GetFromJsonAsync<AdminStudioList>($"/v1/admin/studios?q={slug}", Ct);
        return (tattooer, Assert.Single(list!.Items), email);
    }

    private async Task ExecuteAsync(string sql, params object[] values)
    {
        await using var connection = new NpgsqlConnection(app.OwnerConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var value in values)
            command.Parameters.Add(new NpgsqlParameter { Value = value });
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static Task<HttpResponseMessage> SuspendAsync(HttpClient admin, AdminStudioItem studio,
        string reason = "Fotos de outro artista", string? confirm = null) =>
        admin.PostAsJsonAsync($"/v1/admin/studios/{studio.Id}/suspend", new SuspendRequest(reason, confirm ?? studio.Slug), Ct);

    private static Task<HttpResponseMessage> ReactivateAsync(HttpClient admin, AdminStudioItem studio) =>
        admin.PostAsJsonAsync($"/v1/admin/studios/{studio.Id}/unsuspend", new ReactivateRequest("Autoria comprovada"), Ct);

    private static async Task<string?> TypeOfAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("type").GetString();

    [Theory]
    [InlineData("/v1/admin/overview")]
    [InlineData("/v1/admin/studios")]
    [InlineData("/v1/admin/audit")]
    [InlineData("/v1/admin/audit.csv")]
    [InlineData("/v1/admin/system")]
    [InlineData("/v1/admin/pilot")]
    public async Task So_o_realm_admin_entra(string path)
    {
        Claim[] claims = [new("sub", "x"), new("roles", "admin"), new("azp", "nankora-admin")];

        // Sem sessão; com o papel `admin` no realm de tatuadores; pelo cliente errado; e sem o papel.
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.CreateClient().GetAsync(path, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.ClientWith(claims).GetAsync(path, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.ClientFrom(BookingApp.AdminIssuer, new Claim("sub", "x"),
            new Claim("roles", "admin"), new Claim("azp", "admin-cli")).GetAsync(path, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.ClientFrom(BookingApp.AdminIssuer, new Claim("sub", "x"),
            new Claim("azp", "nankora-admin")).GetAsync(path, Ct)).StatusCode);
    }

    [Fact]
    public async Task Token_admin_nao_abre_as_rotas_do_tatuador()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.Admin().GetAsync("/v1/studio/me", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.Admin().GetAsync("/v1/bookings", Ct)).StatusCode);
    }

    [Fact]
    public async Task Lista_e_detalhe_mostram_a_conta_e_nada_de_clientes()
    {
        var (_, studio, email) = await StudioAsync();

        Assert.Equal("online", studio.Status);
        var detail = await app.Admin().GetStringAsync($"/v1/admin/studios/{studio.Id}", Ct);
        Assert.Contains(email, detail);
        var ana = await app.Admin().GetStringAsync($"/v1/admin/studios/{BookingApp.Ana}", Ct);
        // A chave Pix está nas configurações da Ana e não pode sair por aqui.
        Assert.DoesNotContain("pixKey", ana, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Ana Souza", ana);

        var overview = await app.Admin().GetFromJsonAsync<AdminOverview>("/v1/admin/overview", Ct);
        Assert.True(overview!.Studios["online"] >= 3);
        Assert.NotNull(overview.DeadLetters.Single(q => q.Name == "Booking").Messages);
        Assert.Equal(HttpStatusCode.BadRequest, (await app.Admin().GetAsync("/v1/admin/studios?status=ativo", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await app.Admin().GetAsync($"/v1/admin/studios/{Guid.NewGuid()}", Ct)).StatusCode);
    }

    [Fact]
    public async Task Suspender_fecha_painel_e_pagina_e_reativar_devolve()
    {
        var (tattooer, studio, email) = await StudioAsync();
        var anonymous = app.CreateClient();

        Assert.Equal(HttpStatusCode.NoContent, (await SuspendAsync(app.Admin(), studio)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await SuspendAsync(app.Admin(), studio)).StatusCode);

        var page = await anonymous.GetAsync($"/v1/public/{studio.Slug}", Ct);
        Assert.Equal(HttpStatusCode.NotFound, page.StatusCode);
        Assert.Equal(StudioEndpoints.StudioOffline, await TypeOfAsync(page));
        var mine = await tattooer.GetAsync("/v1/studio/me", Ct);
        Assert.Equal(HttpStatusCode.Forbidden, mine.StatusCode);
        Assert.Equal(StudioEndpoints.StudioSuspended, await TypeOfAsync(mine));
        Assert.Equal(HttpStatusCode.Forbidden, (await tattooer.GetAsync("/v1/bookings", Ct)).StatusCode);

        // Um convite novo pelo piloto não desfaz a suspensão.
        await app.Admin().PostAsJsonAsync("/v1/admin/pilot/approve", new PilotEmail(email), Ct);
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync($"/v1/public/{studio.Slug}", Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await ReactivateAsync(app.Admin(), studio)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync($"/v1/public/{studio.Slug}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await tattooer.GetAsync("/v1/studio/me", Ct)).StatusCode);

        var detail = await app.Admin().GetFromJsonAsync<AdminStudioDetail>($"/v1/admin/studios/{studio.Id}", Ct);
        Assert.Equal(["studio_reactivated", "studio_suspended", "published"], detail!.Timeline.Select(e => e.Kind));
    }

    [Fact]
    public async Task Reativar_nao_devolve_o_acesso_a_quem_teve_o_convite_revogado()
    {
        var (tattooer, studio, email) = await StudioAsync();
        await app.Admin().PostAsJsonAsync("/v1/admin/pilot/revoke", new PilotEmail(email), Ct);
        await SuspendAsync(app.Admin(), studio);

        await ReactivateAsync(app.Admin(), studio);

        Assert.Equal(HttpStatusCode.Forbidden, (await tattooer.GetAsync("/v1/studio/me", Ct)).StatusCode);
        var detail = await app.Admin().GetFromJsonAsync<AdminStudioDetail>($"/v1/admin/studios/{studio.Id}", Ct);
        Assert.Equal("revoked", detail!.Status);
    }

    [Fact]
    public async Task Suspender_pede_entrada_recente_motivo_e_o_endereco_digitado()
    {
        var (_, studio, _) = await StudioAsync();

        var old = await SuspendAsync(app.Admin(signedInAgo: TimeSpan.FromMinutes(6)), studio);
        Assert.Equal(HttpStatusCode.Unauthorized, old.StatusCode);
        Assert.Equal(AdminAccess.StepUp, await TypeOfAsync(old));
        Assert.Equal(HttpStatusCode.BadRequest, (await SuspendAsync(app.Admin(), studio, reason: "  ")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SuspendAsync(app.Admin(), studio, confirm: "outro")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await ReactivateAsync(app.Admin(), studio)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await app.CreateClient().GetAsync($"/v1/public/{studio.Slug}", Ct)).StatusCode);
    }

    [Fact]
    public async Task Tudo_fica_na_auditoria_que_nao_se_altera()
    {
        var actor = $"auditor-{Guid.NewGuid():N}";
        var admin = app.Admin(actor);
        var (_, studio, email) = await StudioAsync();

        await admin.PostAsync("/v1/admin/session", null, Ct);
        await admin.PostAsync("/v1/admin/session", null, Ct);
        await SuspendAsync(admin, studio, reason: "=HYPERLINK(\"x\")");
        await admin.PostAsJsonAsync("/v1/admin/pilot/revoke", new PilotEmail(email), Ct);

        var mine = (await admin.GetFromJsonAsync<AuditPage>("/v1/admin/audit", Ct))!.Items.Where(a => a.ByYou).ToList();
        Assert.Equal(["pilot_revoked", "studio_suspended", "signed_in"], mine.Select(a => a.Action));
        Assert.DoesNotContain(email, mine[0].Subject);
        var byStudio = await admin.GetFromJsonAsync<AuditPage>(
            $"/v1/admin/audit?studio={studio.Id}&action=studio_suspended", Ct);
        Assert.Single(byStudio!.Items);
        var csv = await admin.GetStringAsync($"/v1/admin/audit.csv?studio={studio.Id}", Ct);
        Assert.Contains("\"'=HYPERLINK(\"\"x\"\")\"", csv);

        foreach (var user in new[] { app.AppConnectionString, app.OwnerConnectionString })
            foreach (var sql in new[] { "UPDATE admin_audit SET reason = 'x'", "DELETE FROM admin_audit" })
            {
                await using var connection = new NpgsqlConnection(user);
                await connection.OpenAsync(Ct);
                await using var command = new NpgsqlCommand(sql, connection);
                await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Ct));
            }
    }

    [Fact]
    public async Task Sistema_responde_mesmo_sem_os_outros_servicos()
    {
        var status = await app.Admin().GetFromJsonAsync<SystemStatus>("/v1/admin/system", Ct);

        Assert.True(status!.Services.Single(s => s.Name == "PostgreSQL").Up);
        Assert.True(status.Services.Single(s => s.Name == "Kafka").Up);
        Assert.False(status.Services.Single(s => s.Name == "Notification").Up);
        Assert.Null(status.DeadLetters.Single(q => q.Name == "Notification").Messages);
        Assert.Null(status.AssistantUse);
    }

    [Fact]
    public async Task Fila_morta_e_reprocessada_e_fica_na_auditoria()
    {
        var store = app.Services.GetRequiredService<IMessageStore>();
        var envelope = new Envelope
        {
            Id = Guid.CreateVersion7(), Data = "{}"u8.ToArray(), MessageType = "mensagem-de-teste",
            ContentType = "application/json", Destination = new Uri("kafka://topic/booking.events")
        };
        await store.Inbox.MoveToDeadLetterStorageAsync(envelope, new InvalidOperationException("falhou"));
        Assert.True(await QueueAsync("Booking") >= 1);

        var booking = (await app.Admin().GetFromJsonAsync<SystemStatus>("/v1/admin/system", Ct))!
            .DeadLetters.Single(q => q.Name == "Booking");
        Assert.NotNull(booking.Oldest);
        Assert.Equal(typeof(InvalidOperationException).FullName, booking.Reason);

        var replayed = await app.Admin().PostAsync("/v1/admin/system/dead-letters/Booking/replay", null, Ct);

        Assert.True((await replayed.Content.ReadFromJsonAsync<DeadLetterCount>(Ct))!.Messages >= 1);
        Assert.Equal(0, await QueueAsync("Booking"));
        var audit = await app.Admin().GetStringAsync("/v1/admin/audit?action=dead_letters_replayed", Ct);
        Assert.Contains("Booking: ", audit);
        Assert.Equal(HttpStatusCode.NotFound,
            (await app.Admin().PostAsync("/v1/admin/system/dead-letters/Outra/replay", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable,
            (await app.Admin().PostAsync("/v1/admin/system/dead-letters/Notification/replay", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await app.CreateClient().PostAsync("/v1/admin/system/dead-letters/Booking/replay", null, Ct)).StatusCode);
    }

    private async Task<int?> QueueAsync(string name) =>
        (await app.Admin().GetFromJsonAsync<SystemStatus>("/v1/admin/system", Ct))!
            .DeadLetters.Single(q => q.Name == name).Messages;
}
