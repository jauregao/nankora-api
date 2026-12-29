using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nankora.Booking.Data.Migrations
{
    /// <inheritdoc />
    public partial class DadosEConta : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "deleted_at",
                table: "tenants",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "erasures",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    subject_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    erased_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_erasures", x => x.id);
                });

            // O que a exclusão a pedido e os prazos de guarda precisam apagar (ADR 0028).
            migrationBuilder.Sql("""
                GRANT DELETE ON orders, bookings, client_orders, price_tables, studio_onboarding, studio_settings,
                    studio_members, pilot_access TO booking_app;
                GRANT UPDATE (email, deleted_at) ON tenants TO booking_app;
                GRANT SELECT, INSERT ON erasures TO booking_app;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "erasures");

            migrationBuilder.DropColumn(
                name: "deleted_at",
                table: "tenants");
        }
    }
}
