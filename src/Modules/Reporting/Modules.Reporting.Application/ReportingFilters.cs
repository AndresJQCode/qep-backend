using FluentValidation;
using Modules.Reporting.Domain;
using Modules.Tenancy.Application;

namespace Modules.Reporting.Application;

/// <summary>
/// El rango de un reporte ya cortado en el día del tenant (spec 2026-09-17, decisión 1 y punto 4):
/// <see cref="Start"/> es el 00:00 local del "desde" y <see cref="EndExclusive"/> el 00:00 local del
/// día siguiente al "hasta", los dos como instantes. <see cref="TimeZone"/> viaja para la serie
/// mensual (punto 5). Cierra la decisión de producto que el antiguo corte de días en UTC dejaba
/// abierta: los orígenes comparan instantes y no deciden husos. <see cref="From"/> y <see cref="To"/> son los mismos días
/// sin convertir (inclusivos): los usa el reporte de pedidos, que corta por la fecha del pedido, que ya es un día del
/// tenant (spec 2026-11-16 §5).
///
/// Ojo: pedidos filtran por <see cref="From"/>/<see cref="To"/> (días) y el POS por <see cref="Start"/>/<see cref="EndExclusive"/>
/// (instantes). Un período armado sin <see cref="Of"/> (sólo con los instantes) dejaría los pedidos sin filtrar: armarlo
/// siempre con <see cref="Of"/>.
/// </summary>
public sealed record ReportPeriod(
    DateTimeOffset? Start,
    DateTimeOffset? EndExclusive,
    TimeZoneInfo TimeZone,
    DateOnly? From = null,
    DateOnly? To = null)
{
    public static ReportPeriod Of(TenantCalendar calendar, DateOnly? from, DateOnly? to) =>
        new(
            from is { } start ? calendar.StartOfDayUtc(start) : (DateTimeOffset?)null,
            to is { } end ? calendar.EndOfDayExclusiveUtc(end) : (DateTimeOffset?)null,
            calendar.TimeZone,
            from,
            to);
}

/// <summary>
/// Los filtros del reporte de pedidos tal como llegan por query string. <c>PaymentStatus</c> es
/// texto y no el enum: el valor lo escribe el llamador, y un enum en la firma haría que un valor
/// inválido lo rechazara el binder con un 400 opaco en vez del 422 con el mapa <c>errors</c> que
/// el contrato fija.
///
/// El mismo record lo usan el listado y el resumen —el contrato pide exactamente los mismos
/// filtros menos la paginación—, así que también hay un solo validador para los dos caminos.
///
/// <c>Source</c> es texto por el mismo motivo que <c>PaymentStatus</c>; sin él vienen los cuatro
/// orígenes, incluidas las ventas POS (spec 2026-10-23 §2).
/// </summary>
public sealed record OrdersReportFilter(
    Guid TenantId,
    DateOnly? From,
    DateOnly? To,
    Guid? AdvisorId,
    Guid? ClientId,
    string? PaymentStatus,
    string? Source);

/// <summary>Los mismos filtros ya validados y parseados, que es lo que ve el adaptador. Separado
/// del filtro de entrada para que ningún origen de datos tenga que volver a interpretar
/// texto.</summary>
public sealed record OrdersReportCriteria(
    Guid TenantId,
    ReportPeriod Period,
    Guid? AdvisorId,
    Guid? ClientId,
    OrderPaymentStatusFilter? PaymentStatus,
    OrderSourceFilter? Source);

/// <summary>Ver <see cref="OrdersReportFilter"/>.</summary>
public sealed record QuotationsReportFilter(
    Guid TenantId,
    DateOnly? From,
    DateOnly? To,
    Guid? AdvisorId,
    Guid? ClientId,
    string? Status);

/// <summary>Ver <see cref="OrdersReportCriteria"/>.</summary>
/// <param name="IncludeProjectPlans">Falso deja fuera las cotizaciones con plan (<c>project_stage</c> no nulo) del listado y de
/// todo agregado; lo decide el handler con <c>ReportingAuthorization.CanSeeProjectPlans</c>, nunca la URL (tarjeta 518).</param>
public sealed record QuotationsReportCriteria(
    Guid TenantId,
    ReportPeriod Period,
    Guid? AdvisorId,
    Guid? ClientId,
    QuotationStatusFilter? Status,
    bool IncludeProjectPlans);

/// <summary>
/// Ver <see cref="OrdersReportFilter"/>.
///
/// <c>ProductId</c> y <c>VariantId</c> se combinan con Y: el cambio es de una variante (spec
/// 2026-10-20 §3.5) y el reporte filtra por las dos cosas. Un <c>VariantId</c> que no es del
/// producto pedido da un conjunto vacío, no un error; uno ajeno al tenant también (la consulta
/// siempre filtra por tenant).
/// </summary>
public sealed record PriceChangeReportFilter(
    Guid TenantId,
    DateOnly? From,
    DateOnly? To,
    Guid? ProductId,
    Guid? ChangedBy,
    string? Field,
    string? Currency = null,
    Guid? VariantId = null);

