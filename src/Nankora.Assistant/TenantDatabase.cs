using Npgsql;

namespace Nankora.Assistant;

/// <summary>
/// Banco do Assistant. Toda leitura e escrita acontece numa transação presa ao estúdio, e o Row-Level
/// Security (forçado, porque o usuário é dono das tabelas) barra o resto.
/// </summary>
public class TenantDatabase(NpgsqlDataSource database)
{
    // A contagem de uso não tem RLS: o teto diário soma todos os estúdios, e ela não guarda conteúdo.
    private const string Schema = """
        SELECT pg_advisory_xact_lock(hashtext('assistant_schema'));
        CREATE TABLE IF NOT EXISTS knowledge_chunks (
            tenant_id uuid NOT NULL,
            position int NOT NULL,
            title text NOT NULL,
            content text NOT NULL,
            embedding vector(768) NOT NULL,
            updated_at timestamptz NOT NULL DEFAULT now(),
            PRIMARY KEY (tenant_id, position));
        CREATE TABLE IF NOT EXISTS conversations (
            tenant_id uuid NOT NULL,
            id uuid NOT NULL,
            started_at timestamptz NOT NULL DEFAULT now(),
            updated_at timestamptz NOT NULL DEFAULT now(),
            turns jsonb NOT NULL,
            summary jsonb,
            PRIMARY KEY (tenant_id, id));
        ALTER TABLE conversations ADD COLUMN IF NOT EXISTS account_id text;
        CREATE TABLE IF NOT EXISTS chat_account_usage (
            day date NOT NULL,
            account_id text NOT NULL,
            messages int NOT NULL,
            PRIMARY KEY (day, account_id));
        CREATE TABLE IF NOT EXISTS chat_usage (
            day date NOT NULL,
            tenant_id uuid NOT NULL,
            messages int NOT NULL,
            PRIMARY KEY (day, tenant_id));
        DO $$
        DECLARE name text;
        BEGIN
            FOREACH name IN ARRAY ARRAY['knowledge_chunks', 'conversations'] LOOP
                EXECUTE format('ALTER TABLE %I ENABLE ROW LEVEL SECURITY', name);
                EXECUTE format('ALTER TABLE %I FORCE ROW LEVEL SECURITY', name);
                EXECUTE format('DROP POLICY IF EXISTS tenant_isolation ON %I', name);
                EXECUTE format('CREATE POLICY tenant_isolation ON %I USING (tenant_id = nullif(current_setting(''app.tenant_id'', true), '''')::uuid)', name);
            END LOOP;
        END $$;
        """;

    private volatile bool _ready;

    public async Task<TenantWork> OpenAsync(Guid tenantId, CancellationToken ct)
    {
        await EnsureSchemaAsync(ct);
        var connection = await database.OpenConnectionAsync(ct);
        var transaction = await connection.BeginTransactionAsync(ct);
        var work = new TenantWork(connection, transaction);
        await using var scope = work.Command("SELECT set_config('app.tenant_id', $1, true)", tenantId.ToString());
        await scope.ExecuteNonQueryAsync(ct);
        return work;
    }

    private async Task EnsureSchemaAsync(CancellationToken ct)
    {
        if (_ready)
            return;
        await using var connection = await database.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using var command = new NpgsqlCommand(Schema, connection, transaction);
        await command.ExecuteNonQueryAsync(ct);
        await transaction.CommitAsync(ct);
        _ready = true;
    }
}

public sealed class TenantWork(NpgsqlConnection connection, NpgsqlTransaction transaction) : IAsyncDisposable
{
    public NpgsqlCommand Command(string sql, params object[] values)
    {
        var command = new NpgsqlCommand(sql, connection, transaction);
        foreach (var value in values)
            command.Parameters.Add(new NpgsqlParameter { Value = value });
        return command;
    }

    public Task CommitAsync(CancellationToken ct) => transaction.CommitAsync(ct);

    public async ValueTask DisposeAsync()
    {
        await transaction.DisposeAsync();
        await connection.DisposeAsync();
    }
}
