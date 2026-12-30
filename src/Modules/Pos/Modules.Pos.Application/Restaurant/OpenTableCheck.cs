using BuildingBlocks.Application;
using FluentValidation;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;
using Modules.Tenancy.Application;

namespace Modules.Pos.Application.Restaurant;

/// <param name="Id">Lo genera el cliente: es la clave de idempotencia.</param>
public sealed record OpenTableCheckCommand(Guid TenantId, Guid Id, Guid TableId, int GuestCount)
    : ICommand<TableCheckOpening>;

public sealed class OpenTableCheckValidator : AbstractValidator<OpenTableCheckCommand>
{
    public OpenTableCheckValidator()
    {
        RuleFor(command => command.Id).NotEmpty();
        RuleFor(command => command.TableId).NotEmpty();
        RuleFor(command => command.GuestCount).InclusiveBetween(RestaurantLimits.MinGuests, RestaurantLimits.MaxGuests);
    }
}

public sealed class OpenTableCheckHandler(
    IFloorRepository floors,
    ITableCheckRepository checks,
    IPosUnitOfWork unitOfWork,
    IPosAuditPublisher auditPublisher,
    IRestaurantRealtime realtime,
    IPosCashierLookup waiters,
    IMembershipDirectory membershipDirectory,
    IExecutionContext executionContext,
    IClock clock,
    ITenantClock tenantClock,
    IValidator<OpenTableCheckCommand> validator)
    : ICommandHandler<OpenTableCheckCommand, TableCheckOpening>
{
    public async Task<TableCheckOpening> HandleAsync(OpenTableCheckCommand command, CancellationToken cancellationToken)
    {
        PosAuthorization.EnsureAuthorized(executionContext, command.TenantId, RestaurantPermissions.TableServe);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var waiter = await PosCashierResolver.ResolveAsync(
            membershipDirectory, executionContext, command.TenantId, cancellationToken);
        var waiterName = await waiters.FindWaiterNameAsync(command.TenantId, waiter.Value, cancellationToken)
            ?? waiter.Value.ToString();
        var checkId = new TableCheckId(command.Id);
        TableCheck check;
        var created = true;

        try
        {
            await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);

            // Compartido: la mesa no desaparece mientras se abre, y dos aperturas no se esperan entre sí.
            var floor = await floors.FindAsync(command.TenantId, FloorLock.Share, cancellationToken);

            // La repetición va antes que la mesa ocupada: si no, un reintento recibiría occupied por su propia cuenta.
            if (await FindReplayAsync(command, checkId, waiter, cancellationToken) is { } replay)
            {
                check = replay;
                created = false;
            }
            else
            {
                var table = floor?.FindTable(command.TableId) ?? throw TableCheckErrors.TableNotFound();
                if (await checks.HasOpenAsync(command.TenantId, table.Id, cancellationToken))
                {
                    throw TableCheckErrors.TableOccupied();
                }

                var now = clock.UtcNow;
                check = TableCheck.Open(
                    checkId, command.TenantId, table, command.GuestCount, waiter, waiterName, now);
                checks.Add(check);
                auditPublisher.Publish(
                    command.TenantId, executionContext.SubjectId, "restaurant.check.opened", "table_check",
                    check.Id.Value.ToString(), "success", [$"tableId:{table.Id}"], now);
                await unitOfWork.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                await realtime.FloorChangedAsync(command.TenantId, check.Id.Value);
            }
        }
        // La carrera la deciden el índice de una cuenta abierta por mesa y la clave: limpiar y releer una vez.
        catch (PosDomainException exception) when (
            exception.Code is "restaurant.table.occupied" or "restaurant.check.id_taken")
        {
            await unitOfWork.ResetAsync(cancellationToken);
            if (await FindReplayAsync(command, checkId, waiter, cancellationToken) is { } winner)
            {
                check = winner;
                created = false;
            }
            else if (exception.Code == "restaurant.check.id_taken")
            {
                // La clave es de otra apertura que no se ve: terminal, el cliente genera otro id.
                throw TableCheckErrors.IdConflict();
            }
            else
            {
                throw;
            }
        }

        var calendar = await tenantClock.GetAsync(command.TenantId, cancellationToken);
        return new TableCheckOpening(FloorMapping.ToDto(check, calendar), created);
    }

    private async Task<TableCheck?> FindReplayAsync(
        OpenTableCheckCommand command, TableCheckId checkId, MemberId waiter, CancellationToken cancellationToken)
    {
        var existing = await checks.FindAsync(command.TenantId, checkId, forUpdate: false, cancellationToken);
        if (existing is null)
        {
            return null;
        }

        // Los comensales no se comparan: se reconoce por la mesa con la que se abrió y el mesero.
        return existing.IsReplayOf(command.TableId, waiter) ? existing : throw TableCheckErrors.IdConflict();
    }
}
