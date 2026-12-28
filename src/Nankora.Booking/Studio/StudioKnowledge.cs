using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Nankora.Booking.Data;

namespace Nankora.Booking.Studio;

public record KnowledgeSection(string Title, string Text);

public record Knowledge(string StudioName, IReadOnlyList<KnowledgeSection> Sections);

/// <summary>
/// O que o assistente pode saber de um estúdio. A chave Pix e o nome do recebedor ficam de fora, e telefone,
/// e-mail ou documento escritos em campo livre são apagados: o texto vai para o modelo.
/// </summary>
public static partial class StudioKnowledge
{
    public const string Policy = "studio-knowledge";

    private static readonly CultureInfo Brazil = CultureInfo.GetCultureInfo("pt-BR");
    private static readonly string[] WeekDays = ["domingo", "segunda", "terça", "quarta", "quinta", "sexta", "sábado"];
    private static readonly Dictionary<string, string> Parts = new()
    {
        ["antebraco"] = "antebraço", ["braco"] = "braço", ["coxa"] = "coxa", ["costas"] = "costas",
        ["costela"] = "costela", ["mao"] = "mão", ["pe"] = "pé", ["peito"] = "peito", ["perna"] = "perna",
        ["pescoco"] = "pescoço"
    };

    public static void MapStudioKnowledge(this IEndpointRouteBuilder app) =>
        // Só para o Assistant. O gateway não encaminha /internal (ADR 0014).
        app.MapGet("/internal/v1/studios/{tenantId:guid}/knowledge", GetAsync).RequireAuthorization(Policy);

    private static async Task<IResult> GetAsync(Guid tenantId, BookingDbContext db, CancellationToken ct)
    {
        var tenant = await db.Tenants.AsNoTracking().SingleOrDefaultAsync(t => t.Id == tenantId && t.PublishedAt != null, ct);
        if (tenant is null)
            return Results.NotFound();

        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var json = await db.Database.SqlQuery<string>($"SELECT data::text AS \"Value\" FROM studio_settings")
            .SingleOrDefaultAsync(ct);
        var data = json is null ? null : JsonSerializer.Deserialize<OnboardingData>(json, JsonSerializerOptions.Web);
        var table = await db.PriceTables.AsNoTracking().SingleOrDefaultAsync(ct);
        return Results.Ok(new Knowledge(Redact(tenant.DisplayName), Sections(tenant, data, table).ToList()));
    }

    internal static IEnumerable<KnowledgeSection> Sections(Tenant tenant, OnboardingData? data, PriceTable? table)
    {
        var about = new List<string>();
        if (tenant.City is not null)
            about.Add($"Fica em {tenant.City}.");
        if (tenant.Bio is not null)
            about.Add(tenant.Bio);
        if (tenant.MinimumAge is { } age)
            about.Add($"Idade mínima para tatuar: {age} anos.");

        var prices = new List<string>();
        if (table is not null)
        {
            prices.Add(string.Create(Brazil, $"Preço mínimo de uma tatuagem: {table.MinimumPrice:C}."));
            var parts = table.BodyPartMultipliers.Keys.Order().Select(p => Parts.GetValueOrDefault(p, p));
            prices.Add($"Locais do corpo atendidos: {string.Join(", ", parts)}.");
            prices.Add("O valor exato depende de tamanho, local, cor e sombra, e é confirmado pelo tatuador no orçamento.");
        }

        var deposit = new List<string>();
        if (data?.Deposit is { Value: { } value } d)
            deposit.Add(d.Type == "percent"
                ? string.Create(Brazil, $"Para garantir o horário é preciso adiantar um sinal de {value:0.##}% do orçamento, pago por Pix.")
                : string.Create(Brazil, $"Para garantir o horário é preciso adiantar um sinal de {value:C}, pago por Pix."));
        if (data?.Deposit?.DeadlineHours is { } hours)
            deposit.Add($"Prazo para pagar o sinal: {hours} horas.");

        var hoursText = new List<string>();
        if (data?.Schedule is { Days: { Count: > 0 } days } schedule)
        {
            hoursText.AddRange(days.OrderBy(x => x.Day).Select(x => $"Atende {WeekDays[x.Day]}, das {x.From} às {x.To}."));
            if (schedule.LunchFrom is not null)
                hoursText.Add($"Intervalo das {schedule.LunchFrom} às {schedule.LunchTo}.");
            if (schedule.NoticeDays is { } notice)
                hoursText.Add($"Antecedência mínima para marcar: {notice} dias.");
            if (schedule.ReplyDays is { } reply)
                hoursText.Add($"O tatuador responde pedidos em até {reply} dias.");
        }

        var sections = new List<(string Title, string? Text)>
        {
            ("Sobre o estúdio", string.Join("\n", about)),
            ("Preços e locais do corpo", string.Join("\n", prices)),
            ("Sinal (valor adiantado para reservar)", string.Join("\n", deposit)),
            ("Dias e horários de atendimento", string.Join("\n", hoursText)),
            ("Cuidados antes da sessão", data?.Care?.Before),
            ("Cuidados depois da sessão", data?.Care?.After),
            ("Avisos", data?.Care?.Warnings),
            ("Remarcação", data?.Policies?.Reschedule),
            ("Cancelamento", data?.Policies?.Cancel),
            ("Falta", data?.Policies?.NoShow)
        };
        foreach (var faq in data?.Policies?.Faq ?? [])
            sections.Add(("Pergunta frequente", $"{faq.Question}\n{faq.Answer}"));

        return sections.Where(s => !string.IsNullOrWhiteSpace(s.Text))
            .Select(s => new KnowledgeSection(s.Title, Redact(s.Text!.Trim())));
    }

    internal static string Redact(string text) => Numbers().Replace(Emails().Replace(text, "[removido]"), "[removido]");

    [GeneratedRegex(@"[^\s@]+@[^\s@]+\.[^\s@]+")]
    private static partial Regex Emails();

    // Oito dígitos ou mais, com a pontuação de telefone e documento no meio.
    [GeneratedRegex(@"\+?\(?\d(?:[ .()/-]{0,2}\d){7,}")]
    private static partial Regex Numbers();
}
