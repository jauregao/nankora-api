using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nankora.Booking.Data.Migrations
{
    /// <inheritdoc />
    public partial class Agenda : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "deposit",
                table: "bookings",
                type: "numeric(10,2)",
                precision: 10,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "order_id",
                table: "bookings",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "rejection_note",
                table: "bookings",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_bookings_order_id",
                table: "bookings",
                column: "order_id",
                unique: true,
                filter: "status <> 'Expirada'");

            migrationBuilder.AddForeignKey(
                name: "FK_bookings_orders_order_id",
                table: "bookings",
                column: "order_id",
                principalTable: "orders",
                principalColumn: "id");

            // O horário fica tomado até o fim da folga depois da sessão (ADR 0006). Sem o NO FORCE, o dono não
            // enxerga linha nenhuma por causa do RLS.
            migrationBuilder.Sql("""
                ALTER TABLE bookings ADD COLUMN blocked_until timestamptz;
                ALTER TABLE bookings NO FORCE ROW LEVEL SECURITY;
                UPDATE bookings SET blocked_until = ends_at;
                ALTER TABLE bookings FORCE ROW LEVEL SECURITY;
                ALTER TABLE bookings ALTER COLUMN blocked_until SET NOT NULL;
                ALTER TABLE bookings DROP CONSTRAINT bookings_no_overlap;
                ALTER TABLE bookings ADD CONSTRAINT bookings_no_overlap
                    EXCLUDE USING gist (tenant_id WITH =, tstzrange(starts_at, blocked_until) WITH &&)
                    WHERE (status <> 'Expirada');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_bookings_orders_order_id",
                table: "bookings");

            migrationBuilder.DropIndex(
                name: "IX_bookings_order_id",
                table: "bookings");

            migrationBuilder.Sql("""
                ALTER TABLE bookings DROP CONSTRAINT bookings_no_overlap;
                ALTER TABLE bookings DROP COLUMN blocked_until;
                ALTER TABLE bookings ADD CONSTRAINT bookings_no_overlap
                    EXCLUDE USING gist (tenant_id WITH =, tstzrange(starts_at, ends_at) WITH &&)
                    WHERE (status <> 'Expirada');
                """);

            migrationBuilder.DropColumn(
                name: "deposit",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "order_id",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "rejection_note",
                table: "bookings");
        }
    }
}
