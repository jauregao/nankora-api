using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nankora.Booking.Data.Migrations
{
    /// <inheritdoc />
    public partial class Liberacao : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "city",
                table: "tenants",
                type: "character varying(80)",
                maxLength: 80,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "instagram",
                table: "tenants",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "minimum_age",
                table: "tenants",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "published_at",
                table: "tenants",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "studio_onboarding",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    data = table.Column<string>(type: "jsonb", nullable: false),
                    step = table.Column<int>(type: "integer", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_studio_onboarding", x => x.tenant_id);
                    table.ForeignKey(
                        name: "FK_studio_onboarding_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "studio_settings",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    data = table.Column<string>(type: "jsonb", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_studio_settings", x => x.tenant_id);
                    table.ForeignKey(
                        name: "FK_studio_settings_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            // Quem já existia não passa pelo formulário: a página continua no ar. O rascunho e o que foi enviado
            // (há chave Pix) só aparecem para o próprio estúdio. A API publica só a própria linha (tenants_update).
            migrationBuilder.Sql("""
                UPDATE tenants SET published_at = now();
                -- O endereço só muda enquanto a página não foi ao ar: links já divulgados continuam valendo.
                CREATE FUNCTION tenants_keep_slug() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF OLD.published_at IS NOT NULL AND NEW.slug IS DISTINCT FROM OLD.slug THEN
                        RAISE EXCEPTION 'o endereço não muda depois de publicado' USING ERRCODE = 'insufficient_privilege';
                    END IF;
                    RETURN NEW;
                END $$;
                CREATE TRIGGER tenants_keep_slug BEFORE UPDATE OF slug ON tenants
                    FOR EACH ROW EXECUTE FUNCTION tenants_keep_slug();
                GRANT UPDATE (slug, city, instagram, minimum_age, published_at) ON tenants TO booking_app;
                GRANT SELECT, INSERT, UPDATE ON studio_onboarding, studio_settings TO booking_app;
                ALTER TABLE studio_onboarding ENABLE ROW LEVEL SECURITY;
                ALTER TABLE studio_onboarding FORCE ROW LEVEL SECURITY;
                CREATE POLICY studio_onboarding_tenant ON studio_onboarding
                    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
                ALTER TABLE studio_settings ENABLE ROW LEVEL SECURITY;
                ALTER TABLE studio_settings FORCE ROW LEVEL SECURITY;
                CREATE POLICY studio_settings_tenant ON studio_settings
                    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER tenants_keep_slug ON tenants; DROP FUNCTION tenants_keep_slug(); REVOKE UPDATE (slug, city, instagram, minimum_age, published_at) ON tenants FROM booking_app;");

            migrationBuilder.DropTable(
                name: "studio_onboarding");

            migrationBuilder.DropTable(
                name: "studio_settings");

            migrationBuilder.DropColumn(
                name: "city",
                table: "tenants");

            migrationBuilder.DropColumn(
                name: "instagram",
                table: "tenants");

            migrationBuilder.DropColumn(
                name: "minimum_age",
                table: "tenants");

            migrationBuilder.DropColumn(
                name: "published_at",
                table: "tenants");
        }
    }
}
