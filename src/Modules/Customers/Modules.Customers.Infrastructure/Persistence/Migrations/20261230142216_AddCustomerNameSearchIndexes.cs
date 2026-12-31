using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Customers.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCustomerNameSearchIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Spec 934: búsqueda de clientes por nombre o razón social sin tildes (CustomerNameSearchSql). Por SQL porque EF no
            // modela índices por expresión. unaccent() es STABLE y Postgres no la acepta en un índice, de ahí el envoltorio
            // IMMUTABLE; el esquema y el diccionario van explícitos para que el resultado no dependa del search_path. Sólo agrega.
            migrationBuilder.Sql("CREATE EXTENSION IF NOT EXISTS unaccent WITH SCHEMA public;");

            migrationBuilder.Sql(
                """
                CREATE OR REPLACE FUNCTION customers.fold_accents(value text) RETURNS text
                LANGUAGE sql IMMUTABLE PARALLEL SAFE STRICT
                AS $$ SELECT public.unaccent('public.unaccent'::regdictionary, value) $$;
                """);

            migrationBuilder.Sql(
                """
                CREATE INDEX "IX_customers_name_folded_trgm"
                    ON customers.customers USING gin (customers.fold_accents(name) gin_trgm_ops);
                """);

            migrationBuilder.Sql(
                """
                CREATE INDEX "IX_customers_business_name_folded_trgm"
                    ON customers.customers USING gin (customers.fold_accents(business_name) gin_trgm_ops);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // La extensión unaccent se queda: la usa Messaging.
            migrationBuilder.Sql("""DROP INDEX IF EXISTS customers."IX_customers_name_folded_trgm";""");
            migrationBuilder.Sql("""DROP INDEX IF EXISTS customers."IX_customers_business_name_folded_trgm";""");
            migrationBuilder.Sql("DROP FUNCTION IF EXISTS customers.fold_accents(text);");
        }
    }
}
