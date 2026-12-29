using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nankora.Booking.Data.Migrations
{
    /// <inheritdoc />
    public partial class Preferencias : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "agenda_summary_sent_on",
                table: "tenants",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "chat_enabled",
                table: "tenants",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "email_choices",
                table: "tenants",
                type: "jsonb",
                nullable: true);

            migrationBuilder.Sql(
                "GRANT UPDATE (chat_enabled, email_choices, agenda_summary_sent_on) ON tenants TO booking_app;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "agenda_summary_sent_on",
                table: "tenants");

            migrationBuilder.DropColumn(
                name: "chat_enabled",
                table: "tenants");

            migrationBuilder.DropColumn(
                name: "email_choices",
                table: "tenants");
        }
    }
}
