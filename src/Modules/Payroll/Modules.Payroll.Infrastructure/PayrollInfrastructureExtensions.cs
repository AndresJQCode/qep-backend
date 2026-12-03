using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Payroll.Application;
using Modules.Payroll.Infrastructure.Excel;
using Modules.Payroll.Infrastructure.Persistence;

namespace Modules.Payroll.Infrastructure;

public static class PayrollInfrastructureExtensions
{
    public static IServiceCollection AddPayrollInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("QepDatabase")
            ?? throw new InvalidOperationException(
                "Connection string 'QepDatabase' is required.");

        services.AddDbContext<PayrollDbContext>(options =>
            options.UseNpgsql(
                connectionString,
                npgsql => npgsql.MigrationsHistoryTable(
                    "__ef_migrations_history",
                    PayrollDbContext.Schema)));

        services.AddScoped<IPayrollUnitOfWork, PayrollUnitOfWork>();
        services.AddScoped<IPayrollAuditPublisher, PayrollAuditPublisher>();
        services.AddScoped<ICompanyPayrollSettingsRepository, CompanyPayrollSettingsRepository>();
        services.AddScoped<IPayrollConceptRepository, PayrollConceptRepository>();
        services.AddScoped<IPayrollPeriodRepository, PayrollPeriodRepository>();
        services.AddScoped<IPayrollCalculatedPeriods, PayrollCalculatedPeriods>();
        services.AddScoped<IPayrollFrozenPeriods, PayrollFrozenPeriods>();
        services.AddScoped<IPayrollResultStore, PayrollResultStore>();
        services.AddScoped<IRecurringConceptRepository, RecurringConceptRepository>();
        services.AddScoped<IVacationRepository, VacationRepository>();
        services.AddScoped<IAbsenceRepository, AbsenceRepository>();

        // The absence handlers are wired here and not in the Bootstrapper (out of this slice's scope): moving them is a follow-up.
        services.AddScoped<AbsenceRules>();
        services.AddScoped<AbsenceLocks>();
        services.AddScoped<AbsenceComposer>();
        services.AddScoped<ICommandHandler<CreateAbsenceCommand, IReadOnlyList<AbsenceDto>>, CreateAbsenceHandler>();
        services.AddScoped<ICommandHandler<UpdateAbsenceCommand, IReadOnlyList<AbsenceDto>>, UpdateAbsenceHandler>();
        services.AddScoped<ICommandHandler<DeleteAbsenceCommand, IReadOnlyList<AbsenceDto>>, DeleteAbsenceHandler>();
        services.AddScoped<IQueryHandler<ListAbsencesQuery, IReadOnlyList<AbsenceDto>>, ListAbsencesHandler>();
        services.AddScoped<IQueryHandler<PreviewAbsenceQuery, AbsencePreviewDto>, PreviewAbsenceHandler>();
        services.AddScoped<IExcelInputsImporter, ClosedXmlInputsImporter>();
        services.AddScoped<IInputsImportTemplateBuilder, ClosedXmlInputsImportTemplateBuilder>();
        services.AddScoped<IPayrollWorkbookBuilder, ClosedXmlPayrollWorkbookBuilder>();

        return services;
    }
}
