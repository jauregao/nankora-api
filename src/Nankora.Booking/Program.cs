using Nankora.Booking.Data;
using Nankora.Booking.Endpoints;
using Nankora.Booking.Events;
using Nankora.Booking.Expiration;
using Nankora.Booking.Proofs;
using Nankora.Booking.Studio;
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
    options.PublishMessage<BookingRequested>().ToKafkaTopic("booking.events").UseDurableOutbox();
    options.PublishMessage<BookingExpired>().ToKafkaTopic("booking.events").UseDurableOutbox();
    options.PublishMessage<ProofSubmitted>().ToKafkaTopic("booking.events").UseDurableOutbox();
    options.PublishMessage<BookingConfirmed>().ToKafkaTopic("booking.events").UseDurableOutbox();
    options.PublishMessage<ProofRejected>().ToKafkaTopic("booking.events").UseDurableOutbox();
    options.PublishMessage<ProofReviewReminderDue>().ToKafkaTopic("booking.events").UseDurableOutbox();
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
    .AddPolicy(BookingEndpoints.TattooerPolicy, p => p.RequireAuthenticatedUser().RequireClaim("tenant_id"))
    .AddPolicy(BookingEndpoints.InternalPolicy, p => p.RequireRole("booking-internal"));

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ProofLinks>();
builder.Services.AddSingleton<ProofStorage>();
builder.Services.AddSingleton<ExpirationService>();
builder.Services.AddHostedService(services => services.GetRequiredService<ExpirationService>());
builder.Services.AddHealthChecks().AddDbContextCheck<BookingDbContext>();

if (config.GetValue<bool>("Database:MigrateOnStartup"))
{
    await DatabaseSetup.MigrateAsync(
        config.ConnectionString("BookingOwner", "BOOKING_OWNER_PASSWORD"),
        config.GetValue<bool>("Database:SeedDevelopmentTenants"));
}

var app = builder.Build();

app.UseAuthentication();
app.UseAuthorization();
app.MapHealthChecks("/health");
app.MapBookingEndpoints();
app.MapStudioEndpoints();
app.MapProofEndpoints();
app.MapReviewEndpoints();

app.Run();

