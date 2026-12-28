using Nankora.Booking.Data;

namespace Nankora.Booking.Studio;

public record QuoteInput(decimal WidthCm, decimal HeightCm, string BodyPart, bool Color, bool Shading);

public record Quote(decimal MinPrice, decimal MaxPrice, int EstimatedMinutes);

/// <summary>Orçamento determinístico (ADR 0013): mesma entrada e mesma tabela, mesmo resultado.</summary>
public static class QuoteCalculator
{
    /// <summary>Partes do corpo que a plataforma conhece. Cada tatuador escolhe quais atende.</summary>
    public static readonly IReadOnlyList<string> BodyParts =
        ["antebraco", "braco", "coxa", "costas", "costela", "mao", "pe", "peito", "perna", "pescoco"];

    /// <summary>Quem chama garante que a tabela atende a parte do corpo pedida.</summary>
    public static Quote Calculate(PriceTable table, QuoteInput input)
    {
        var factor = table.BodyPartMultipliers[input.BodyPart]
            * (input.Color ? table.ColorMultiplier : 1)
            * (input.Shading ? table.ShadingMultiplier : 1);
        var area = input.WidthCm * input.HeightCm * factor;

        var price = Math.Max(table.MinimumPrice, area * table.PricePerCm2);
        var margin = price * table.RangePercent / 100;
        // Meia hora é a menor fatia de agenda.
        var halfHours = Math.Max(1, (int)Math.Ceiling(area / table.Cm2PerHour * 2));

        return new Quote(
            Money(Math.Max(table.MinimumPrice, price - margin)),
            Money(price + margin),
            halfHours * 30);
    }

    private static decimal Money(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
}
