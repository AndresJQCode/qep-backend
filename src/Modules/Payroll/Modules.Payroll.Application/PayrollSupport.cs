using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Payroll.Application;

/// <summary>Lo que repiten los casos de uso de Payroll.</summary>
internal static class PayrollSupport
{
    /// <summary>El 428 de toda escritura de Payroll. El <c>If-Match</c> llega crudo al caso de uso y se lee con <c>IfMatchPrecondition</c>
    /// <b>después</b> de autorizar: quien opera en otro tenant recibe 403 y no un 428 sobre un encabezado que todavía no puede usar. La
    /// primera escritura de la configuración de una empresa (R-17) lo lee con <c>IfMatchZero.Accepted</c>: todavía no hay fila y el
    /// <c>GET</c> responde <c>version: 0</c>.</summary>
    private const string IfMatchRequired = "A valid If-Match header containing the loaded record version is required.";

    /// <summary>La versión cargada del <c>If-Match</c>; el 0 no vale (el recurso ya existe). Sin un valor válido: 428 con el mensaje de Payroll.</summary>
    public static long RequireVersion(string? ifMatch) =>
        IfMatchPrecondition.RequireVersion(ifMatch, IfMatchZero.Rejected, IfMatchRequired);

    /// <summary>Como <see cref="RequireVersion"/> pero el 0 vale: la primera escritura de la configuración aún no tiene fila (R-17).</summary>
    public static long RequireVersionOrZero(string? ifMatch) =>
        IfMatchPrecondition.RequireVersion(ifMatch, IfMatchZero.Accepted, IfMatchRequired);

    /// <summary>Una escritura se aplica sobre lo que la pantalla cargó: otra versión es 412.</summary>
    public static void EnsureVersion(long current, long expected)
    {
        if (current != expected)
        {
            throw new RequestConcurrencyException("concurrency.conflict", "The payroll record changed after it was loaded.");
        }
    }

    public static void Diff<T>(List<string> fields, string name, T before, T after)
    {
        if (!EqualityComparer<T>.Default.Equals(before, after))
        {
            fields.Add(name);
        }
    }

    public static void PublishAudit(
        IPayrollAuditPublisher audit,
        IExecutionContext executionContext,
        Guid tenantId,
        string action,
        string resource,
        string resourceId,
        IReadOnlyCollection<string> changedFields,
        DateTimeOffset now) =>
        audit.Publish(tenantId, executionContext.SubjectId, action, resource, resourceId, "success", changedFields, now);
}
