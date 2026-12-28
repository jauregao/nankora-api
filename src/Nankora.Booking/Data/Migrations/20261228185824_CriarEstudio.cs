using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nankora.Booking.Data.Migrations
{
    /// <inheritdoc />
    public partial class CriarEstudio : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // O primeiro acesso cria o estúdio; a API continua sem poder apagar.
            migrationBuilder.Sql("""
                GRANT INSERT ON tenants, studio_members TO booking_app;
                CREATE POLICY tenants_insert ON tenants FOR INSERT
                    WITH CHECK (id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
                """);

        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP POLICY tenants_insert ON tenants;
                REVOKE INSERT ON tenants, studio_members FROM booking_app;
                """);

        }
    }
}
