using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Companies.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCompanyBankCodeAndAccountType : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "account_type",
                schema: "companies",
                table: "company_bank_accounts",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "bank_code",
                schema: "companies",
                table: "company_bank_accounts",
                type: "character varying(4)",
                maxLength: 4,
                nullable: true);

            // Enlaza las cuentas cuyo nombre coincide exacto con el catálogo, sin distinguir mayúsculas ni espacios de
            // borde. La lista va congelada: leer BankCatalog haría que un cambio futuro reescribiera el pasado. Sólo
            // escribe la columna recién creada; bank_name no se toca.
            migrationBuilder.Sql(
                """
                UPDATE companies.company_bank_accounts AS account
                SET bank_code = bank.code
                FROM (VALUES
                    ('1040', 'Banco Agrario de Colombia'),
                    ('1052', 'Banco AV Villas'),
                    ('1059', 'Bancamía'),
                    ('1061', 'Banco Bancoomeva'),
                    ('1013', 'Banco BBVA'),
                    ('1032', 'Banco BCSC'),
                    ('1001', 'Banco de Bogotá'),
                    ('1023', 'Banco de Occidente'),
                    ('1051', 'Banco Davivienda'),
                    ('1062', 'Banco Falabella'),
                    ('1063', 'Banco Finandina'),
                    ('1012', 'Banco GNB Sudameris'),
                    ('1006', 'Banco Itaú'),
                    ('1070', 'Banco Lulo Bank'),
                    ('1047', 'Banco Mundo Mujer'),
                    ('1060', 'Banco Pichincha'),
                    ('1002', 'Banco Popular'),
                    ('1069', 'Banco Serfinanza'),
                    ('1007', 'Bancolombia'),
                    ('1009', 'Banco Citibank'),
                    ('1066', 'Banco Coopcentral'),
                    ('1019', 'Scotiabank - Colpatria'),
                    ('1058', 'BAN100 S.A'),
                    ('1067', 'Mibanco'),
                    ('1370', 'Coltefinanciera'),
                    ('1292', 'Confiar Cooperativa Financiera'),
                    ('1283', 'Cooperativa Financiera de Antioquia'),
                    ('1289', 'Cotrafa'),
                    ('1286', 'JFK Cooperativa Financiera'),
                    ('1121', 'Financiera JURISCOOP'),
                    ('1809', 'NU COLOMBIA COMPAÑÍA DE FINANCIAMIENTO S.A.')
                ) AS bank(code, name)
                WHERE account.bank_code IS NULL
                    AND lower(btrim(account.bank_name)) = lower(bank.name);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "account_type",
                schema: "companies",
                table: "company_bank_accounts");

            migrationBuilder.DropColumn(
                name: "bank_code",
                schema: "companies",
                table: "company_bank_accounts");
        }
    }
}