/// <summary>Ver <see cref="OrdersReportCriteria"/>.</summary>
public sealed record PriceChangeReportCriteria(
    Guid TenantId,
    ReportPeriod Period,
    Guid? ProductId,
    Guid? ChangedBy,
    PriceChangeField? Field,
    string? Currency,
    Guid? VariantId = null);

/// <summary>
/// <c>From</c> y <c>To</c> cortan por **fecha de alta** (<c>Customer.CreatedAt</c>), que es la
/// única fecha que tiene un cliente: no vende ni vence, sólo entra. Es lo que le da sentido a la
/// serie mensual del resumen y a su comparación contra el periodo anterior, que acá compara altas
/// contra altas y nunca cartera contra cartera.
///
/// Los dos caminos —listado y resumen— comparten este filtro, que es lo que hace imposible que
/// el panel y la tabla hablen de conjuntos distintos.
///
/// <c>IsActive</c> nulo trae activos e inactivos.
/// </summary>
public sealed record CustomerReportFilter(
    Guid TenantId,
    DateOnly? From,
    DateOnly? To,
    bool? IsActive,
    Guid? ClassificationId,
    Guid? DepartmentId);

/// <summary>Ver <see cref="OrdersReportCriteria"/>. No tiene nada que parsear, pero existe igual
/// para que los cuatro puertos reciban el mismo tipo de objeto.</summary>
public sealed record CustomerReportCriteria(
    Guid TenantId,
    ReportPeriod Period,
    bool? IsActive,
    Guid? ClassificationId,
    Guid? DepartmentId);

/// <summary>
/// Los filtros del reporte de margen (spec 2026-11-10 §6.3). <c>Source</c> es texto por la misma razón
/// que en <see cref="OrdersReportFilter"/>. Sin asesor ni cliente en esta versión.
/// </summary>
public sealed record MarginReportFilter(Guid TenantId, DateOnly? From, DateOnly? To, string? Source);

/// <summary>Ver <see cref="OrdersReportCriteria"/>.</summary>
public sealed record MarginReportCriteria(Guid TenantId, ReportPeriod Period, OrderSourceFilter? Source);

/// <summary>
/// Traduce filtro de entrada a criterio.
///
/// El parseo es la única traducción: los enums ya los valida
/// <see cref="OrdersReportFilterValidator"/> y compañía, así que llegar acá con un texto inválido
/// es un error de programación, no de entrada — y <c>ReportFilterParser</c> tira en vez de elegir
/// un valor en silencio.
/// </summary>
public static class ReportFilterMapping
{
    public static OrdersReportCriteria ToCriteria(this OrdersReportFilter filter, TenantCalendar calendar) =>
        new(
            filter.TenantId,
            ReportPeriod.Of(calendar, filter.From, filter.To),
            filter.AdvisorId,
            filter.ClientId,
            ReportFilterParser.ParsePaymentStatus(filter.PaymentStatus),
            ReportFilterParser.ParseSource(filter.Source));

    public static QuotationsReportCriteria ToCriteria(
        this QuotationsReportFilter filter, TenantCalendar calendar, bool includeProjectPlans) =>
        new(
            filter.TenantId,
            ReportPeriod.Of(calendar, filter.From, filter.To),
            filter.AdvisorId,
            filter.ClientId,
            ReportFilterParser.ParseQuotationStatus(filter.Status),
            includeProjectPlans);

    public static PriceChangeReportCriteria ToCriteria(this PriceChangeReportFilter filter, TenantCalendar calendar) =>
        new(
            filter.TenantId,
            ReportPeriod.Of(calendar, filter.From, filter.To),
            filter.ProductId,
            filter.ChangedBy,
            ReportFilterParser.ParsePriceChangeField(filter.Field),
            string.IsNullOrWhiteSpace(filter.Currency) ? null : Currencies.Normalize(filter.Currency),
            filter.VariantId);

    public static MarginReportCriteria ToCriteria(this MarginReportFilter filter, TenantCalendar calendar) =>
        new(
            filter.TenantId,
            ReportPeriod.Of(calendar, filter.From, filter.To),
            ReportFilterParser.ParseSource(filter.Source));

    public static CustomerReportCriteria ToCriteria(this CustomerReportFilter filter, TenantCalendar calendar) =>
        new(
            filter.TenantId,
            ReportPeriod.Of(calendar, filter.From, filter.To),
            filter.IsActive,
            filter.ClassificationId,
            filter.DepartmentId);
}

