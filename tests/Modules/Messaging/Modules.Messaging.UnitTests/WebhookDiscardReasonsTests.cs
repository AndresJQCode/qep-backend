using Modules.Messaging.Infrastructure.Webhook;

namespace Modules.Messaging.UnitTests;

/// <summary>Los motivos de <c>qep_webhook_discarded_total</c> son contrato: la alerta <c>QepWebhookDiscarding</c> de
/// <c>migracion-k8s</c> los lee por nombre. Renombrar uno compila y deja la alerta muda; esta prueba lo pone en rojo.</summary>
public sealed class WebhookDiscardReasonsTests
{
    [Fact]
    public void TheReasonsAreTheContractTheAlertsRead() =>
        Assert.Equal(
            ["unknown_route", "without_user_id", "paused", "module_off", "foreign_status", "unhandled_field", "foreign_event", "ignored", "history_invalid", "tenant_deleted"],
            WebhookDiscardReasons.All);

    /// <summary>Spec 2026-12-09 §2.6: el descarte de una empresa que se elimina es esperado y no tiene nada que hacer; no alerta.</summary>
    [Fact]
    public void TheTenantDeletedReasonDoesNotAlert()
    {
        Assert.Equal("tenant_deleted", WebhookDiscardReasons.TenantDeleted);
        Assert.Equal(["unknown_route", "without_user_id"], WebhookDiscardReasons.Alerting);
    }

    [Fact]
    public void TheProvidersAreTheContractTheAlertsRead()
    {
        Assert.Equal("whatsapp", WebhookDiscardProviders.WhatsApp);
        Assert.Equal("instagram", WebhookDiscardProviders.Instagram);
    }
}
