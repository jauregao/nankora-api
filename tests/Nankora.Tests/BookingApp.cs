using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Headers;
using System.Security.Claims;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using DotNet.Testcontainers.Builders;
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
        .WithResourceMapping(FilePath.Of(Repository.File("infra/postgres/init.sh")), DirectoryPath.Of("/docker-entrypoint-initdb.d/"))
        .Build();

    private readonly KafkaContainer _kafka = new KafkaBuilder("apache/kafka:4.4.0").Build();

    public string KafkaServers => _kafka.GetBootstrapAddress();

    public string AppConnectionString => ConnectionString("booking_app");

    public string OwnerConnectionString => ConnectionString("booking_owner");

    public async ValueTask InitializeAsync()
    {
        await Task.WhenAll(_postgres.StartAsync(), _kafka.StartAsync());

        using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = KafkaServers }).Build();
        await admin.CreateTopicsAsync([new TopicSpecification { Name = "booking.events", NumPartitions = 3, ReplicationFactor = 1 }]);
    }

    public HttpClient ClientFor(Guid tenantId) => ClientWith(new Claim("tenant_id", tenantId.ToString()));

    public HttpClient ClientWith(params Claim[] claims)
    {
        var token = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            issuer: "nankora-tests",
            audience: "booking-api",
            claims: claims,
            expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: new SigningCredentials(_key, SecurityAlgorithms.HmacSha256)));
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
        builder.ConfigureTestServices(services => services.PostConfigure<JwtBearerOptions>(
            JwtBearerDefaults.AuthenticationScheme, options =>
            {
                options.Configuration = new OpenIdConnectConfiguration { Issuer = "nankora-tests" };
                options.ConfigurationManager = null;
                options.TokenValidationParameters.ValidIssuer = "nankora-tests";
                options.TokenValidationParameters.IssuerSigningKey = _key;
            }));
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await _postgres.DisposeAsync();
        await _kafka.DisposeAsync();
    }

    private string ConnectionString(string user) =>
        $"Host={_postgres.Hostname};Port={_postgres.GetMappedPublicPort(5432)};Database=nankora_booking;Username={user};Password={Password}";
}
