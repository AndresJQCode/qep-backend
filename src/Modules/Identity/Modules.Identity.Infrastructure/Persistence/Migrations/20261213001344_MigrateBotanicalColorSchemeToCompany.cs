using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Identity.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MigrateBotanicalColorSchemeToCompany : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Decisión del owner P9 (2026-12-12): `botanical` se guardaba sin que nadie lo eligiera, así que esas filas pasan a
            // heredar los Colores de la empresa. Sólo cambia `color_scheme`; no toca `updated_at` porque no es un cambio de la
            // persona.
            migrationBuilder.Sql("""
                UPDATE identity.user_preferences SET color_scheme = 'company' WHERE color_scheme = 'botanical';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // La versión anterior no conoce `company` y su valor por defecto es `botanical`.
            migrationBuilder.Sql("""
                UPDATE identity.user_preferences SET color_scheme = 'botanical' WHERE color_scheme = 'company';
                """);
        }
    }
}
