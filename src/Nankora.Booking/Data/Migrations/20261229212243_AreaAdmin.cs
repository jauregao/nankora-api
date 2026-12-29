using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nankora.Booking.Data.Migrations
{
    /// <inheritdoc />
    public partial class AreaAdmin : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "blocked_at",
                table: "tenants",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "admin_audit",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    actor_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    action = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    studio_id = table.Column<Guid>(type: "uuid", nullable: true),
                    subject = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_admin_audit", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_admin_audit_at",
                table: "admin_audit",
                column: "at");

            // Área admin (ADR 0033). A auditoria só acrescenta: a aplicação não tem UPDATE nem DELETE, e o
            // gatilho recusa até o dono da tabela.
            migrationBuilder.Sql("""
                GRANT UPDATE (blocked_at) ON tenants TO booking_app;
                GRANT SELECT, INSERT ON admin_audit TO booking_app;
                CREATE FUNCTION admin_audit_so_acrescenta() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'A auditoria so aceita registros novos';
                END $$;
                CREATE TRIGGER admin_audit_so_acrescenta BEFORE UPDATE OR DELETE OR TRUNCATE ON admin_audit
                    FOR EACH STATEMENT EXECUTE FUNCTION admin_audit_so_acrescenta();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "admin_audit");

            migrationBuilder.Sql("DROP FUNCTION admin_audit_so_acrescenta();");

            migrationBuilder.DropColumn(
                name: "blocked_at",
                table: "tenants");
        }
    }
}