/// <summary>
/// Un caso de uso con texto libre lleva validador aunque el dominio ya valide: el dominio da un
/// código (<c>reporting.filter.invalid</c> → 422) y el validador da el **campo**
/// (<c>validation.failed</c> → 422 con el mapa <c>errors</c>). El nombre de propiedad viaja en el
/// mapa, así que el frontend puede marcar el control equivocado.
/// </summary>
public sealed class OrdersReportFilterValidator : AbstractValidator<OrdersReportFilter>
{
    public OrdersReportFilterValidator()
    {
        RuleFor(filter => filter.PaymentStatus)
            .Must(value => ReportFilterParser.TryParsePaymentStatus(value, out _))
            .When(filter => !string.IsNullOrWhiteSpace(filter.PaymentStatus))
            .WithMessage(
                "paymentStatus must be one of FullPaymentReceived, PartialPaymentReceived, "
                    + "PaymentPending.");
        RuleFor(filter => filter.Source)
            .Must(value => ReportFilterParser.TryParseSource(value, out _))
            .When(filter => !string.IsNullOrWhiteSpace(filter.Source))
            .WithMessage("source must be one of Quotation, Manual, Shopify, Pos, Store, Wholesale, Project.");
        RuleFor(filter => filter.To)
            .GreaterThanOrEqualTo(filter => filter.From!.Value)
            .When(filter => filter.From is not null && filter.To is not null)
            .WithMessage("to must be on or after from.");
    }
}

/// <summary>Ver <see cref="OrdersReportFilterValidator"/>.</summary>
public sealed class QuotationsReportFilterValidator : AbstractValidator<QuotationsReportFilter>
{
    public QuotationsReportFilterValidator()
    {
        RuleFor(filter => filter.Status)
            .Must(value => ReportFilterParser.TryParseQuotationStatus(value, out _))
            .When(filter => !string.IsNullOrWhiteSpace(filter.Status))
            .WithMessage("status must be one of Draft, Sent, Expired, Voided, Converted.");
        RuleFor(filter => filter.To)
            .GreaterThanOrEqualTo(filter => filter.From!.Value)
            .When(filter => filter.From is not null && filter.To is not null)
            .WithMessage("to must be on or after from.");
    }
}

/// <summary>Ver <see cref="OrdersReportFilterValidator"/>.</summary>
public sealed class PriceChangeReportFilterValidator : AbstractValidator<PriceChangeReportFilter>
{
    public PriceChangeReportFilterValidator()
    {
        RuleFor(filter => filter.Field)
            .Must(value => ReportFilterParser.TryParsePriceChangeField(value, out _))
            .When(filter => !string.IsNullOrWhiteSpace(filter.Field))
            .WithMessage("field must be one of PriceBase, ScaleDiscount.");
        RuleFor(filter => filter.Currency)
            .Must(Currencies.IsSupported)
            .When(filter => !string.IsNullOrWhiteSpace(filter.Currency))
            .WithMessage("currency must be one of the catalogue currencies.");
        RuleFor(filter => filter.To)
            .GreaterThanOrEqualTo(filter => filter.From!.Value)
            .When(filter => filter.From is not null && filter.To is not null)
            .WithMessage("to must be on or after from.");
    }
}

/// <summary>
/// Ver <see cref="OrdersReportFilterValidator"/>.
///
/// Sigue sin tener nada que parsear —el resto de los filtros son tipados—, pero ya no está vacío:
/// el rango de fechas de alta se rechaza dado vuelta antes de tocar la base, con la misma regla y
/// el mismo mensaje que sus tres hermanos.
/// </summary>
public sealed class CustomerReportFilterValidator : AbstractValidator<CustomerReportFilter>
{
    public CustomerReportFilterValidator()
    {
        RuleFor(filter => filter.To)
            .GreaterThanOrEqualTo(filter => filter.From!.Value)
            .When(filter => filter.From is not null && filter.To is not null)
            .WithMessage("to must be on or after from.");
    }
}

/// <summary>Ver <see cref="OrdersReportFilterValidator"/>: las mismas reglas de <c>source</c> y del
/// rango, salvo que <c>Project</c> no es un origen de margen: comparte <see cref="OrderSourceFilter"/> con el
/// informe de pedidos, y sin esta guarda el valor nuevo pasaría el validador (tarjeta 666, D-9).</summary>
public sealed class MarginReportFilterValidator : AbstractValidator<MarginReportFilter>
{
    public MarginReportFilterValidator()
    {
        RuleFor(filter => filter.Source)
            .Must(value => ReportFilterParser.TryParseSource(value, out var parsed)
                && parsed != OrderSourceFilter.Project)
            .When(filter => !string.IsNullOrWhiteSpace(filter.Source))
            .WithMessage("source must be one of Quotation, Manual, Shopify, Pos, Store, Wholesale.");
        RuleFor(filter => filter.To)
            .GreaterThanOrEqualTo(filter => filter.From!.Value)
            .When(filter => filter.From is not null && filter.To is not null)
            .WithMessage("to must be on or after from.");
    }
}
