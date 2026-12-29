using Nankora.Notification.Email;
using Nankora.ServiceDefaults;
using Npgsql;
using Wolverine;
using Wolverine.ErrorHandling;
using Wolverine.Kafka;
using Wolverine.Postgresql;

var builder = Host.CreateApplicationBuilder(args);
builder.AddServiceDefaults("nankora-notification");
var config = builder.Configuration;

var database = new NpgsqlConnectionStringBuilder(config.GetConnectionString("Notification"));
if (config["NOTIFICATION_DB_PASSWORD"] is { Length: > 0 } password)
    database.Password = password;
var connectionString = database.ConnectionString;

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(connectionString));
builder.Services.AddSingleton<ISentEmails, PostgresSentEmails>();
builder.Services.AddSingleton<IEmailSender, SmtpEmailSender>();
builder.Services.AddServiceClient(HttpBookingContacts.ClientName, new Uri(config["Booking:BaseUrl"]!),
    "nankora-notification", "NOTIFICATION_CLIENT_SECRET");
// Registrado por tipo concreto: o Wolverine gera o código do handler e não aceita fábricas opacas.
builder.Services.AddSingleton<IBookingContacts, HttpBookingContacts>();
builder.Services.AddSingleton<IOrderContacts, HttpOrderContacts>();
builder.Services.AddSingleton<IStudioFeeContacts, HttpStudioFeeContacts>();
builder.Services.AddSingleton<IStudioAgendas, HttpStudioAgendas>();

builder.UseWolverine(options =>
{
    options.ServiceName = "nankora-notification";
    options.PersistMessagesWithPostgresql(connectionString, "wolverine");

    // Earliest: um evento publicado antes de o consumidor existir não se perde.
    options.UseKafka(config["Kafka:BootstrapServers"]!)
        .ConfigureConsumers(consumer => consumer.AutoOffsetReset = Confluent.Kafka.AutoOffsetReset.Earliest);
    options.ListenToKafkaTopic("booking.events").UseDurableInbox();

    // Booking ou e-mail fora do ar: tenta de novo e, se persistir, guarda na dead-letter para reprocessar.
    options.Policies.OnException<Exception>()
        .RetryWithCooldown(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30))
        .Then.MoveToErrorQueue();
});

var host = builder.Build();
await host.Services.GetRequiredService<ISentEmails>().EnsureCreatedAsync();
host.Run();

