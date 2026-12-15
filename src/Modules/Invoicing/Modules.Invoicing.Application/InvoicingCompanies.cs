using BuildingBlocks.Application;
using FluentValidation;
using Modules.Invoicing.Domain;
using Modules.Tenancy.Application;

namespace Modules.Invoicing.Application;

// Spec 2026-12-15 §2: los tres casos de uso de la pantalla de Facturación electrónica (`invoicing.settings.manage`).

/// <summary>Lo que los tres casos de uso comparten: armar la fila de una empresa con el nombre de su proveedor y de su conexión y los
/// pasos que le faltan, sin que Invoicing sepa qué proveedor hay detrás.</summary>
internal sealed class InvoicingCompanyComposer
{
    private readonly Dictionary<string, IInvoicingProvider> _providers;
    private readonly Dictionary<string, IReadOnlyList<InvoicingConnectionRef>> _connections;
    private readonly Dictionary<string, IReadOnlyDictionary<Guid, IReadOnlyList<string>>> _missingSteps;

    private InvoicingCompanyComposer(
        Dictionary<string, IInvoicingProvider> providers,
        Dictionary<string, IReadOnlyList<InvoicingConnectionRef>> connections,
        Dictionary<string, IReadOnlyDictionary<Guid, IReadOnlyList<string>>> missingSteps)
    {
        _providers = providers;
        _connections = connections;
        _missingSteps = missingSteps;
    }

    /// <summary>Si el tenant tiene alguna conexión de algún proveedor.</summary>
    public bool HasConnections => _connections.Values.Any(connections => connections.Count > 0);

    /// <summary>Una consulta por proveedor para sus conexiones y una más para los pasos faltantes de las que <paramref name="rows"/> usa.</summary>
    public static async Task<InvoicingCompanyComposer> LoadAsync(
        IEnumerable<IInvoicingProvider> providers,
        Guid tenantId,
        IReadOnlyCollection<CompanyInvoicingProvider> rows,
        CancellationToken cancellationToken)
    {
        var byKey = new Dictionary<string, IInvoicingProvider>(StringComparer.Ordinal);
        var connections = new Dictionary<string, IReadOnlyList<InvoicingConnectionRef>>(StringComparer.Ordinal);
        var missing = new Dictionary<string, IReadOnlyDictionary<Guid, IReadOnlyList<string>>>(StringComparer.Ordinal);
        foreach (var provider in providers)
        {
            byKey[provider.Key] = provider;
            connections[provider.Key] = await provider.ListConnectionsAsync(tenantId, cancellationToken);
            Guid[] used =
            [
                .. rows
                    .Where(row => string.Equals(row.ProviderKey, provider.Key, StringComparison.Ordinal) && row.ConnectionId is not null)
                    .Select(row => row.ConnectionId!.Value),
            ];
            missing[provider.Key] = used.Length == 0
                ? new Dictionary<Guid, IReadOnlyList<string>>()
                : await provider.MissingStepsAsync(tenantId, used, cancellationToken);
        }

        return new InvoicingCompanyComposer(byKey, connections, missing);
    }

    public InvoicingCompanyDto Compose(InvoicingCompanyRef company, CompanyInvoicingProvider? row)
    {
        InvoicingProviderRefDto? providerRef = null;
        InvoicingConnectionDto? connection = null;
        IReadOnlyList<string> missingSteps = [];
        if (row is { ProviderKey: { } key, ConnectionId: { } connectionId })
        {
            providerRef = new InvoicingProviderRefDto(key, _providers.TryGetValue(key, out var provider) ? provider.Name : key);
            var name = _connections.GetValueOrDefault(key)?.FirstOrDefault(candidate => candidate.Id == connectionId)?.Name;
            connection = new InvoicingConnectionDto(connectionId, name ?? string.Empty);
            missingSteps = _missingSteps.GetValueOrDefault(key)?.GetValueOrDefault(connectionId) ?? [];
        }

        return new InvoicingCompanyDto(
            company.Id,
            company.Name,
            company.TaxId,
            row?.Version ?? 0,
            providerRef,
            connection,
            InvoicingStatusRule.Of(row?.Invoices ?? false, missingSteps).ToString(),
            missingSteps);
    }
}

/// <summary><c>GET /invoicing/companies</c>.</summary>
public sealed record ListInvoicingCompaniesQuery(Guid TenantId) : IQuery<InvoicingCompaniesDto>;

