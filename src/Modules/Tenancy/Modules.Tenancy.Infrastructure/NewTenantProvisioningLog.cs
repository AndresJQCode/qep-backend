using Microsoft.Extensions.Logging;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Infrastructure;

internal sealed class NewTenantProvisioningLog(ILogger<NewTenantProvisioningLog> logger) : INewTenantProvisioningLog
{
    private static readonly Action<ILogger, Guid, string, Exception?> LogFailed =
        LoggerMessage.Define<Guid, string>(
            LogLevel.Error,
            new EventId(4111, nameof(LogFailed)),
            "The new tenant {TenantId} was created but its provisioning step {Step} failed. The tenant keeps the defaults of that module.");

    public void Failed(TenantId tenantId, string stepName, Exception exception) =>
        LogFailed(logger, tenantId.Value, stepName, exception);
}
