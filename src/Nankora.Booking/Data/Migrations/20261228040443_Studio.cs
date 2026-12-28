using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nankora.Booking.Data.Migrations
{
    /// <inheritdoc />
    public partial class Studio : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "bio",
                table: "tenants",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "price_tables",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    price_per_cm2 = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: false),
                    minimum_price = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: false),
                    color_multiplier = table.Column<decimal>(type: "numeric(4,2)", precision: 4, scale: 2, nullable: false),
                    shading_multiplier = table.Column<decimal>(type: "numeric(4,2)", precision: 4, scale: 2, nullable: false),
                    cm2_per_hour = table.Column<decimal>(type: "numeric(7,2)", precision: 7, scale: 2, nullable: false),
                    range_percent = table.Column<decimal>(type: "numeric(4,2)", precision: 4, scale: 2, nullable: false),
                    body_part_multipliers = table.Column<string>(type: "jsonb", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_price_tables", x => x.tenant_id);
                    table.ForeignKey(
                        name: "FK_price_tables_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            // RLS (ADR 0003). Em tenants a leitura é livre (é como o slug vira tenant), mas cada um só altera a
            // própria linha, e só nome e apresentação. Sem FORCE: o dono continua podendo semear tatuadores.
            migrationBuilder.Sql("""
                ALTER TABLE price_tables ENABLE ROW LEVEL SECURITY;
                ALTER TABLE price_tables FORCE ROW LEVEL SECURITY;
                CREATE POLICY price_tables_tenant ON price_tables
                    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
                    WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
                GRANT SELECT, INSERT, UPDATE ON price_tables TO booking_app;

                ALTER TABLE tenants ENABLE ROW LEVEL SECURITY;
                CREATE POLICY tenants_read ON tenants FOR SELECT USING (true);
                CREATE POLICY tenants_update ON tenants FOR UPDATE
                    USING (id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
                GRANT UPDATE (display_name, bio) ON tenants TO booking_app;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "price_tables");

            migrationBuilder.Sql("""
                REVOKE UPDATE (display_name, bio) ON tenants FROM booking_app;
                DROP POLICY tenants_update ON tenants;
                DROP POLICY tenants_read ON tenants;
                ALTER TABLE tenants DISABLE ROW LEVEL SECURITY;
                """);

            migrationBuilder.DropColumn(
                name: "bio",
                table: "tenants");
        }
    }
}
