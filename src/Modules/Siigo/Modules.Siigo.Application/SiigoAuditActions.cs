namespace Modules.Siigo.Application;

/// <summary>Spec 2026-11-18 §5.7: las acciones de auditoría de Siigo. Son contrato con la pantalla de auditoría: no se renombran.</summary>
public static class SiigoAuditActions
{
    /// <summary>Se guardó un paso de la configuración de una conexión; lleva los pasos cambiados, sin valores de Siigo.</summary>
    public const string SettingsUpdated = "siigo.settings.updated";

    /// <summary>Las credenciales de la conexión pasaron a otra cuenta de Siigo y la configuración se borró (con la confirmación de quien
    /// editó). Lleva sólo el nombre del paso, nunca ids ni valores.</summary>
    public const string SettingsAccountReset = "siigo.settings.account_reset";

    /// <summary>El recurso de las entradas de configuración: la conexión de Integrations (con el mismo nombre que le dan Shopify y
    /// Messaging).</summary>
    public const string ConnectionResourceType = "integration_connection";
}
