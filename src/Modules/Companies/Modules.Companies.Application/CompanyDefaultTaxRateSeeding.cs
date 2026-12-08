using BuildingBlocks.Domain.Taxes;
using Microsoft.Extensions.Logging;

namespace Modules.Companies.Application;

/// <summary>
/// Cuándo y cómo pide un handler de empresa las tasas por defecto (spec 2026-11-17 §5.3). Vive aparte para que el alta y la
/// edición no repitan la regla ni el manejo del fallo.
/// </summary>
internal static partial class CompanyDefaultTaxRateSeeding
{
    /// <summary>Sólo las necesita una empresa que cobra IVA en un país con tasas por defecto.</summary>
    public static bool Applies(bool chargesVat, string country) =>
        chargesVat && TaxCountries.Find(country)?.VatDefaults is not null;

    /// <summary>
    /// Corre después de guardar la empresa. Un fallo se loguea y no sube: la empresa es lo que el usuario pidió, y las tasas
    /// se pueden crear a mano o se vuelven a pedir con la siguiente empresa. La cancelación sí sube.
    /// </summary>
    public static async Task TryEnsureAsync(
        ICompanyDefaultTaxRates defaultTaxRates,
        ILogger logger,
        Guid tenantId,
        string country,
        Guid actorId,
        CancellationToken cancellationToken)
    {
        try
        {
            await defaultTaxRates.EnsureDefaultVatAsync(tenantId, country, actorId, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Sólo el tipo: el mensaje de una excepción de base puede traer valores de la fila.
            LogSeedFailed(logger, country, tenantId, exception.GetType().FullName ?? exception.GetType().Name);
        }
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "The default VAT rates of country {Country} for tenant {TenantId} could not be seeded ({ExceptionType}); the company was saved.")]
    private static partial void LogSeedFailed(ILogger logger, string country, Guid tenantId, string exceptionType);
}
