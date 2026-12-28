using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nankora.Booking.Data.Migrations
{
    /// <inheritdoc />
    public partial class Membros : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "studio_members",
                columns: table => new
                {
                    user_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_studio_members", x => x.user_id);
                    table.ForeignKey(
                        name: "FK_studio_members_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_studio_members_tenant_id",
                table: "studio_members",
                column: "tenant_id");

            // Sem RLS, como tenants: a consulta descobre o tenant. A API só lê.
            migrationBuilder.Sql("GRANT SELECT ON studio_members TO booking_app;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "studio_members");
        }
    }
}
