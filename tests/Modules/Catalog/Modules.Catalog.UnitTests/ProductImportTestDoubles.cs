using BuildingBlocks.Application;
using Modules.Catalog.Application;
using Modules.Catalog.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Catalog.UnitTests;

// Dobles a mano de la importación de productos (tarjeta 549), sin librería de mocking, como el resto del repositorio. Sólo se simula lo
// que está en el borde: el archivo (el lector), el reloj, lo que viaja al guardar (unidad de trabajo y auditoría) y quien llama.
// El repositorio de productos es el de siempre (FakeProductRepository).

/// <summary>El lector del Excel: devuelve la hoja que se le arma y cuenta cuántas veces se le pidió leer.</summary>
internal sealed class ScriptedProductImporter(ExcelProductSheet sheet) : IExcelProductImporter
{
    public int Reads { get; private set; }

    public ExcelProductSheet Read(Stream content, int maxRows, CancellationToken cancellationToken)
    {
        Reads++;
        return sheet;
    }
}

internal sealed class ImportTaxRateRepository(params TaxRate[] rates) : ITaxRateRepository
{
    public Task<IReadOnlyList<TaxRate>> ListAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TaxRate>>(rates.Where(rate => rate.TenantId == tenantId).ToArray());

    public Task<TaxRate?> FindAsync(Guid tenantId, TaxRateId taxRateId, CancellationToken cancellationToken) =>
        Task.FromResult(rates.FirstOrDefault(rate => rate.TenantId == tenantId && rate.Id == taxRateId));

    public Task<TaxRate?> FindByNameAsync(Guid tenantId, string name, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public void Add(TaxRate taxRate) => throw new NotSupportedException();

    public void Remove(TaxRate taxRate) => throw new NotSupportedException();
}

internal sealed class ImportOptionRepository(params OptionDefinition[] options) : IOptionDefinitionRepository
{
    public Task<IReadOnlyList<OptionDefinition>> ListAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<OptionDefinition>>(options.Where(option => option.TenantId == tenantId).ToArray());

    public Task<OptionDefinition?> FindAsync(Guid tenantId, OptionDefinitionId optionId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<OptionDefinition>> ListByIdsAsync(
        Guid tenantId, IReadOnlyCollection<OptionDefinitionId> optionIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<OptionDefinition>>(
            options.Where(option => option.TenantId == tenantId && optionIds.Contains(option.Id)).ToArray());

    public Task<OptionUsage> GetUsageAsync(Guid tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public void Add(OptionDefinition definition) => throw new NotSupportedException();

    public void Remove(OptionDefinition definition) => throw new NotSupportedException();
}

internal sealed class ImportClock(DateTimeOffset now) : IClock
{
    public DateTimeOffset UtcNow => now;
}

/// <summary>La unidad de trabajo: cuenta los guardados. Una transacción explícita no la usa la importación: un solo guardado le basta.</summary>
internal sealed class ImportUnitOfWork : ICatalogUnitOfWork
{
    public int Saves { get; private set; }

    public Task LockPriceListProvisioningAsync(Guid tenantId, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<int> SaveChangesAsync(CancellationToken cancellationToken)
    {
        Saves++;
        return Task.FromResult(1);
    }

    public Task<ICatalogTransaction> BeginTransactionAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
}

/// <summary>La auditoría que sale por el outbox: lo que el handler publicó, en orden.</summary>
internal sealed class ImportAuditPublisher : ICatalogAuditPublisher
{
    public List<(Guid TenantId, Guid ActorId, string Action, string ResourceId, string Outcome)> Published { get; } = [];

    public void Publish(
        Guid tenantId, Guid actorId, string action, string resourceId, string outcome, DateTimeOffset occurredAt) =>
        Published.Add((tenantId, actorId, action, resourceId, outcome));
}

internal sealed class ImportExecutionContext(Guid tenantId, Guid subjectId, bool permitted = true) : IExecutionContext
{
    public Guid SubjectId => subjectId;

    public TenantId TenantId => new(tenantId);

    public bool HasPermission(string permission) => permitted && permission == CatalogPermissions.ProductManage;
}

internal sealed class ImportCurrencies(string[] inUse) : ICurrenciesInUse
{
    public Task<IReadOnlyList<string>> GetAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>(inUse);
}

internal sealed class ImportDefaultCurrency(string currency) : ITenantDefaultCurrency
{
    public Task<string> GetAsync(Guid tenantId, CancellationToken cancellationToken) => Task.FromResult(currency);
}

/// <summary>El armador de la plantilla (ClosedXML, el borde): anota con qué monedas y tasas se le pidió el libro.</summary>
internal sealed class ImportTemplateBuilder : IProductImportTemplateBuilder
{
    public int Builds { get; private set; }

    public IReadOnlyList<string> Currencies { get; private set; } = [];

    public IReadOnlyList<string> TaxRateNames { get; private set; } = [];

    public byte[] Build(IReadOnlyList<string> currencies, IReadOnlyList<string> taxRateNames)
    {
        Builds++;
        Currencies = currencies;
        TaxRateNames = taxRateNames;
        return [1, 2, 3];
    }
}

/// <summary>Armar la hoja y las filas que el lector entregaría, sin pasar por un libro de Excel.</summary>
internal static class ImportSheets
{
    public static ProductDiscountRange OneToNine { get; } = new(1, 9);

    public static ExcelProductRow Row(
        int rowNumber,
        string? code,
        string? name = "Vela de soja",
        string? variant = null,
        string? barcode = null,
        string? description = null,
        string? status = null,
        string? taxRate = null,
        string? tracksInventory = null,
        string? cop = null,
        string? usd = null,
        string? discount = null,
        string? discount10 = null) =>
        new(
            rowNumber,
            code,
            barcode,
            name,
            variant,
            description,
            status,
            taxRate,
            tracksInventory,
            new Dictionary<string, string?> { ["COP"] = cop, ["USD"] = usd },
            new Dictionary<ProductDiscountRange, string?>
            {
                [OneToNine] = discount,
                [new ProductDiscountRange(10, 19)] = discount10,
            });

    /// <summary>
    /// Una hoja con todas las columnas opcionales por defecto (cada prueba apaga la que quiere ausente) y las monedas COP y USD con los
    /// rangos 1-9 y 10-19, que son las que arma <see cref="Row"/>.
    /// </summary>
    public static ExcelProductSheet Sheet(
        IEnumerable<ExcelProductRow> rows,
        bool hasBarcode = true,
        bool hasVariant = true,
        bool hasDescription = true,
        bool hasStatus = true,
        bool hasTaxRate = true,
        bool hasTracksInventory = true) =>
        new(
            hasBarcode,
            hasVariant,
            hasDescription,
            hasStatus,
            hasTaxRate,
            hasTracksInventory,
            ["COP", "USD"],
            [OneToNine, new ProductDiscountRange(10, 19)],
            rows.ToArray());
}
