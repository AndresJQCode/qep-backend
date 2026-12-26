namespace Modules.Siigo.Domain;

/// <summary>Los códigos de error de Siigo (<c>siigo.*</c>). Son contrato con el frontend, que traduce por ellos: no se renombran. Los de
/// las facturas son de Facturación electrónica; aquí quedan los que Siigo todavía lanza. El status lo decide el mapeo central
/// (<c>ApiExceptionHandler</c>), nunca un handler.</summary>
public static class SiigoErrorCodes
{
    /// <summary>409: otra conexión del tenant ya factura con esa empresa (<c>IX_settings_tenant_company</c>).</summary>
    public const string SettingsCompanyTaken = "siigo.settings.company_taken";

    /// <summary>422: la empresa no existe en el tenant o está inactiva.</summary>
    public const string SettingsCompanyInvalid = "siigo.settings.company_invalid";

    /// <summary>422: un vendedor se vincula a una membresía que no es del tenant ni tenía vínculo (spec 2026-11-20).</summary>
    public const string SettingsMemberNotFound = "siigo.settings.member_not_found";

    /// <summary>422: una lista de vínculos repite su clave (porcentaje, tasa o cuenta).</summary>
    public const string SettingsDuplicateLink = "siigo.settings.duplicate_link";

    /// <summary>422: los días de crédito no van sin su forma de pago, o están fuera de rango.</summary>
    public const string SettingsCreditInvalid = "siigo.settings.credit_invalid";

    /// <summary>422: un valor de la configuración pasa del largo de su columna (los validadores lo frenan antes con el campo).</summary>
    public const string SettingsValueTooLong = "siigo.settings.value_too_long";

    /// <summary>422: la variante que se quiere vincular no existe en el catálogo del tenant.</summary>
    public const string ProductVariantNotFound = "siigo.product.variant_not_found";

    /// <summary>422: Siigo no tiene un producto activo con ese id y ese código (el vínculo manual se valida contra Siigo).</summary>
    public const string ProductNotFoundInSiigo = "siigo.product.not_found_in_siigo";

    /// <summary>409: la conexión no se puede usar (pausada, con la clave rechazada, ilegible…); el motivo viaja en <c>details</c>.</summary>
    public const string ConnectionUnavailable = "siigo.connection_unavailable";

    /// <summary>409: las credenciales nuevas de la conexión son de otra cuenta de Siigo (los ids guardados no están en ella) y la
    /// edición no trae la confirmación; <c>mismatches</c> dice qué ids no aparecieron. No se guarda nada.</summary>
    public const string ConnectionAccountChanged = "siigo.connection.account_changed";

    /// <summary>503: Siigo no contestó o respondió un error transitorio.</summary>
    public const string Unavailable = "siigo.unavailable";

    /// <summary>502: Siigo contestó algo que no se sabe leer.</summary>
    public const string UnexpectedResponse = "siigo.unexpected_response";

    /// <summary>422: los comprobantes de pago suman más que el neto del pedido.</summary>
    public const string InvoicePaymentsExceedTotal = "siigo.invoice.payments_exceed_total";

    /// <summary>422: el cuerpo nombra un comprobante que no es del pedido.</summary>
    public const string InvoicePaymentsMismatch = "siigo.invoice.payments_mismatch";

    /// <summary>Siigo contestó un error de servicio (<c>documents_service</c>, <c>general_service</c>…): la factura no salió por una caída de
    /// Siigo, no por la plataforma ni por los datos del pedido. Reintenta en unos minutos.</summary>
    public const string InvoiceSiigoService = "siigo.invoice.siigo_service";
}
