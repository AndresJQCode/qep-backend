using BuildingBlocks.Application;
using FluentValidation;
using Modules.Hr.Domain;
using Modules.Tenancy.Application;

namespace Modules.Hr.Application;

public enum NamedSettingKind
{
    Area,
}

/// <summary>Responde <see cref="AreaDto"/>.</summary>
public sealed record CreateNamedSettingCommand(Guid TenantId, NamedSettingKind Kind, NamedSettingRequest Request) : ICommand<object>;

/// <param name="IfMatch">La versión que la pantalla cargó; llega por <c>If-Match</c>, crudo: el caso de uso lo lee ya autorizado.</param>
public sealed record UpdateNamedSettingCommand(
    Guid TenantId, NamedSettingKind Kind, Guid Id, NamedSettingRequest Request, string? IfMatch) : ICommand<object>;

public sealed class CreateNamedSettingHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    IHrSettingsRepository settings,
    IHrUnitOfWork unitOfWork,
    IHrAuditPublisher auditPublisher,
    HrSettingsComposer composer,
    IValidator<NamedSettingRequest> validator)
    : ICommandHandler<CreateNamedSettingCommand, object>
{
    public async Task<object> HandleAsync(CreateNamedSettingCommand command, CancellationToken cancellationToken)
    {
        await HrAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, cancellationToken, HrPermissions.EmployeeRead, HrPermissions.SettingsManage);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);

        var name = command.Request.Name!;
        var now = (await tenantClock.GetAsync(command.TenantId, cancellationToken)).UtcNow;
        var created = Area.Create(AreaId.New(), command.TenantId, name, now);
        settings.Add(created);

        HrSettingsSupport.PublishAudit(
            auditPublisher, executionContext, command.TenantId, HrAuditActions.SettingsCreated, HrAuditActions.Resources.Area,
            created.Id.Value, ["name"], now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return await composer.ComposeAsync(command.TenantId, created, cancellationToken);
    }
}

public sealed class UpdateNamedSettingHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    IHrSettingsRepository settings,
    IHrUnitOfWork unitOfWork,
    IHrAuditPublisher auditPublisher,
    HrSettingsComposer composer,
    IValidator<NamedSettingRequest> validator)
    : ICommandHandler<UpdateNamedSettingCommand, object>
{
    public async Task<object> HandleAsync(UpdateNamedSettingCommand command, CancellationToken cancellationToken)
    {
        await HrAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, cancellationToken, HrPermissions.EmployeeRead, HrPermissions.SettingsManage);
        var expectedVersion = HrPreconditions.RequireVersion(command.IfMatch);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);

        var name = command.Request.Name!;
        var now = (await tenantClock.GetAsync(command.TenantId, cancellationToken)).UtcNow;
        var changed = new List<string>(1);
        var updated = await settings.FindAreaAsync(command.TenantId, new AreaId(command.Id), cancellationToken)
            ?? throw HrNotFound.Area(command.Id);
        HrSettingsSupport.EnsureVersion(updated.Version, expectedVersion);
        HrSettingsSupport.Diff(changed, "name", updated.Name, name.Trim());
        updated.Rename(name, now);

        HrSettingsSupport.PublishAudit(
            auditPublisher, executionContext, command.TenantId, HrAuditActions.SettingsUpdated, HrAuditActions.Resources.Area,
            command.Id, changed, now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return await composer.ComposeAsync(command.TenantId, updated, cancellationToken);
    }
}
