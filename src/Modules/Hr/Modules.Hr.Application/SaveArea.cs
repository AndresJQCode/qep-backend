using BuildingBlocks.Application;
using FluentValidation;
using Modules.Hr.Domain;
using Modules.Tenancy.Application;

namespace Modules.Hr.Application;

public sealed record CreateAreaCommand(Guid TenantId, NamedSettingRequest Request) : ICommand<AreaDto>;

/// <param name="IfMatch">La versión que la pantalla cargó; llega por <c>If-Match</c>, crudo: el caso de uso lo lee ya autorizado.</param>
public sealed record UpdateAreaCommand(Guid TenantId, Guid Id, NamedSettingRequest Request, string? IfMatch) : ICommand<AreaDto>;

public sealed class CreateAreaHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    IHrSettingsRepository settings,
    IHrUnitOfWork unitOfWork,
    IHrAuditPublisher auditPublisher,
    HrSettingsComposer composer,
    IValidator<NamedSettingRequest> validator)
    : ICommandHandler<CreateAreaCommand, AreaDto>
{
    public async Task<AreaDto> HandleAsync(CreateAreaCommand command, CancellationToken cancellationToken)
    {
        await HrAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, cancellationToken, HrPermissions.EmployeeRead, HrPermissions.SettingsManage);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);

        var now = (await tenantClock.GetAsync(command.TenantId, cancellationToken)).UtcNow;
        var area = Area.Create(AreaId.New(), command.TenantId, command.Request.Name!, now);
        settings.Add(area);

        HrSettingsSupport.PublishAudit(
            auditPublisher, executionContext, command.TenantId, HrAuditActions.SettingsCreated, HrAuditActions.Resources.Area,
            area.Id.Value, ["name"], now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return await composer.AreaAsync(command.TenantId, area, cancellationToken);
    }
}

public sealed class UpdateAreaHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    IHrSettingsRepository settings,
    IHrUnitOfWork unitOfWork,
    IHrAuditPublisher auditPublisher,
    HrSettingsComposer composer,
    IValidator<NamedSettingRequest> validator)
    : ICommandHandler<UpdateAreaCommand, AreaDto>
{
    public async Task<AreaDto> HandleAsync(UpdateAreaCommand command, CancellationToken cancellationToken)
    {
        await HrAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, cancellationToken, HrPermissions.EmployeeRead, HrPermissions.SettingsManage);
        var expectedVersion = HrPreconditions.RequireVersion(command.IfMatch);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);

        var name = command.Request.Name!;
        var now = (await tenantClock.GetAsync(command.TenantId, cancellationToken)).UtcNow;
        var area = await settings.FindAreaAsync(command.TenantId, new AreaId(command.Id), cancellationToken)
            ?? throw HrNotFound.Area(command.Id);
        HrSettingsSupport.EnsureVersion(area.Version, expectedVersion);
        var changed = new List<string>(1);
        HrSettingsSupport.Diff(changed, "name", area.Name, name.Trim());
        area.Rename(name, now);

        HrSettingsSupport.PublishAudit(
            auditPublisher, executionContext, command.TenantId, HrAuditActions.SettingsUpdated, HrAuditActions.Resources.Area,
            command.Id, changed, now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return await composer.AreaAsync(command.TenantId, area, cancellationToken);
    }
}
