using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Nankora.Booking.Data;
using Nankora.Booking.Studio;
using Npgsql;

namespace Nankora.Tests;

public class QuoteCalculatorTests
{
    private static readonly PriceTable Table = new()
    {
        PricePerCm2 = 4, MinimumPrice = 200, ColorMultiplier = 1.5m, ShadingMultiplier = 1.2m,
        Cm2PerHour = 60, RangePercent = 10,
        BodyPartMultipliers = new() { ["braco"] = 1, ["costela"] = 1.5m }
    };

    private static Quote Calculate(decimal width, decimal height, string part = "braco", bool color = false, bool shading = false) =>
        QuoteCalculator.Calculate(Table, new QuoteInput(width, height, part, color, shading));

    [Fact]
    public void Preco_e_tempo_saem_da_area() =>
        Assert.Equal(new Quote(360, 440, 120), Calculate(10, 10)); // 100 cm² × 4 = 400, ±10%

    [Fact]
    public void Cor_sombra_e_local_multiplicam_preco_e_tempo() =>
        // 100 × 1,5 × 1,5 × 1,2 = 270 cm² equivalentes: 1080 de preço e 4,5 h
        Assert.Equal(new Quote(972, 1188, 270), Calculate(10, 10, "costela", color: true, shading: true));

    [Fact]
    public void Peca_pequena_paga_a_taxa_minima_e_ocupa_meia_hora() =>
        Assert.Equal(new Quote(200, 220, 30), Calculate(2, 2));

    [Fact]
    public void O_tempo_arredonda_para_a_meia_hora_de_cima() =>
        Assert.Equal(90, Calculate(61, 1).EstimatedMinutes);
}

