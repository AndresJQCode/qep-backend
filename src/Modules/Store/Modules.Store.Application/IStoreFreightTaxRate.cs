namespace Modules.Store.Application;

public interface IStoreFreightTaxRate
{
    /// <summary>El porcentaje de la tasa de IVA del flete del tenant si está activa; <c>null</c> sin tasa o inactiva.</summary>
    Task<int?> FindActivePercentageAsync(Guid tenantId, CancellationToken cancellationToken);
}
