using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Headers;
using System.Security.Claims;
using Amazon.Runtime;
using Amazon.S3;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Nankora.Booking.Data;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Testcontainers.Kafka;
using Testcontainers.PostgreSql;

namespace Nankora.Tests;

/// <summary>Booking de verdade, com PostgreSQL e Kafka em contêineres. Só o Keycloak é trocado por uma chave de teste.</summary>
public class BookingApp : WebApplicationFactory<BookingDbContext>, IAsyncLifetime
{
    public static readonly Guid Ana = Guid.Parse("0f8b6c1e-3a52-4d7e-9b0a-5c2f1e7d4a10");
    public static readonly Guid Bruno = Guid.Parse("5b2e9a77-1c04-4f0e-8a6d-3d9c2e4b7f21");

    private const string Password = "somente-teste";
    private readonly SymmetricSecurityKey _key = new(Guid.NewGuid().ToByteArray().Concat(Guid.NewGuid().ToByteArray()).ToArray());

    // O mesmo init.sh do Compose: os testes usam os mesmos usuários e permissões.
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("pgvector/pgvector:1.0.0-pg18")
        .WithEnvironment("BOOKING_OWNER_PASSWORD", Password)
        .WithEnvironment("BOOKING_APP_PASSWORD", Password)
        .WithEnvironment("NOTIFICATION_DB_PASSWORD", Password)
        .WithEnvironment("ASSISTANT_DB_PASSWORD", Password)
        .WithResourceMapping(FilePath.Of(Repository.File("infra/postgres/init.sh")), DirectoryPath.Of("/docker-entrypoint-initdb.d/"))
        .Build();

    private readonly KafkaContainer _kafka = new KafkaBuilder("apache/kafka:4.4.0").Build();

    private readonly IContainer _storage = new ContainerBuilder("chrislusf/seaweedfs:4.59")
        .WithEnvironment("AWS_ACCESS_KEY_ID", "nankora")
        .WithEnvironment("AWS_SECRET_ACCESS_KEY", Password)
        .WithEnvironment("S3_BUCKET", "comprovantes")
        .WithCommand("mini", "-dir=/data", "-master.volumeSizeLimitMB=64")
        .WithPortBinding(8333, true)
        .Build();

    private string StorageUrl => $"http://{_storage.Hostname}:{_storage.GetMappedPublicPort(8333)}";

    public string KafkaServers => _kafka.GetBootstrapAddress();

    public string AppConnectionString => ConnectionString("booking_app");

    public string OwnerConnectionString => ConnectionString("booking_owner");

    public string AssistantConnectionString =>
        $"Host={_postgres.Hostname};Port={_postgres.GetMappedPublicPort(5432)};Database=nankora_assistant;Username=assistant_app;Password={Password}";

