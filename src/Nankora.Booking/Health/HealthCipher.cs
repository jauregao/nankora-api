using System.Security.Cryptography;

namespace Nankora.Booking.Health;

/// <summary>
/// AES-GCM com a chave de <c>Health:Key</c> (32 bytes em base64). O pedido entra como dado associado: o
/// conteúdo de uma ficha não abre se for copiado para a linha de outra.
/// </summary>
public class HealthCipher(IConfiguration configuration)
{
    private const int NonceSize = 12;
    private const int TagSize = 16;

    private byte[] Key => Convert.FromBase64String(configuration["Health:Key"]
        ?? throw new InvalidOperationException("Falta a chave Health:Key das fichas de saúde."));

    public byte[] Protect(Guid orderId, byte[] plain)
    {
        var result = new byte[NonceSize + TagSize + plain.Length];
        RandomNumberGenerator.Fill(result.AsSpan(0, NonceSize));
        using var aes = new AesGcm(Key, TagSize);
        aes.Encrypt(result.AsSpan(0, NonceSize), plain, result.AsSpan(NonceSize + TagSize),
            result.AsSpan(NonceSize, TagSize), orderId.ToByteArray());
        return result;
    }

    public byte[] Open(Guid orderId, byte[] data)
    {
        var plain = new byte[data.Length - NonceSize - TagSize];
        using var aes = new AesGcm(Key, TagSize);
        aes.Decrypt(data.AsSpan(0, NonceSize), data.AsSpan(NonceSize + TagSize), data.AsSpan(NonceSize, TagSize), plain,
            orderId.ToByteArray());
        return plain;
    }
}
