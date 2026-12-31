using BuildingBlocks.Application;
using FluentValidation;
using Modules.Hr.Domain;
using Modules.Tenancy.Application;

namespace Modules.Hr.Application;

public sealed record CreatePositionCommand(Guid TenantId, PositionRequest Request) : ICommand<PositionDto>;

/// <param name="IfMatch">La versión que la pantalla cargó; llega por <c>If-Match</c>, crudo: el caso de uso lo lee ya autorizado.</param>
public sealed record UpdatePositionCommand(Guid TenantId, Guid Id, PositionRequest Request, string? IfMatch) : ICommand<PositionDto>;

public sealed class CreatePositionHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    IHrSettingsRepository settings,
    IHrUnitOfWork unitOfWork,
    IHrAuditPublisher auditPublisher,
    HrSettingsComposer composer,
    IValidator<NamedSettingRequest> validator)
    : ICommandHandler<CreatePositionCommand, PositionDto>
{
    public async Task<PositionDto> HandleAsync(CreatePositionCommand command, CancellationToken cancellationToken)
    {
        await HrAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, cancellationToken, HrPermissions.EmployeeRead, HrPermissions.SettingsManage);
        await validator.ValidateAndThrowAsync(new NamedSettingRequest(command.Request.Name), cancellationToken);

        var reportsTo = PositionChoices.ReportsTo(command.Request.ReportsToId).Value;
        var examFrequency = PositionChoices.ExamFrequency(command.Request.ExamFrequencyMonths).Value;
        var boss = reportsTo is { } bossId ? new PositionId(bossId) : (PositionId?)null;

        // A un cargo que aún no existe nadie le reporta: no puede cerrar un ciclo y no hace falta el candado del árbol.
        if (boss is { } chosen)
        {
            PositionTree.EnsureCanReportTo(
                await settings.ListPositionsAsync(command.TenantId, cancellationToken), null, chosen);
        }

        var now = (await tenantClock.GetAsync(command.TenantId, cancellationToken)).UtcNow;
        var position = Position.Create(
            PositionId.New(), command.TenantId, command.Request.Name!, now, boss, examFrequency);
        settings.Add(position);

        var changed = new List<string>(3) { "name" };
        if (boss is not null)
        {
            changed.Add("reportsToId");
        }

        if (examFrequency is not null)
        {
            changed.Add("examFrequencyMonths");
        }

        HrSettingsSupport.PublishAudit(
            auditPublisher, executionContext, command.TenantId, HrAuditActions.SettingsCreated, HrAuditActions.Resources.Position,
            position.Id.Value, changed, now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return await composer.PositionAsync(command.TenantId, position, cancellationToken);
    }
}

public sealed class UpdatePositionHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    IHrSettingsRepository settings,
    IHrUnitOfWork unitOfWork,
    IHrAuditPublisher auditPublisher,
    HrSettingsComposer composer,
    IValidator<NamedSettingRequest> validator)
    : ICommandHandler<UpdatePositionCommand, PositionDto>
{
    public async Task<PositionDto> HandleAsync(UpdatePositionCommand command, CancellationToken cancellationToken)
    {
        await HrAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, cancellationToken, HrPermissions.EmployeeRead, HrPermissions.SettingsManage);
        var expectedVersion = HrPreconditions.RequireVersion(command.IfMatch);
        await validator.ValidateAndThrowAsync(new NamedSettingRequest(command.Request.Name), cancellationToken);
        var reportsTo = PositionChoices.ReportsTo(command.Request.ReportsToId);
        var examFrequency = PositionChoices.ExamFrequency(command.Request.ExamFrequencyMonths);

        // Sólo poner un jefe puede cerrar un ciclo: conservarlo o quitarlo no. El candado va antes de leer el cargo y la lista, para que
        // los dos ya traigan lo que confirmó quien lo tenía.
        await using var transaction = reportsTo.Value is null
            ? null
            : await unitOfWork.BeginTransactionAsync(cancellationToken);
        if (transaction is not null)
        {
            await unitOfWork.LockPositionTreeAsync(command.TenantId, cancellationToken);
        }

        var position = await settings.FindPositionAsync(command.TenantId, new PositionId(command.Id), cancellationToken)
            ?? throw HrNotFound.Position(command.Id);
        HrSettingsSupport.EnsureVersion(position.Version, expectedVersion);

        var boss = reportsTo.Keeps ? position.ReportsToId
            : reportsTo.Value is { } bossId ? new PositionId(bossId) : null;
        if (!reportsTo.Keeps && boss is { } chosen)
        {
            PositionTree.EnsureCanReportTo(
                await settings.ListPositionsAsync(command.TenantId, cancellationToken), position, chosen);
        }

        var name = command.Request.Name!;
        var months = examFrequency.Keeps ? position.ExamFrequencyMonths : examFrequency.Value;
        var changed = new List<string>(3);
        HrSettingsSupport.Diff(changed, "name", position.Name, name.Trim());
        HrSettingsSupport.Diff(changed, "reportsToId", position.ReportsToId, boss);
        HrSettingsSupport.Diff(changed, "examFrequencyMonths", position.ExamFrequencyMonths, months);

        var now = (await tenantClock.GetAsync(command.TenantId, cancellationToken)).UtcNow;
        position.Update(name, boss, months, now);
        HrSettingsSupport.PublishAudit(
            auditPublisher, executionContext, command.TenantId, HrAuditActions.SettingsUpdated, HrAuditActions.Resources.Position,
            command.Id, changed, now);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return await composer.PositionAsync(command.TenantId, position, cancellationToken);
    }
}
