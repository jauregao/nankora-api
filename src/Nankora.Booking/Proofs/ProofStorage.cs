using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;

namespace Nankora.Booking.Proofs;

/// <summary>Bucket privado com API S3: SeaweedFS local, Cloudflare R2 em produção (ADR 0007).</summary>
public sealed class ProofStorage(IConfiguration configuration) : IDisposable
{
    private readonly AmazonS3Client _client = new(
        new BasicAWSCredentials(configuration["Storage:AccessKey"], configuration["STORAGE_SECRET_KEY"]),
        new AmazonS3Config
        {
            ServiceURL = configuration["Storage:ServiceUrl"],
            ForcePathStyle = true,
            // Os servidores compatíveis com S3 não aceitam os checksums extras que o SDK manda por padrão.
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED
        });

    private string Bucket => configuration["Storage:Bucket"]!;

    public async Task SaveAsync(string key, Stream content, string contentType, CancellationToken ct) =>
        await _client.PutObjectAsync(
            new PutObjectRequest { BucketName = Bucket, Key = key, InputStream = content, ContentType = contentType }, ct);

    public async Task<Stream> OpenAsync(string key, CancellationToken ct) =>
        (await _client.GetObjectAsync(Bucket, key, ct)).ResponseStream;

    /// <summary>Nulo quando não há arquivo com esse nome.</summary>
    public async Task<(Stream Content, string ContentType)?> FindAsync(string key, CancellationToken ct)
    {
        try
        {
            var found = await _client.GetObjectAsync(Bucket, key, ct);
            return (found.ResponseStream, found.Headers.ContentType);
        }
        catch (AmazonS3Exception e) when (e.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task DeleteAsync(string key, CancellationToken ct) => await _client.DeleteObjectAsync(Bucket, key, ct);

    public void Dispose() => _client.Dispose();
}