public class StudioTests(BookingApp app) : IClassFixture<BookingApp>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static PriceTableDto Valid(decimal pricePerCm2 = 5) =>
        new(pricePerCm2, 250, 1.3m, 1.2m, 60, 15, new() { ["braco"] = 1 });

    private static object Ask(string part = "braco") => new { widthCm = 10, heightCm = 10, bodyPart = part };

    [Fact]
    public async Task Sem_tabela_nao_ha_orcamento_e_depois_de_publicar_ha()
    {
        var bruno = app.ClientFor(BookingApp.Bruno);
        var anonymous = app.CreateClient();
        using (var db = new NpgsqlConnection(app.OwnerConnectionString))
        {
            await db.OpenAsync(Ct);
            using var delete = new NpgsqlCommand(
                $"SELECT set_config('app.tenant_id', '{BookingApp.Bruno}', false); DELETE FROM price_tables", db);
            await delete.ExecuteNonQueryAsync(Ct);
        }

        var before = await anonymous.PostAsJsonAsync("/v1/public/bruno/quotes", Ask(), Ct);
        Assert.Equal(HttpStatusCode.Conflict, before.StatusCode);
        Assert.Empty((await anonymous.GetFromJsonAsync<PublicStudio>("/v1/public/bruno", Ct))!.BodyParts);

        Assert.Equal(HttpStatusCode.OK, (await bruno.PutAsJsonAsync("/v1/studio/price-table", Valid(), Ct)).StatusCode);

        var after = await anonymous.PostAsJsonAsync("/v1/public/bruno/quotes", Ask(), Ct);
        Assert.Equal(new Quote(425, 575, 120), await after.Content.ReadFromJsonAsync<Quote>(Ct));
        Assert.Equal(["braco"], (await anonymous.GetFromJsonAsync<PublicStudio>("/v1/public/bruno", Ct))!.BodyParts);
    }

    [Fact]
    public async Task Cada_tatuador_le_e_grava_so_a_propria_tabela()
    {
        var ana = app.ClientFor(BookingApp.Ana);
        var bruno = app.ClientFor(BookingApp.Bruno);

        await ana.PutAsJsonAsync("/v1/studio/price-table", Valid(7), Ct);
        await bruno.PutAsJsonAsync("/v1/studio/price-table", Valid(9), Ct);
        await bruno.PutAsJsonAsync("/v1/studio/price-table", Valid(11), Ct); // gravar de novo atualiza

        Assert.Equal(7, (await ana.GetFromJsonAsync<PriceTableDto>("/v1/studio/price-table", Ct))!.PricePerCm2);
        Assert.Equal(11, (await bruno.GetFromJsonAsync<PriceTableDto>("/v1/studio/price-table", Ct))!.PricePerCm2);
    }

    [Theory]
    [InlineData(0, 10, "braco", "widthCm")]
    [InlineData(10, 101, "braco", "heightCm")]
    [InlineData(10, 10, "orelha", "bodyPart")]
    [InlineData(10, 10, "pescoco", "bodyPart")] // existe, mas a tabela não atende
    public async Task Orcamento_recusa_entrada_invalida(int width, int height, string part, string field)
    {
        await app.ClientFor(BookingApp.Ana).PutAsJsonAsync("/v1/studio/price-table", Valid(), Ct);

        var response = await app.CreateClient().PostAsJsonAsync(
            "/v1/public/ana/quotes", new { widthCm = width, heightCm = height, bodyPart = part }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains($"\"{field}\"", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Tabela_invalida_e_recusada_sem_apagar_a_anterior()
    {
        var ana = app.ClientFor(BookingApp.Ana);
        await ana.PutAsJsonAsync("/v1/studio/price-table", Valid(), Ct);
        PriceTableDto[] invalid =
        [
            Valid(0), Valid(1001), Valid(1.005m),
            Valid() with { MinimumPrice = -1 },
            Valid() with { ColorMultiplier = 0 },
            Valid() with { RangePercent = 51 },
            Valid() with { BodyPartMultipliers = null },
            Valid() with { BodyPartMultipliers = [] },
            Valid() with { BodyPartMultipliers = new() { ["orelha"] = 1 } },
            Valid() with { BodyPartMultipliers = new() { ["braco"] = 6 } },
        ];

        foreach (var table in invalid)
            Assert.Equal(HttpStatusCode.BadRequest, (await ana.PutAsJsonAsync("/v1/studio/price-table", table, Ct)).StatusCode);

        Assert.Equal(5, (await ana.GetFromJsonAsync<PriceTableDto>("/v1/studio/price-table", Ct))!.PricePerCm2);
    }

    [Fact]
    public async Task O_perfil_publico_mostra_o_que_o_tatuador_salvou_e_nao_os_dados_de_contato()
    {
        var bruno = app.ClientFor(BookingApp.Bruno);

        var saved = await bruno.PutAsJsonAsync("/v1/studio/profile",
            new Profile("  Bruno Ink Studio ", "Blackwork e fineline.\nAtendo com hora marcada."), Ct);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        var response = await app.CreateClient().GetStringAsync("/v1/public/bruno", Ct);
        Assert.Contains("\"displayName\":\"Bruno Ink Studio\"", response);
        Assert.Contains("Blackwork", response);
        Assert.DoesNotContain("@nankora.test", response);
        var ana = await app.CreateClient().GetFromJsonAsync<PublicStudio>("/v1/public/ana", Ct);
        Assert.Equal("Ana Tattoo", ana!.DisplayName);
    }

    [Fact]
    public async Task Perfil_recusa_nome_com_quebra_de_linha_e_apresentacao_longa()
    {
        var ana = app.ClientFor(BookingApp.Ana);

        foreach (var profile in new[] { new Profile("Ana\nClique aqui", null), new Profile(" ", null), new Profile("Ana", new string('a', 501)) })
            Assert.Equal(HttpStatusCode.BadRequest, (await ana.PutAsJsonAsync("/v1/studio/profile", profile, Ct)).StatusCode);
    }

    [Fact]
    public async Task O_banco_nao_deixa_alterar_o_perfil_de_outro_nem_o_slug()
    {
        await app.CreateClient().GetAsync("/health", Ct); // garante as migrações
        await using var db = new NpgsqlConnection(app.AppConnectionString);
        await db.OpenAsync(Ct);
        await using var tx = await db.BeginTransactionAsync(Ct);
        await using (var other = new NpgsqlCommand(
            $"SELECT set_config('app.tenant_id', '{BookingApp.Ana}', true); UPDATE tenants SET display_name = 'x' WHERE slug = 'bruno'", db, tx))
            Assert.Equal(0, await other.ExecuteNonQueryAsync(Ct));
        await using var slug = new NpgsqlCommand("UPDATE tenants SET slug = 'x' WHERE slug = 'ana'", db, tx);
        var error = await Assert.ThrowsAsync<PostgresException>(() => slug.ExecuteNonQueryAsync(Ct));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
    }

    [Theory]
    [InlineData("/v1/studio/me")]
    [InlineData("/v1/studio/profile")]
    [InlineData("/v1/studio/price-table")]
    public async Task Rotas_do_estudio_exigem_um_tatuador(string path)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.CreateClient().GetAsync(path, Ct)).StatusCode);
        // Sem papel nenhum: quem manda é o vínculo com o estúdio (ADR 0025).
        var semPapel = app.ClientWith(new Claim("sub", "a1000000-0000-4000-8000-000000000001"));
        Assert.NotEqual(HttpStatusCode.Forbidden, (await semPapel.GetAsync(path, Ct)).StatusCode);
        var semEstudio = app.ClientWith(new Claim("sub", "alguem"), new Claim("roles", "tatuador"));
        var recusa = await semEstudio.GetAsync(path, Ct);
        Assert.Equal(HttpStatusCode.Forbidden, recusa.StatusCode);
        Assert.Equal("application/problem+json", recusa.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Corpo_ilegivel_recebe_400()
    {
        var body = new StringContent("{ isso nao e json", System.Text.Encoding.UTF8, "application/json");
        var response = await app.ClientFor(BookingApp.Ana).PutAsync("/v1/studio/profile", body, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Cada_tatuador_ve_o_proprio_estudio()
    {
        var ana = await app.ClientFor(BookingApp.Ana).GetFromJsonAsync<MyStudio>("/v1/studio/me", Ct);
        var bruno = await app.ClientFor(BookingApp.Bruno).GetFromJsonAsync<MyStudio>("/v1/studio/me", Ct);
        Assert.Equal("ana", ana!.Slug);
        Assert.Equal("bruno", bruno!.Slug);
    }
}
