using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nankora.Booking.Data.Migrations
{
    /// <inheritdoc />
    public partial class Piloto : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "suspended_at",
                table: "tenants",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "pilot_access",
                columns: table => new
                {
                    email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                    status = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pilot_access", x => x.email);
                });

            // Quem já tem estúdio continua entrando.
            migrationBuilder.Sql("""
                INSERT INTO pilot_access (email, status, requested_at, decided_at)
                    SELECT DISTINCT lower(email), 'Approved', now(), now() FROM tenants;
                GRANT SELECT, INSERT, UPDATE ON pilot_access TO booking_app;
                GRANT UPDATE (suspended_at) ON tenants TO booking_app;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("REVOKE UPDATE (suspended_at) ON tenants FROM booking_app;");

            migrationBuilder.DropTable(
                name: "pilot_access");

            migrationBuilder.DropColumn(
                name: "suspended_at",
                table: "tenants");
        }
    }
}
