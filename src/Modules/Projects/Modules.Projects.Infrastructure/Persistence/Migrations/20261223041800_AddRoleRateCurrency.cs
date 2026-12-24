using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Projects.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Spec 2026-12-22 (tarjeta 713, una tarifa por moneda en cada rol): agrega <c>currency</c> (la moneda de <c>hourly_rate</c>) y
    /// <c>other_rates</c> (las demás tarifas, <c>jsonb</c>) y escribe en <c>currency</c> la moneda de la empresa de cada rol que la
    /// tiene en <c>NULL</c>. <b>No borra, no convierte ni pisa nada:</b> <c>hourly_rate</c> queda como estaba y el único <c>UPDATE</c>
    /// sólo llena una columna recién creada. Lee <c>tenancy.tenants (id, default_currency)</c> por nombre (Tenancy migra antes); sin esa
    /// tabla no hace nada y el rol con <c>NULL</c> se lee en la moneda de su empresa. El <c>Down</c> quita las columnas.
    /// </summary>
    public partial class AddRoleRateCurrency : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "currency",
                schema: "projects",
                table: "roles",
                type: "character varying(3)",
                maxLength: 3,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "other_rates",
                schema: "projects",
                table: "roles",
                type: "jsonb",
                nullable: false,
                defaultValueSql: "'{}'::jsonb");

            migrationBuilder.Sql(
                """
                DO $$
                BEGIN
                    IF to_regclass('tenancy.tenants') IS NOT NULL THEN
                        UPDATE projects.roles r
                        SET currency = t.default_currency
                        FROM tenancy.tenants t
                        WHERE t.id = r.tenant_id
                          AND r.currency IS NULL
                          AND t.default_currency ~ '^[A-Z]{3}$';
                    END IF;
                END $$;
                """);

            migrationBuilder.AddCheckConstraint(
                name: "CK_roles_currency",
                schema: "projects",
                table: "roles",
                sql: "currency IS NULL OR currency ~ '^[A-Z]{3}$'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_roles_currency",
                schema: "projects",
                table: "roles");

            migrationBuilder.DropColumn(
                name: "currency",
                schema: "projects",
                table: "roles");

            migrationBuilder.DropColumn(
                name: "other_rates",
                schema: "projects",
                table: "roles");
        }
    }
}