/// <summary>
/// Las empresas activas y, aparte, las inactivas que todavía facturan con un proveedor (para poder quitárselo), por nombre. Cada una con
/// su proveedor, su conexión, su estado y los pasos que le faltan.
/// </summary>
public sealed class ListInvoicingCompaniesHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IInvoicingCompanyDirectory companies,
    ICompanyInvoicingProviderRepository repository,
    IEnumerable<IInvoicingProvider> providers) : IQueryHandler<ListInvoicingCompaniesQuery, InvoicingCompaniesDto>
{
    public async Task<InvoicingCompaniesDto> HandleAsync(ListInvoicingCompaniesQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await InvoicingAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, InvoicingPermissions.SettingsManage, cancellationToken);
        var all = await companies.ListAsync(query.TenantId, cancellationToken);
        var rows = await repository.ListAsync(query.TenantId, cancellationToken);
        var composer = await InvoicingCompanyComposer.LoadAsync(providers, query.TenantId, rows, cancellationToken);
        var byCompany = rows.ToDictionary(row => row.CompanyId);
        var items = all
            .Where(company => company.IsActive || byCompany.GetValueOrDefault(company.Id)?.Invoices == true)
            .OrderBy(company => company.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(company => company.Id)
            .Select(company => composer.Compose(company, byCompany.GetValueOrDefault(company.Id)))
            .ToArray();
        return new InvoicingCompaniesDto(composer.HasConnections, items);
    }
}

/// <summary><c>GET /invoicing/companies/{companyId}/options</c>.</summary>
public sealed record GetInvoicingOptionsQuery(Guid TenantId, Guid CompanyId) : IQuery<InvoicingOptionsDto>;

/// <summary>Los proveedores con las conexiones que esa empresa puede elegir: las que no facturan para otra empresa, más la suya. Un
/// proveedor sin ninguna se omite a propósito: no hay nada que elegir con él, y la lista de proveedores no es un enum que el frontend
/// tenga que conocer para dibujar el que falta (el motivo completo está en <see cref="InvoicingOptionsDto"/>). La empresa de otro tenant
/// es 403, nunca 404.</summary>
public sealed class GetInvoicingOptionsHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IInvoicingCompanyDirectory companies,
    ICompanyInvoicingProviderRepository repository,
    IEnumerable<IInvoicingProvider> providers) : IQueryHandler<GetInvoicingOptionsQuery, InvoicingOptionsDto>
{
    public async Task<InvoicingOptionsDto> HandleAsync(GetInvoicingOptionsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await InvoicingAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, InvoicingPermissions.SettingsManage, cancellationToken);
        _ = await companies.FindAsync(query.TenantId, query.CompanyId, cancellationToken) ?? throw InvoicingAuthorization.Denied();
        var rows = await repository.ListAsync(query.TenantId, cancellationToken);
        var takenByOthers = rows
            .Where(row => row.CompanyId != query.CompanyId && row.ConnectionId is not null)
            .Select(row => row.ConnectionId!.Value)
            .ToHashSet();

        List<InvoicingProviderOptionDto> options = [];
        foreach (var provider in providers)
        {
            var available = (await provider.ListConnectionsAsync(query.TenantId, cancellationToken))
                .Where(connection => !takenByOthers.Contains(connection.Id))
                .Select(connection => new InvoicingConnectionDto(connection.Id, connection.Name))
                .ToArray();
            if (available.Length > 0)
            {
                options.Add(new InvoicingProviderOptionDto(provider.Key, provider.Name, available));
            }
        }

        return new InvoicingOptionsDto(options);
    }
}

/// <summary><c>PUT /invoicing/companies/{companyId}/provider</c>. <paramref name="ConnectionId"/> nulo es «Sin proveedor».
/// <paramref name="ExpectedVersion"/> llega por <c>If-Match</c>; 0 es una empresa sin asignación guardada.</summary>
public sealed record AssignInvoicingProviderCommand(Guid TenantId, Guid CompanyId, Guid? ConnectionId, long ExpectedVersion)
    : ICommand<InvoicingCompanyDto>;

/// <summary>La forma del cuerpo: 422 <c>validation.failed</c> con el campo en camelCase.</summary>
public sealed class AssignInvoicingProviderValidator : AbstractValidator<AssignInvoicingProviderCommand>
{
    public AssignInvoicingProviderValidator()
    {
        RuleFor(command => command.CompanyId).NotEmpty();
        RuleFor(command => command.ExpectedVersion).GreaterThanOrEqualTo(0);
    }
}

