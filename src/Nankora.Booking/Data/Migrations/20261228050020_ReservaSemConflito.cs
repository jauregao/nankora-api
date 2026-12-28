using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nankora.Booking.Data.Migrations
{
    /// <inheritdoc />
    public partial class ReservaSemConflito : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "idempotency_keys",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    request_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    booking_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_idempotency_keys", x => new { x.tenant_id, x.key });
                    table.ForeignKey(
                        name: "FK_idempotency_keys_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.Sql("""
                ALTER TABLE idempotency_keys ENABLE ROW LEVEL SECURITY;
                ALTER TABLE idempotency_keys FORCE ROW LEVEL SECURITY;
                CREATE POLICY idempotency_keys_tenant ON idempotency_keys
                    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
                    WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
                GRANT SELECT, INSERT, DELETE ON idempotency_keys TO booking_app;

                -- Reservas sobrepostas gravadas antes desta regra: a mais antiga fica. Sem o NO FORCE, o dono
                -- não enxerga linha nenhuma por causa do RLS e a constraint falharia.
                ALTER TABLE bookings NO FORCE ROW LEVEL SECURITY;
                UPDATE bookings b SET status = 'Expirada' WHERE EXISTS (
                    SELECT 1 FROM bookings o WHERE o.tenant_id = b.tenant_id AND o.id < b.id
                        AND tstzrange(o.starts_at, o.ends_at) && tstzrange(b.starts_at, b.ends_at));
                ALTER TABLE bookings FORCE ROW LEVEL SECURITY;

                -- Agenda sem double booking (ADR 0006). O intervalo é [início, fim): uma sessão pode começar
                -- quando a outra termina.
                CREATE EXTENSION IF NOT EXISTS btree_gist;
                ALTER TABLE bookings ADD CONSTRAINT bookings_no_overlap
                    EXCLUDE USING gist (tenant_id WITH =, tstzrange(starts_at, ends_at) WITH &&)
                    WHERE (status <> 'Expirada');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "idempotency_keys");
            migrationBuilder.Sql("ALTER TABLE bookings DROP CONSTRAINT bookings_no_overlap;");
        }
    }
}
