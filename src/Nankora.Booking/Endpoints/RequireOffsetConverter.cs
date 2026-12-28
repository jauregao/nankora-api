using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Nankora.Booking.Endpoints;

/// <summary>
/// Sem fuso, o padrão do .NET assume o do servidor, e o horário muda de lugar sem ninguém perceber.
/// Aqui o horário sem fuso vira o valor vazio, que a validação recusa com o nome do campo.
/// </summary>
public partial class RequireOffsetConverter : JsonConverter<DateTimeOffset>
{
    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var value = reader.GetDateTimeOffset();
        return Offset().IsMatch(reader.GetString()!) ? value : default;
    }

    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value);

    [GeneratedRegex(@"(Z|[+-]\d\d:?\d\d)$", RegexOptions.IgnoreCase)]
    private static partial Regex Offset();
}
