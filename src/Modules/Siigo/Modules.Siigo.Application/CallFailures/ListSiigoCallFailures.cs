using System.Globalization;
using BuildingBlocks.Application;
using FluentValidation;
using Modules.Siigo.Domain;
using Modules.Tenancy.Application;

namespace Modules.Siigo.Application.CallFailures;

/// <summary>
/// <c>GET …/siigo/call-failures?page&amp;pageSize&amp;operation&amp;status&amp;from&amp;to</c> (<c>siigo.calls.read</c>). Todos los filtros llegan como
/// texto y los valida <see cref="ListSiigoCallFailuresValidator"/>: un valor que no se puede leer es 422 <c>validation.failed</c> con el
/// mapa <c>errors</c> y el campo, que es el único 422 que el formulario sabe marcar; un parámetro tipado daría un 400 de enlace sin campo.
/// <c>Operation</c> es el nombre de una <see cref="SiigoCallOperation"/>.
/// </summary>
public sealed record ListSiigoCallFailuresQuery(
    Guid TenantId, string? Operation, string? Status, string? From, string? To, string? Page, string? PageSize)
    : IQuery<SiigoCallFailurePageDto>;

public sealed class ListSiigoCallFailuresValidator : AbstractValidator<ListSiigoCallFailuresQuery>
{
    public ListSiigoCallFailuresValidator()
    {
        // Sólo el nombre: Enum.TryParse también acepta «3» y «Auth,ListRead», que filtrarían por otra operación sin avisar.
        RuleFor(query => query.Operation)
            .Must(operation => Enum.GetNames<SiigoCallOperation>().Contains(operation!.Trim(), StringComparer.OrdinalIgnoreCase))
            .When(query => !string.IsNullOrWhiteSpace(query.Operation))
            .WithMessage("The operation is not one of the known Siigo operations.");
        RuleFor(query => query.Status)
            .Must(status => ListSiigoCallFailuresQueryParser.TryInt(status, out var code) && code is >= 100 and <= 599)
            .When(query => !string.IsNullOrWhiteSpace(query.Status))
            .WithMessage("The status must be an HTTP status code between 100 and 599.");
        RuleFor(query => query.From)
            .Must(value => ListSiigoCallFailuresQueryParser.TryDate(value, out _))
            .When(query => !string.IsNullOrWhiteSpace(query.From))
            .WithMessage("The from date must be an ISO 8601 date or date and time.");
        RuleFor(query => query.To)
            .Must(value => ListSiigoCallFailuresQueryParser.TryDate(value, out _))
            .When(query => !string.IsNullOrWhiteSpace(query.To))
            .WithMessage("The to date must be an ISO 8601 date or date and time.");
        RuleFor(query => query.Page)
            .Must(value => ListSiigoCallFailuresQueryParser.TryInt(value, out _))
            .When(query => !string.IsNullOrWhiteSpace(query.Page))
            .WithMessage("The page must be a whole number.");
        RuleFor(query => query.PageSize)
            .Must(value => ListSiigoCallFailuresQueryParser.TryInt(value, out _))
            .When(query => !string.IsNullOrWhiteSpace(query.PageSize))
            .WithMessage("The page size must be a whole number.");
    }
}

/// <summary>La lectura de los filtros de texto en la validación de las rutas viejas. Un instante sin offset (<c>2026-11-21</c>) es UTC.</summary>
internal static class ListSiigoCallFailuresQueryParser
{
    public static bool TryInt(string? value, out int result) =>
        int.TryParse(value?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out result);

    public static bool TryDate(string? value, out DateTimeOffset result) =>
        DateTimeOffset.TryParse(value?.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out result);
}

/// <summary>
/// La fachada de la ruta vieja (spec 2026-12-16): tenant, permiso y módulo de Siigo (403, nunca 404) y la forma (422); la lista la arma
/// Facturación electrónica, sólo con las de Siigo.
/// </summary>
public sealed class ListSiigoCallFailuresHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ISiigoInvoicing invoicing,
    IValidator<ListSiigoCallFailuresQuery> validator) : IQueryHandler<ListSiigoCallFailuresQuery, SiigoCallFailurePageDto>
{
    public async Task<SiigoCallFailurePageDto> HandleAsync(ListSiigoCallFailuresQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await SiigoAuthorization.EnsureAsync(executionContext, tenantModules, query.TenantId, SiigoPermissions.CallsRead, cancellationToken);
        await validator.ValidateAndThrowAsync(query, cancellationToken);

        var operation = string.IsNullOrWhiteSpace(query.Operation)
            ? null
            : Enum.Parse<SiigoCallOperation>(query.Operation.Trim(), ignoreCase: true).ToString();

        return await invoicing.ListCallFailuresAsync(
            query.TenantId,
            new SiigoCallFailureFilter(operation, query.Status, query.From, query.To, query.Page, query.PageSize),
            cancellationToken);
    }
}
