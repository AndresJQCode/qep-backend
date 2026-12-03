using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Hr.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddGeneralIllnessRates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_legal_parameters_key",
                schema: "hr",
                table: "legal_parameters");

            migrationBuilder.AddCheckConstraint(
                name: "CK_legal_parameters_key",
                schema: "hr",
                table: "legal_parameters",
                sql: "key IN ('Smmlv','IntegralSalaryFloor','TransportAllowance','ConnectivityAllowanceSince','HealthEmployeeRate','HealthEmployerRate','PensionEmployeeRate','PensionEmployerRate','HighRiskPensionTotalRate','ArlClassIRate','ArlClassIIRate','ArlClassIIIRate','ArlClassIVRate','ArlClassVRate','CompensationFundRate','IcbfRate','SenaRate','SeveranceProvisionRate','PremiumProvisionRate','VacationProvisionRate','SeveranceInterestProvisionRate','TransportAllowanceCapSmmlv','NonSalaryCapRate','ExonerationThresholdSmmlv','IbcCapSmmlv','SundaySurchargeRate','WeeklyHours','ExtraDayRate','ExtraNightRate','NightSurchargeRate','GeneralIllnessFirst90DaysRate','GeneralIllnessAfter90DaysRate')");

            // Spec 2026-12-03 (ausencias), «Migración de R2»: 66,67 % los días 1 a 90 y 50 % los días 91 a 180 (CST art. 227). Es
            // carga inicial, no HasData: el operador los edita después y otra migración no puede pisarlos. El Down no borra las dos
            // filas, así que mientras existan falla al volver al CHECK angosto en vez de perder datos.
            migrationBuilder.InsertData(
                schema: "hr",
                table: "legal_parameters",
                columns: new[] { "key", "effective_from", "value" },
                values: new object[,]
                {
                    { "GeneralIllnessFirst90DaysRate", new DateOnly(2025, 1, 1), 0.6667m },
                    { "GeneralIllnessAfter90DaysRate", new DateOnly(2025, 1, 1), 0.5m },
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_legal_parameters_key",
                schema: "hr",
                table: "legal_parameters");

            migrationBuilder.AddCheckConstraint(
                name: "CK_legal_parameters_key",
                schema: "hr",
                table: "legal_parameters",
                sql: "key IN ('Smmlv','IntegralSalaryFloor','TransportAllowance','ConnectivityAllowanceSince','HealthEmployeeRate','HealthEmployerRate','PensionEmployeeRate','PensionEmployerRate','HighRiskPensionTotalRate','ArlClassIRate','ArlClassIIRate','ArlClassIIIRate','ArlClassIVRate','ArlClassVRate','CompensationFundRate','IcbfRate','SenaRate','SeveranceProvisionRate','PremiumProvisionRate','VacationProvisionRate','SeveranceInterestProvisionRate','TransportAllowanceCapSmmlv','NonSalaryCapRate','ExonerationThresholdSmmlv','IbcCapSmmlv','SundaySurchargeRate','WeeklyHours','ExtraDayRate','ExtraNightRate','NightSurchargeRate')");
        }
    }
}
