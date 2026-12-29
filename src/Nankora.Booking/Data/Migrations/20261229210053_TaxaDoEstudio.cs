using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nankora.Booking.Data.Migrations
{
    /// <inheritdoc />
    public partial class TaxaDoEstudio : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "studio_fee_charges",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    period_from = table.Column<DateOnly>(type: "date", nullable: false),
                    period_to = table.Column<DateOnly>(type: "date", nullable: false),
                    due_on = table.Column<DateOnly>(type: "date", nullable: false),
                    place = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    model = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    value = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: false),
                    paid_on = table.Column<DateOnly>(type: "date", nullable: true),
                    paid_amount = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: true),
                    paid_days = table.Column<int>(type: "integer", nullable: true),
                    note = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    reminded_before_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    reminded_due_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_studio_fee_charges", x => x.id);
                    table.ForeignKey(
                        name: "FK_studio_fee_charges_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "studio_fees",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false),
                    place = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    model = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    value = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: false),
                    cycle = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    due_day = table.Column<int>(type: "integer", nullable: false),
                    reminder = table.Column<bool>(type: "boolean", nullable: false),
                    reminder_days = table.Column<int>(type: "integer", nullable: false),
                    charge_from = table.Column<DateOnly>(type: "date", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_studio_fees", x => x.tenant_id);
                    table.ForeignKey(
                        name: "FK_studio_fees_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_studio_fee_charges_tenant_id_period_from",
                table: "studio_fee_charges",
                columns: new[] { "tenant_id", "period_from" },
                unique: true);

            migrationBuilder.Sql("""
                GRANT SELECT, INSERT, UPDATE, DELETE ON studio_fees, studio_fee_charges TO booking_app;
                ALTER TABLE studio_fees ENABLE ROW LEVEL SECURITY;
                ALTER TABLE studio_fees FORCE ROW LEVEL SECURITY;
                CREATE POLICY studio_fees_tenant ON studio_fees
                    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
                ALTER TABLE studio_fee_charges ENABLE ROW LEVEL SECURITY;
                ALTER TABLE studio_fee_charges FORCE ROW LEVEL SECURITY;
                CREATE POLICY studio_fee_charges_tenant ON studio_fee_charges
                    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "studio_fee_charges");

            migrationBuilder.DropTable(
                name: "studio_fees");
        }
    }
}
