using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nankora.Booking.Data.Migrations
{
    /// <inheritdoc />
    public partial class Painel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_bookings_order_id",
                table: "bookings");

            migrationBuilder.AddColumn<int>(
                name: "sessions",
                table: "orders",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "proposed_ends_at",
                table: "bookings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "proposed_starts_at",
                table: "bookings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "session_number",
                table: "bookings",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.CreateTable(
                name: "agenda_blocks",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    starts_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    note = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_agenda_blocks", x => x.id);
                    table.ForeignKey(
                        name: "FK_agenda_blocks_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "health_accesses",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_health_accesses", x => x.id);
                    table.ForeignKey(
                        name: "FK_health_accesses_orders_order_id",
                        column: x => x.order_id,
                        principalTable: "orders",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "health_records",
                columns: table => new
                {
                    order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    data = table.Column<byte[]>(type: "bytea", nullable: false),
                    accepted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_health_records", x => x.order_id);
                    table.ForeignKey(
                        name: "FK_health_records_orders_order_id",
                        column: x => x.order_id,
                        principalTable: "orders",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_bookings_order_id_session_number",
                table: "bookings",
                columns: new[] { "order_id", "session_number" },
                unique: true,
                filter: "status NOT IN ('Expirada', 'Cancelada')");

            migrationBuilder.CreateIndex(
                name: "IX_agenda_blocks_tenant_id_starts_at",
                table: "agenda_blocks",
                columns: new[] { "tenant_id", "starts_at" });

            migrationBuilder.CreateIndex(
                name: "IX_health_accesses_order_id",
                table: "health_accesses",
                column: "order_id");

            // Tabelas novas com o mesmo isolamento das outras (ADR 0003), e sessão cancelada libera o horário.
            migrationBuilder.Sql("""
                GRANT SELECT, INSERT, DELETE ON agenda_blocks TO booking_app;
                GRANT SELECT, INSERT, UPDATE, DELETE ON health_records TO booking_app;
                GRANT SELECT, INSERT ON health_accesses TO booking_app;
                ALTER TABLE agenda_blocks ENABLE ROW LEVEL SECURITY;
                ALTER TABLE agenda_blocks FORCE ROW LEVEL SECURITY;
                CREATE POLICY agenda_blocks_tenant ON agenda_blocks
                    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
                ALTER TABLE health_records ENABLE ROW LEVEL SECURITY;
                ALTER TABLE health_records FORCE ROW LEVEL SECURITY;
                CREATE POLICY health_records_tenant ON health_records
                    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
                ALTER TABLE health_accesses ENABLE ROW LEVEL SECURITY;
                ALTER TABLE health_accesses FORCE ROW LEVEL SECURITY;
                CREATE POLICY health_accesses_tenant ON health_accesses
                    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
                ALTER TABLE bookings DROP CONSTRAINT bookings_no_overlap;
                ALTER TABLE bookings ADD CONSTRAINT bookings_no_overlap
                    EXCLUDE USING gist (tenant_id WITH =, tstzrange(starts_at, blocked_until) WITH &&)
                    WHERE (status NOT IN ('Expirada', 'Cancelada'));
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ALTER TABLE bookings DROP CONSTRAINT bookings_no_overlap;
                ALTER TABLE bookings ADD CONSTRAINT bookings_no_overlap
                    EXCLUDE USING gist (tenant_id WITH =, tstzrange(starts_at, blocked_until) WITH &&)
                    WHERE (status <> 'Expirada');
                """);

            migrationBuilder.DropTable(
                name: "agenda_blocks");

            migrationBuilder.DropTable(
                name: "health_accesses");

            migrationBuilder.DropTable(
                name: "health_records");

            migrationBuilder.DropIndex(
                name: "IX_bookings_order_id_session_number",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "sessions",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "proposed_ends_at",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "proposed_starts_at",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "session_number",
                table: "bookings");

            migrationBuilder.CreateIndex(
                name: "IX_bookings_order_id",
                table: "bookings",
                column: "order_id",
                unique: true,
                filter: "status <> 'Expirada'");
        }
    }
}
