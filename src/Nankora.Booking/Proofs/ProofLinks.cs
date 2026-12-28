using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Nankora.Booking.Proofs;

public record ProofToken(Guid TenantId, Guid BookingId);

/// <summary>
/// Link mágico: o cliente não tem conta. O token vale para uma reserva só, expira e é assinado (HMAC), então
/// não dá para montar o de outra pessoa. Não é guardado em lugar nenhum.
/// </summary>
public class ProofLinks(IConfiguration configuration, TimeProvider clock)
{
    private const int PayloadSize = 16 + 16 + 8;

    public string Create(Guid tenantId, Guid bookingId, DateTimeOffset expiresAt)
    {
        var payload = new byte[PayloadSize];
        tenantId.TryWriteBytes(payload);
        bookingId.TryWriteBytes(payload.AsSpan(16));
        BinaryPrimitives.WriteInt64BigEndian(payload.AsSpan(32), expiresAt.ToUnixTimeSeconds());
        return $"{Base64Url.EncodeToString(payload)}.{Base64Url.EncodeToString(Sign(payload))}";
    }

    public ProofToken? Read(string? token)
    {
        if (token is not { Length: > 0 and < 200 } || token.Split('.') is not [var data, var signature]
            || !Base64Url.IsValid(data) || !Base64Url.IsValid(signature))
            return null;

        var payload = Base64Url.DecodeFromChars(data);
        if (payload.Length != PayloadSize
            || !CryptographicOperations.FixedTimeEquals(Sign(payload), Base64Url.DecodeFromChars(signature)))
            return null;
        if (BinaryPrimitives.ReadInt64BigEndian(payload.AsSpan(32)) < clock.GetUtcNow().ToUnixTimeSeconds())
            return null;

        return new ProofToken(new Guid(payload.AsSpan(0, 16)), new Guid(payload.AsSpan(16, 16)));
    }

    private byte[] Sign(byte[] payload)
    {
        var key = configuration["MAGIC_LINK_KEY"];
        if (key is not { Length: >= 32 })
            throw new InvalidOperationException("MAGIC_LINK_KEY precisa ter 32 caracteres ou mais.");
        return HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), payload);
    }
}
