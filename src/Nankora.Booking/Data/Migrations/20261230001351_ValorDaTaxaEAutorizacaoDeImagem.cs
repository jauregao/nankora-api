using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nankora.Booking.Data.Migrations
{
    /// <inheritdoc />
    public partial class ValorDaTaxaEAutorizacaoDeImagem : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "custom_amount",
                table: "studio_fee_charges",
                type: "numeric(12,2)",
                precision: 12,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "paid_sessions",
                table: "studio_fee_charges",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "authorization_text",
                table: "showcase_items",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "authorized_at",
                table: "showcase_items",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "custom_amount",
                table: "studio_fee_charges");

            migrationBuilder.DropColumn(
                name: "paid_sessions",
                table: "studio_fee_charges");

            migrationBuilder.DropColumn(
                name: "authorization_text",
                table: "showcase_items");

            migrationBuilder.DropColumn(
                name: "authorized_at",
                table: "showcase_items");
        }
    }
}
