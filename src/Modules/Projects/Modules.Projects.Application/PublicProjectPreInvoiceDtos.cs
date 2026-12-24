namespace Modules.Projects.Application;

/// <summary>
/// Lo que la página pública muestra de una prefactura (spec 2026-12-23, tarjeta 662), armado campo por campo: un campo nuevo del detalle del
/// cobro no sale solo. Notas BFF:
/// <list type="bullet">
/// <item><c>State</c> es el de la página, no el de la prefactura: <c>Open</c> (se puede responder), <c>Accepted</c> o <c>ChangesRequested</c>
/// (respondió el cliente por este enlace, sólo lectura, con <c>Response</c>). No existen <c>Sent</c> ni <c>Voided</c>: un enlace cerrado es el
/// 409 <c>projects.pre_invoice.closed</c>.</item>
/// <item>Los montos y las fechas viajan como datos, y <c>Regional</c> siempre: la página no tiene sesión ni <c>/auth/me</c>.</item>
/// <item><c>BillingAccount</c> nunca es <c>null</c> (una prefactura sin cuenta no se puede enviar) y es la congelada en la prefactura, no la de
/// los ajustes.</item>
/// <item><c>LogoUrl</c> es la URL pública del logo de la empresa, o <c>null</c> sin logo publicado.</item>
/// <item>No salen la tarifa por hora, la persona, lo estimado ni lo cobrado por fase, los ids, las acciones, la versión, el motivo de anular,
/// quién marcó el cobro ni el saldo del anticipo, que son de otros cobros.</item>
/// </list>
/// </summary>
public sealed record PublicProjectPreInvoiceDto(
    string TenantName,
    string? LogoUrl,
    string State,
    PublicPreInvoiceDocumentDto PreInvoice,
    PublicPreInvoiceAccountDto BillingAccount,
    PublicProjectPreInvoiceResponseDto? Response,
    PublicPreInvoiceRegionalDto Regional);

/// <summary>El documento: el mismo de la pantalla y del PDF. <c>IssuedOn</c> es el día en que se generó, en la zona de la empresa;
/// <c>PeriodFrom</c> y <c>PeriodTo</c> sólo en un cobro por horas. <c>Lines</c> va sin el anticipo descontado y <c>Totals.Subtotal</c> ya viene
/// descontado: la página no suma. <c>Note</c> (tarjeta 668) es la nota para el cliente del cobro, o <c>null</c>.</summary>
public sealed record PublicPreInvoiceDocumentDto(
    long Number,
    DateOnly IssuedOn,
    PublicPreInvoicePartyDto Issuer,
    PublicPreInvoicePartyDto Customer,
    string ProjectName,
    string Concept,
    DateOnly? PeriodFrom,
    DateOnly? PeriodTo,
    string Currency,
    bool ShowsHours,
    IReadOnlyList<PublicPreInvoiceLineDto> Lines,
    PublicPreInvoiceTotalsDto Totals,
    string? Note);

/// <summary><c>Identification</c> va rotulada (<c>NIT 900…</c>), o <c>null</c> sin número de documento.</summary>
public sealed record PublicPreInvoicePartyDto(string Name, string? Identification);

/// <summary>En un hito o el soporte, <c>Date</c>, <c>Role</c>, <c>Minutes</c> y <c>TaxPercentage</c> van en <c>null</c>.</summary>
public sealed record PublicPreInvoiceLineDto(
    DateOnly? Date, string Description, string? Role, int? Minutes, int? TaxPercentage, decimal Value);

/// <summary>Un <c>null</c> es «esa fila no se dibuja». <c>TaxableBase</c> y <c>ExemptBase</c> van las dos o ninguna.</summary>
public sealed record PublicPreInvoiceTotalsDto(
    decimal? Gross,
    PublicPreInvoiceAdvanceDto? Advance,
    decimal Subtotal,
    decimal? TaxableBase,
    decimal? ExemptBase,
    IReadOnlyList<PublicPreInvoiceTaxDto> Taxes,
    decimal Total);

/// <summary>Lo descontado del anticipo en este cobro, en positivo; <c>Taxable</c> y <c>Exempt</c> son <c>null</c> si todo salió de una
/// base.</summary>
public sealed record PublicPreInvoiceAdvanceDto(decimal Total, decimal? Taxable, decimal? Exempt);

/// <summary><c>TaxPercentage</c> <c>null</c> es el IVA sin discriminar por tasa.</summary>
public sealed record PublicPreInvoiceTaxDto(int? TaxPercentage, decimal TaxAmount);

/// <summary>La cuenta a la que se transfiere.</summary>
public sealed record PublicPreInvoiceAccountDto(string BankName, string AccountNumber, string Currency);

/// <summary>La respuesta del cliente; <c>null</c> mientras el estado es <c>Open</c>.</summary>
public sealed record PublicProjectPreInvoiceResponseDto(DateTimeOffset RespondedAt, string? Comment);

/// <summary>El formato regional guardado de la empresa: zona IANA, patrón de fecha y separadores de número.</summary>
public sealed record PublicPreInvoiceRegionalDto(string TimeZone, string DateFormat, string NumberFormat);

/// <summary>El cuerpo de consultar y de aceptar: el token va en el cuerpo, nunca en la ruta (no queda en los logs de acceso).</summary>
public sealed record PublicProjectPreInvoiceRequest(string? Token);

/// <summary>El cuerpo de pedir cambios.</summary>
public sealed record PublicProjectPreInvoiceChangesRequest(string? Token, string? Comment);
