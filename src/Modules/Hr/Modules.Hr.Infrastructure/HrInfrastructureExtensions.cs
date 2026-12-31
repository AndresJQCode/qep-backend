using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Modules.Hr.Application;
using Modules.Hr.Application.BirthdayNotices;
using Modules.Hr.Application.MedicalExams;
using Modules.Hr.Infrastructure.Excel;
using Modules.Hr.Infrastructure.Persistence;
using Modules.Hr.Infrastructure.Reminders;

namespace Modules.Hr.Infrastructure;

public static class HrInfrastructureExtensions
{
    public static IServiceCollection AddHrInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("QepDatabase")
            ?? throw new InvalidOperationException(
                "Connection string 'QepDatabase' is required.");

        services.AddDbContext<HrDbContext>(options =>
            options.UseNpgsql(
                connectionString,
                npgsql => npgsql.MigrationsHistoryTable(
                    "__ef_migrations_history",
                    HrDbContext.Schema)));

        services.AddScoped<IHrUnitOfWork, HrUnitOfWork>();
        services.AddScoped<IHrAuditPublisher, HrAuditPublisher>();
        services.AddScoped<ILegalParameterSource, LegalParameterSource>();
        services.AddScoped<ILegalParameterRepository, LegalParameterRepository>();
        services.AddScoped<IHrSettingsRepository, HrSettingsRepository>();
        services.AddScoped<IBirthdayNoticeSettingRepository, BirthdayNoticeSettingRepository>();
        services.AddScoped<IEmployeeRepository, EmployeeRepository>();
        services.AddScoped<IEmployeeActivityLog, EmployeeActivityLog>();
        services.AddScoped<IMedicalExamRepository, MedicalExamRepository>();
        services.AddScoped<IMedicalExamOverviewReader, MedicalExamOverviewReader>();
        services.AddScoped<IOrgChartReader, OrgChartReader>();
        services.AddScoped<IExcelMedicalExamImporter, ClosedXmlMedicalExamImporter>();
        services.AddScoped<IMedicalExamImportTemplateBuilder, ClosedXmlMedicalExamImportTemplateBuilder>();
        services.AddScoped<IHrMemberPhones, HrMemberPhones>();
        services.AddScoped<IExcelEmployeeImporter, ClosedXmlEmployeeImporter>();
        services.AddScoped<IEmployeeImportTemplateBuilder, ClosedXmlEmployeeImportTemplateBuilder>();
        services.AddScoped<IExcelLegalParameterImporter, ClosedXmlLegalParameterImporter>();
        services.AddScoped<ILegalParameterTemplateBuilder, ClosedXmlLegalParameterTemplateBuilder>();
        // Spec 2026-11-26: el aviso a Storage del PDF de un registro de cargo y lugar eliminado, en el outbox de la plataforma.
        services.AddScoped<IHrDocumentReleases, HrDocumentReleasePublisher>();
        // Y qué PDF nombra todavía Hr, para que Storage no purgue uno vivo (lo traduce HrDocumentReferences, en Bootstrapper).
        services.AddScoped<IHrDocumentUsage, HrDocumentUsage>();

        // Spec 2026-11-23 §9: the daily reminder run. Options validated at start, as ServiceContractsOptions.
        services.AddOptions<HrOptions>().Bind(configuration.GetSection(HrOptions.SectionName)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<HrOptions>, HrOptionsValidator>();
        services.AddScoped<TenantRunStore>();
        services.AddScoped<DailyDigestStore>();
        services.AddScoped<MedicalExamEventPublisher>();
        services.AddScoped<IMedicalExamEventPublisher>(provider => provider.GetRequiredService<MedicalExamEventPublisher>());
        services.AddScoped<IHrMedicalExamsReminderProcessor, HrMedicalExamsReminderProcessor>();

        // Spec 2026-11-26 §5.2: the daily birthday run, driven by the same worker tick, with its own claim tables.
        services.AddScoped<BirthdayRunStore>();
        services.AddScoped<BirthdayDigestStore>();
        services.AddScoped<BirthdayEventPublisher>();
        services.AddScoped<IHrBirthdayNoticesProcessor, HrBirthdayNoticesProcessor>();
        services.AddHostedService<HrMedicalExamsReminderWorker>();

        // Spec 2026-12-10 §2.3: lo de la empresa que se elimina.
        services.AddScoped<ITenantDataPurger, HrTenantDataPurger>();

        return services;
    }
}