/// <summary>
/// Spec 2026-12-15 §2, «Flujo del PUT». En orden: tenant, permiso y módulo (403); la forma (422); la empresa del tenant (403); la
/// versión (412 <c>concurrency.conflict</c>); la conexión, que algún proveedor liste (422 <c>connection_invalid</c>) y una empresa
/// activa (422 <c>company_invalid</c>); sin cambio, responde la fila sin escribir ni auditar; la conexión libre (409
/// <c>connection_taken</c>; la carrera la cierra el índice único, que <c>InvoicingUnitOfWork</c> traduce); y lo demás —facturas
/// abiertas de la conexión que se suelta, transacción, proveedor y auditoría— es de <see cref="AssignmentWriter"/>, el mismo núcleo de la
/// ruta vieja.
/// </summary>
public sealed class AssignInvoicingProviderHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IInvoicingCompanyDirectory companies,
    ICompanyInvoicingProviderRepository repository,
    IEnumerable<IInvoicingProvider> providers,
    AssignmentWriter writer,
    IValidator<AssignInvoicingProviderCommand> validator) : ICommandHandler<AssignInvoicingProviderCommand, InvoicingCompanyDto>
{
    private const string ConcurrencyConflict = "concurrency.conflict";

    public async Task<InvoicingCompanyDto> HandleAsync(AssignInvoicingProviderCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await InvoicingAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, InvoicingPermissions.SettingsManage, cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var company = await companies.FindAsync(command.TenantId, command.CompanyId, cancellationToken)
            ?? throw InvoicingAuthorization.Denied();
        var current = await repository.FindAsync(command.TenantId, command.CompanyId, cancellationToken);
        if ((current?.Version ?? 0) != command.ExpectedVersion)
        {
            throw new RequestConcurrencyException(ConcurrencyConflict, "The invoicing assignment changed after it was loaded.");
        }

        var target = command.ConnectionId is { } connectionId ? await OwnerAsync(command.TenantId, connectionId, cancellationToken) : null;
        if (command.ConnectionId is not null && target is null)
        {
            throw new InvoicingDomainException(
                InvoicingErrorCodes.AssignmentConnectionInvalid,
                "Elige una conexión de un proveedor de facturación.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["ConnectionId"] = ["Elige una conexión de un proveedor de facturación."],
                });
        }

        if (command.ConnectionId is not null && !company.IsActive)
        {
            throw new InvoicingDomainException(
                InvoicingErrorCodes.AssignmentCompanyInvalid,
                "Esta empresa no está activa.",
                new Dictionary<string, string[]>(StringComparer.Ordinal) { ["CompanyId"] = ["Esta empresa no está activa."] });
        }

        if (command.ConnectionId == current?.ConnectionId)
        {
            return await ComposeAsync(command.TenantId, company, current, cancellationToken);
        }

        if (command.ConnectionId is { } wanted
            && await repository.FindByConnectionAsync(command.TenantId, wanted, cancellationToken) is { } holder
            && holder.CompanyId != command.CompanyId)
        {
            throw new ResourceConflictException(
                InvoicingErrorCodes.AssignmentConnectionTaken, "Esa conexión ya factura para otra empresa.");
        }

        var step = new AssignmentStep(command.CompanyId, current, target?.Key, command.ConnectionId);
        var rows = await writer.ApplyAsync(command.TenantId, executionContext.SubjectId, [step], cancellationToken);
        return await ComposeAsync(command.TenantId, company, rows[0], cancellationToken);
    }

    // El proveedor dueño de una conexión es el que la lista; ninguno la lista, no es de nadie.
    private async Task<IInvoicingProvider?> OwnerAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken)
    {
        foreach (var provider in providers)
        {
            if ((await provider.ListConnectionsAsync(tenantId, cancellationToken)).Any(connection => connection.Id == connectionId))
            {
                return provider;
            }
        }

        return null;
    }

    private async Task<InvoicingCompanyDto> ComposeAsync(
        Guid tenantId, InvoicingCompanyRef company, CompanyInvoicingProvider? row, CancellationToken cancellationToken)
    {
        var composer = await InvoicingCompanyComposer.LoadAsync(providers, tenantId, row is null ? [] : [row], cancellationToken);
        return composer.Compose(company, row);
    }
}
