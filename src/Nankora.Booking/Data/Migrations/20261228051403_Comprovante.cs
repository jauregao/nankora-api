using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nankora.Booking.Data.Migrations
{
    /// <inheritdoc />
    public partial class Comprovante : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "proof_attempts",
                table: "bookings",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "proof_content_type",
                table: "bookings",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "proof_key",
                table: "bookings",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "proof_attempts",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "proof_content_type",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "proof_key",
                table: "bookings");
        }
    }
}
