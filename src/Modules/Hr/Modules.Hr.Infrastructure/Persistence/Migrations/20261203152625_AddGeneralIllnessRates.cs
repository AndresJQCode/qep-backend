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
