using Nankora.Booking.Admin;
using Nankora.Booking.Data;
using Nankora.Booking.Endpoints;
using Nankora.Booking.Events;
using Nankora.Booking.Expiration;
using Nankora.Booking.Orders;
using Nankora.Booking.Privacy;
using Nankora.Booking.Proofs;
using Nankora.Booking.Studio;
using Nankora.Booking.StudioFees;
using Nankora.ServiceDefaults;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Wolverine;
using Wolverine.EntityFrameworkCore;
using Wolverine.Kafka;
using Wolverine.Postgresql;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults("nankora-booking");
var config = builder.Configuration;

var appConnection = config.ConnectionString("Booking", "BOOKING_APP_PASSWORD");

builder.Services.AddDbContextWithWolverineIntegration<BookingDbContext>(o => o.UseNpgsql(appConnection), "wolverine");

builder.Host.UseWolverine(options =>
{
    options.ServiceName = "nankora-booking";
    options.PersistMessagesWithPostgresql(appConnection, "wolverine");
    options.UseEntityFrameworkCoreTransactions();
    options.UseKafka(config["Kafka:BootstrapServers"]!);
    options.PublishMessage<StudioKnowledgeChanged>().ToKafkaTopic("studio.events").UseDurableOutbox();
    options.PublishMessage<StudioDeleted>().ToKafkaTopic("studio.events").UseDurableOutbox();
    options.PublishMessage<OrderChanged>().ToKafkaTopic("booking.events").UseDurableOutbox();
    options.PublishMessage<BookingExpired>().ToKafkaTopic("booking.events").UseDurableOutbox();
    options.PublishMessage<ProofSubmitted>().ToKafkaTopic("booking.events").UseDurableOutbox();
    options.PublishMessage<BookingConfirmed>().ToKafkaTopic("booking.events").UseDurableOutbox();
    options.PublishMessage<ProofRejected>().ToKafkaTopic("booking.events").UseDurableOutbox();
    options.PublishMessage<ProofReviewReminderDue>().ToKafkaTopic("booking.events").UseDurableOutbox();
    options.PublishMessage<StudioFeeReminderDue>().ToKafkaTopic("booking.events").UseDurableOutbox();
    options.PublishMessage<DailyAgendaDue>().ToKafkaTopic("booking.events").UseDurableOutbox();
});

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
{
    options.Authority = config["Auth:Authority"];
    options.Audience = "booking-api";
    options.MapInboundClaims = false;
    options.TokenValidationParameters.RoleClaimType = "roles";
    options.RequireHttpsMetadata = !builder.Environment.IsDevelopment();
});

builder.Services.AddAuthorizationBuilder()
    // Tatuador é quem tem estúdio (ADR 0025): aqui só se exige sessão, e cada rota procura o estúdio.
    .AddPolicy(BookingEndpoints.TattooerPolicy, p => p.RequireAuthenticatedUser().RequireClaim("sub"))
    .AddPolicy(BookingEndpoints.InternalPolicy, p => p.RequireRole("booking-internal"))
    .AddPolicy(StudioKnowledge.Policy, p => p.RequireRole("studio-knowledge"))
    .AddPolicy(OrderEndpoints.ClientPolicy, p => p.RequireClaim("sub").RequireClaim("email")
        .RequireAssertion(c => string.Equals(c.User.FindFirst("email_verified")?.Value, "true",
            StringComparison.OrdinalIgnoreCase)));

// Área admin: outro realm, com segundo fator obrigatório (ADR 0033).
builder.Services.AddAdminAccess(config, builder.Environment.IsDevelopment());

// Todo erro sai como application/problem+json, inclusive 401, 403 e 404 sem corpo (docs/api).
builder.Services.AddProblemDetails();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ProofStorage>();
builder.Services.AddSingleton<ExpirationService>();
builder.Services.AddHostedService(services => services.GetRequiredService<ExpirationService>());
builder.Services.AddSingleton<RetentionService>();
builder.Services.AddHostedService(services => services.GetRequiredService<RetentionService>());
builder.Services.AddSingleton<FeeReminderService>();
builder.Services.AddHostedService(services => services.GetRequiredService<FeeReminderService>());
builder.Services.AddSingleton<IAccounts, KeycloakAccounts>();
builder.Services.AddServiceClient(KeycloakAccounts.ClientName, new Uri(config["Auth:Authority"] ?? "http://localhost:8080/realms/nankora"),
    "nankora-booking", "BOOKING_CLIENT_SECRET");
builder.Services.AddHealthChecks().AddDbContextCheck<BookingDbContext>();

if (config.GetValue<bool>("Database:MigrateOnStartup"))
{
    await DatabaseSetup.MigrateAsync(
        config.ConnectionString("BookingOwner", "BOOKING_OWNER_PASSWORD"),
        config.GetValue<bool>("Database:SeedDevelopmentTenants"));
}

var app = builder.Build();

// Sem o seletor, uma entrada que nem chega a ser lida viraria 500.
app.UseExceptionHandler(new ExceptionHandlerOptions
{
    StatusCodeSelector = e => e is BadHttpRequestException bad ? bad.StatusCode : StatusCodes.Status500InternalServerError
});
app.UseStatusCodePages();
app.UseAuthentication();
app.UseAuthorization();
app.MapHealthChecks("/health");
app.MapBookingEndpoints();
app.MapStudioEndpoints();
app.MapStudioKnowledge();
app.MapAgendaSummary();
app.MapProofEndpoints();
app.MapReviewEndpoints();
app.MapScheduleEndpoints();
app.MapPilotEndpoints();
app.MapStudioAdminEndpoints();
app.MapAuditEndpoints();
app.MapSystemEndpoints();
app.MapOrderEndpoints();
app.MapSessionEndpoints();
app.MapPanelEndpoints();
app.MapBillingEndpoints();
app.MapStudioFeeEndpoints();
app.MapShowcaseEndpoints();
app.MapPageEndpoints();
app.MapExportEndpoints();
app.MapDeletionEndpoints();

app.Run();

