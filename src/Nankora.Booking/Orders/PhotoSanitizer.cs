using System.Buffers.Binary;

namespace Nankora.Booking.Orders;

/// <summary>
/// Tira da foto o que ela conta além da imagem: local, aparelho, data e textos. Não recodifica: só descarta os
/// blocos de metadados. Devolve nulo para o que não é JPEG nem PNG inteiro.
/// </summary>
public static class PhotoSanitizer
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static (byte[] Content, string ContentType)? Clean(ReadOnlySpan<byte> content) =>
        content.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? Jpeg(content) is { } jpeg ? (jpeg, "image/jpeg") : null
        : content.StartsWith(PngSignature) ? Png(content) is { } png ? (png, "image/png") : null
        : null;

    private static byte[]? Jpeg(ReadOnlySpan<byte> source)
    {
        var clean = new MemoryStream(source.Length);
        clean.Write(source[..2]); // SOI
        var at = 2;
        while (at + 2 <= source.Length)
        {
            if (source[at] != 0xFF)
                return null;
            var marker = source[at + 1];
            if (marker == 0xFF) // preenchimento entre segmentos
            {
                at++;
                continue;
            }
            if (marker == 0xD9)
            {
                // O que vier depois do fim (vídeo da "foto em movimento", outra imagem) fica de fora.
                clean.Write(source.Slice(at, 2));
                return clean.ToArray();
            }
            if (at + 4 > source.Length)
                return null;
            var length = BinaryPrimitives.ReadUInt16BigEndian(source[(at + 2)..]);
            if (length < 2 || at + 2 + length > source.Length)
                return null;
            var segment = source.Slice(at, 2 + length);
            // APP1 a APP15 e comentários levam os metadados; o APP2 com perfil de cor fica, senão a cor muda.
            var metadata = marker == 0xFE || marker is >= 0xE1 and <= 0xEF
                && !(marker == 0xE2 && segment[4..].StartsWith("ICC_PROFILE\0"u8));
            if (marker == 0xE1 && Orientation(segment[4..]) is { } orientation and > 1 and <= 8)
                clean.Write(OrientationOnly(orientation));
            else if (!metadata)
                clean.Write(segment);
            at += segment.Length;
            if (marker != 0xDA)
                continue;
            // Dados da imagem: seguem até o próximo marcador de verdade (FF00 e os de reinício fazem parte).
            var end = at;
            while (end + 1 < source.Length
                   && !(source[end] == 0xFF && source[end + 1] is not (0x00 or (>= 0xD0 and <= 0xD7))))
                end++;
            clean.Write(source[at..end]);
            at = end;
        }
        return null;
    }

    /// <summary>A orientação do EXIF: sem ela a foto do celular aparece deitada.</summary>
    private static ushort? Orientation(ReadOnlySpan<byte> exif)
    {
        if (!exif.StartsWith("Exif\0\0"u8) || exif.Length < 14)
            return null;
        var tiff = exif[6..];
        var little = tiff[0] == 'I';
        ushort Short(ReadOnlySpan<byte> b) =>
            little ? BinaryPrimitives.ReadUInt16LittleEndian(b) : BinaryPrimitives.ReadUInt16BigEndian(b);
        var offset = little ? BinaryPrimitives.ReadUInt32LittleEndian(tiff[4..]) : BinaryPrimitives.ReadUInt32BigEndian(tiff[4..]);
        if (offset > tiff.Length - 2)
            return null;
        var entries = Short(tiff[(int)offset..]);
        for (var i = 0; i < entries; i++)
        {
            var entry = (int)offset + 2 + i * 12;
            if (entry + 12 > tiff.Length)
                return null;
            if (Short(tiff[entry..]) == 0x0112)
                return Short(tiff[(entry + 8)..]);
        }
        return null;
    }

    /// <summary>Um EXIF novo, só com a orientação.</summary>
    private static byte[] OrientationOnly(ushort orientation) =>
    [
        0xFF, 0xE1, 0x00, 0x22, (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0,
        (byte)'M', (byte)'M', 0, 42, 0, 0, 0, 8,
        0, 1, 0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, (byte)orientation, 0, 0,
        0, 0, 0, 0
    ];

    private static byte[]? Png(ReadOnlySpan<byte> source)
    {
        var clean = new MemoryStream(source.Length);
        clean.Write(PngSignature);
        var at = PngSignature.Length;
        while (at + 12 <= source.Length)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(source[at..]);
            if (length > source.Length - at - 12)
                return null;
            var chunk = source.Slice(at, (int)length + 12);
            var type = chunk.Slice(4, 4);
            if (!type.SequenceEqual("eXIf"u8) && !type.SequenceEqual("tEXt"u8) && !type.SequenceEqual("zTXt"u8)
                && !type.SequenceEqual("iTXt"u8) && !type.SequenceEqual("tIME"u8))
                clean.Write(chunk);
            if (type.SequenceEqual("IEND"u8))
                return clean.ToArray();
            at += chunk.Length;
        }
        return null;
    }
}
