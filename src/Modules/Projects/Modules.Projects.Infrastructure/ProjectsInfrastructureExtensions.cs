using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Modules.Projects.Infrastructure.Pdf;
using Modules.Projects.Infrastructure.Persistence;

namespace Modules.Projects.Infrastructure;

public static class ProjectsInfrastructureExtensions
{
    public static IServiceCollection AddProjectsInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("QepDatabase")
            ?? throw new InvalidOperationException(
                "Connection string 'QepDatabase' is required.");

        services.AddDbContext<ProjectsDbContext>(options =>
            options.UseNpgsql(
                connectionString,
                npgsql => npgsql.MigrationsHistoryTable(
                    "__ef_migrations_history",
                    "projects")));

        services.AddScoped<IProjectRoleRepository, ProjectRoleRepository>();
        services.AddScoped<IServiceTypeRepository, ServiceTypeRepository>();
        services.AddScoped<IScopeTemplateRepository, ScopeTemplateRepository>();
        services.AddScoped<IProjectRepository, ProjectRepository>();
        services.AddScoped<ITimeEntryRepository, TimeEntryRepository>();
        services.AddScoped<IStoryTimerRepository, StoryTimerRepository>();
        services.AddScoped<IProjectChargeRepository, ProjectChargeRepository>();
        services.AddScoped<IClientPurchaseOrderRepository, ClientPurchaseOrderRepository>();
        services.AddScoped<IProjectChargeNumberGenerator, ProjectChargeNumberGenerator>();
        services.AddScoped<IProjectPreInvoiceNumberGenerator, ProjectPreInvoiceNumberGenerator>();
        services.AddScoped<IProjectPreInvoicePdfRenderer, ProjectPreInvoicePdfRenderer>();
        services.AddScoped<IProjectPreInvoiceLinkRepository, ProjectPreInvoiceLinkRepository>();
        services.AddScoped<IProjectAdvanceWaiverRepository, ProjectAdvanceWaiverRepository>();
        services.AddScoped<IProjectHoursNoticeRepository, ProjectHoursNoticeRepository>();
        services.AddScoped<IProjectAddedMilestoneRepository, ProjectAddedMilestoneRepository>();
        services.AddScoped<IProjectRoleCostRepository, ProjectRoleCostRepository>();
        services.AddScoped<IProjectBillingSettingsRepository, ProjectBillingSettingsRepository>();
        services.AddScoped<IProjectsUnitOfWork, ProjectsUnitOfWork>();
        services.AddScoped<IProjectsAuditPublisher, ProjectsAuditPublisher>();
        services.AddScoped<IProjectStoryTimeProbe, ProjectStoryTimeProbe>();
        services.AddScoped<IProjectDueMilestoneFeed, ProjectDueMilestoneFeed>();
        services.AddScoped<IProjectChargeLabels, ProjectChargeLabels>();
        services.AddScoped<IProjectChargeEventPublisher, ProjectChargeEventPublisher>();
        services.AddScoped<IProjectHoursEventPublisher, ProjectHoursEventPublisher>();
        services.AddScoped<IProjectBillingCutFeed, ProjectBillingCutFeed>();
        services.AddScoped<IProjectBillingCutMarks, ProjectBillingCutMarks>();
        services.AddScoped<IProjectSupportFeed, ProjectSupportFeed>();
        services.AddScoped<IProjectSupportNoticeMarks, ProjectSupportNoticeMarks>();
        services.AddScoped<IProjectSupportNoticeWindowStore, ProjectSupportNoticeWindowStore>();
        services.AddScoped<IProjectSupportEventPublisher, ProjectSupportEventPublisher>();
        services.AddScoped<TimerRunningLongStore>();
        services.AddScoped<TimerRunningLongEventPublisher>();

        // Spec 2026-12-23 (tarjeta 659): si la página pública de la prefactura ya existe; la lee el adaptador de la dirección.
        services.AddOptions<ProjectsPreInvoiceOptions>().Bind(configuration.GetSection(ProjectsPreInvoiceOptions.SectionName));

        // Retención de usuarios: no se borra a quien es responsable o dejó actividad (retención de usuarios, IUserReferenceProbe).
        services.AddScoped<IUserReferenceProbe, ProjectsUserReferenceProbe>();

        // Lo de la empresa que se elimina (tenancy-y-servicios.md, «Eliminar una empresa»).
        services.AddScoped<ITenantDataPurger, ProjectsTenantDataPurger>();

        // Spec 2026-12-20 (rebanada 8): el aviso del cronómetro que lleva 8 horas corriendo. Projects:Workers:Enabled lo apaga (las pruebas).
        services.AddOptions<ProjectsWorkerOptions>().Bind(configuration.GetSection(ProjectsWorkerOptions.SectionName));
        if (configuration.GetValue($"{ProjectsWorkerOptions.SectionName}:Enabled", true))
        {
            services.AddHostedService<ProjectsTimerRunningLongWorker>();
            // Spec 2026-12-22 (tarjeta 640): los hitos por fecha quedan cobrables solos el día de su fecha en la zona de la empresa.
            services.AddHostedService<ProjectsMilestoneDueWorker>();
            // Spec 2026-12-23 (tarjeta 653): al terminar el día de corte nace el borrador del cobro por horas.
            services.AddHostedService<ProjectsBillingCutWorker>();
            // Tarjeta 806: avisa al responsable siete días antes de que venza el plazo de soporte.
            services.AddHostedService<ProjectsSupportEndingWorker>();
        }

        return services;
    }
}
