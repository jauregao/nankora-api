using Npgsql;

namespace Nankora.Notification.Email;

public interface ISentEmails
{
    Task EnsureCreatedAsync();
    Task<bool> ContainsAsync(Guid eventId, CancellationToken ct);
    Task AddAsync(Guid eventId, CancellationToken ct);
}

/// <summary>Registro por eventId do que já foi enviado. Sem destinatário: não guarda dado pessoal.</summary>
public class PostgresSentEmails(NpgsqlDataSource database) : ISentEmails
{
    public async Task EnsureCreatedAsync()
    {
        await using var command = database.CreateCommand(
            "CREATE TABLE IF NOT EXISTS sent_emails (event_id uuid PRIMARY KEY, sent_at timestamptz NOT NULL DEFAULT now())");
        await command.ExecuteNonQueryAsync();
    }

    public async Task<bool> ContainsAsync(Guid eventId, CancellationToken ct)
    {
        await using var command = database.CreateCommand("SELECT EXISTS (SELECT 1 FROM sent_emails WHERE event_id = $1)");
        command.Parameters.AddWithValue(eventId);
        return (bool)(await command.ExecuteScalarAsync(ct))!;
    }

    public async Task AddAsync(Guid eventId, CancellationToken ct)
    {
        await using var command = database.CreateCommand("INSERT INTO sent_emails (event_id) VALUES ($1) ON CONFLICT DO NOTHING");
        command.Parameters.AddWithValue(eventId);
        await command.ExecuteNonQueryAsync(ct);
    }
}