    public async ValueTask InitializeAsync()
    {
        await Task.WhenAll(_postgres.StartAsync(), _kafka.StartAsync(), _storage.StartAsync());
        await WaitForBucketAsync();

        using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = KafkaServers }).Build();
        await admin.CreateTopicsAsync([new TopicSpecification { Name = "booking.events", NumPartitions = 3, ReplicationFactor = 1 },
            new TopicSpecification { Name = "studio.events", NumPartitions = 3, ReplicationFactor = 1 }]);
    }

    /// <summary>Cliente logado como o tatuador daquele estúdio.</summary>
    public HttpClient ClientFor(Guid tenantId) => ClientWith(
        new Claim("sub", tenantId == Ana ? "a1000000-0000-4000-8000-000000000001" : "a1000000-0000-4000-8000-000000000002"),
        new Claim("roles", "tatuador"));

    /// <summary>Aprova o e-mail no piloto, como a administração faria.</summary>
    public void Invite(string email)
    {
        _ = Server; // o host migra o banco ao subir
        using var connection = new Npgsql.NpgsqlConnection(AppConnectionString);
        connection.Open();
        using var command = new Npgsql.NpgsqlCommand(
            "INSERT INTO pilot_access (email, status, requested_at, decided_at) VALUES (@email, 'Approved', now(), now()) ON CONFLICT DO NOTHING",
            connection);
        command.Parameters.AddWithValue("email", email.ToLowerInvariant());
        command.ExecuteNonQuery();
    }

    /// <summary>Quem administra: token do realm admin, com a entrada há <paramref name="signedInAgo"/>.</summary>
    public HttpClient Admin(string sub = "admin-teste", TimeSpan? signedInAgo = null) => ClientFrom(AdminIssuer,
        new Claim("sub", sub), new Claim("roles", "admin"), new Claim("azp", "nankora-admin"),
        new Claim("auth_time", DateTimeOffset.UtcNow.Subtract(signedInAgo ?? TimeSpan.Zero).ToUnixTimeSeconds().ToString(),
            ClaimValueTypes.Integer64));

    public const string AdminIssuer = "nankora-admin-tests";
    private readonly SymmetricSecurityKey _adminKey = new(Guid.NewGuid().ToByteArray().Concat(Guid.NewGuid().ToByteArray()).ToArray());

    public HttpClient ClientWith(params Claim[] claims) => ClientFrom("nankora-tests", claims);

    public HttpClient ClientFrom(string issuer, params Claim[] claims)
    {
        var token = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            issuer: issuer,
            audience: "booking-api",
            claims: claims,
            expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: new SigningCredentials(issuer == AdminIssuer ? _adminKey : _key, SecurityAlgorithms.HmacSha256)));
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Booking", AppConnectionString);
        builder.UseSetting("ConnectionStrings:BookingOwner", ConnectionString("booking_owner"));
        builder.UseSetting("Database:MigrateOnStartup", "true");
        builder.UseSetting("Database:SeedDevelopmentTenants", "true");
        builder.UseSetting("Kafka:BootstrapServers", KafkaServers);
        builder.UseSetting("Storage:ServiceUrl", StorageUrl);
        builder.UseSetting("Storage:AccessKey", "nankora");
        builder.UseSetting("Storage:Bucket", "comprovantes");
        builder.UseSetting("STORAGE_SECRET_KEY", Password);
        builder.UseSetting("Web:BaseUrl", "http://web.test");
        // Sem isto o lembrete da taxa dependeria da hora em que os testes rodam.
        builder.UseSetting("StudioFee:ReminderHour", "0");
        // Endereços sem ninguém: os outros serviços aparecem fora do ar, mesmo com eles ligados na máquina.
        builder.UseSetting("Admin:NotificationBaseUrl", "http://127.0.0.1:1/");
        builder.UseSetting("Admin:AssistantBaseUrl", "http://127.0.0.1:1/");
        builder.ConfigureTestServices(TrustTestTokens);
    }

    /// <summary>Faz um serviço aceitar os tokens destes testes no lugar dos do Keycloak.</summary>
    public void TrustTestTokens(IServiceCollection services)
    {
        Trust(services, JwtBearerDefaults.AuthenticationScheme, "nankora-tests", _key);
        Trust(services, "admin", AdminIssuer, _adminKey);
    }

    private static void Trust(IServiceCollection services, string scheme, string issuer, SecurityKey key) =>
        services.PostConfigure<JwtBearerOptions>(scheme, options =>
        {
            options.Configuration = new OpenIdConnectConfiguration { Issuer = issuer };
            options.ConfigurationManager = null;
            options.TokenValidationParameters.ValidIssuer = issuer;
            options.TokenValidationParameters.IssuerSigningKey = key;
        });

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await _postgres.DisposeAsync();
        await _kafka.DisposeAsync();
        await _storage.DisposeAsync();
    }

    /// <summary>O bucket é criado alguns segundos depois de o contêiner ligar.</summary>
    private async Task WaitForBucketAsync()
    {
        using var s3 = new AmazonS3Client(new BasicAWSCredentials("nankora", Password),
            new AmazonS3Config { ServiceURL = StorageUrl, ForcePathStyle = true, MaxErrorRetry = 0 });
        var deadline = DateTime.UtcNow.AddSeconds(90);
        while (true)
        {
            try
            {
                if ((await s3.ListBucketsAsync()).Buckets?.Any(b => b.BucketName == "comprovantes") == true)
                    return;
            }
            catch (Exception e) when (e is AmazonServiceException or HttpRequestException or IOException && DateTime.UtcNow < deadline)
            {
            }
            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException("O armazenamento de teste não ficou pronto.");
            await Task.Delay(500);
        }
    }

    private string ConnectionString(string user) =>
        $"Host={_postgres.Hostname};Port={_postgres.GetMappedPublicPort(5432)};Database=nankora_booking;Username={user};Password={Password}";
}
