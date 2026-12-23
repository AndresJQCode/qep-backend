namespace Modules.Projects.Domain;

/// <summary>En qué va una prefactura. Viaja y se guarda por nombre. <see cref="Generated"/> y <see cref="Sent"/> están abiertas;
/// <see cref="ChangesRequested"/> y <see cref="Voided"/> son finales. <see cref="Sent"/> se declara para que un pod anterior pueda leer la fila
/// cuando exista el envío por correo; nada lo escribe todavía.</summary>
public enum ProjectPreInvoiceStatus
{
    Generated,
    Sent,
    Accepted,
    ChangesRequested,
    Voided,
}

/// <summary>Lo que se le puede responder a una prefactura.</summary>
public enum ProjectPreInvoiceAnswer
{
    Accepted,
    ChangesRequested,
}

/// <summary>Quién respondió: el cliente o alguien del equipo. <see cref="Client"/> lo escribirá el enlace público; nada lo escribe
/// todavía.</summary>
public enum ProjectPreInvoiceResponder
{
    Client,
    Member,
}

/// <summary>La empresa que factura y su cuenta en este momento; <c>Account</c> nulo es «no hay cuenta».</summary>
public sealed record ProjectBillingPayee(Guid? CompanyId, ProjectBillingAccount? Account);

/// <summary>
/// Prefactura (<c>PreInvoice</c>): el resumen de un Cobro que el cliente acepta antes de facturar; sin valor fiscal (spec 2026-12-23,
/// tarjeta 658). Vive dentro del agregado <see cref="ProjectCharge"/>: sólo el cobro la crea y la cambia, y cada cambio sube la versión del
/// cobro. Los montos no se copian: son los del cobro, inmutables desde <c>Confirmed</c>. La cuenta sí se congela al generarla.
/// </summary>
public sealed class ProjectPreInvoice
{
    /// <summary>El tope del comentario de la respuesta.</summary>
    public const int CommentMaxLength = 500;

    private ProjectPreInvoice()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid ChargeId { get; private set; }

    /// <summary>El consecutivo de la empresa, en su propia serie y sin prefijo.</summary>
    public long Number { get; private set; }

    public ProjectPreInvoiceStatus Status { get; private set; }

    public string? BankName { get; private set; }

    public string? AccountNumber { get; private set; }

    public string? AccountCurrency { get; private set; }

    /// <summary>La cuenta a la que se transfiere, o <c>null</c>. Se guarda entera o nada: una cuenta no tiene id en la empresa.</summary>
    public ProjectBillingAccount? BillingAccount =>
        BankName is { } bank && AccountNumber is { } number && AccountCurrency is { } currency
            ? new ProjectBillingAccount(bank, number, currency)
            : null;

    public DateTimeOffset? RespondedAt { get; private set; }

    public ProjectPreInvoiceResponder? RespondedBy { get; private set; }

    /// <summary>El comentario de la respuesta, recortado; vacío queda <c>null</c>.</summary>
    public string? Comment { get; private set; }

    /// <summary>Por qué se anuló. No viaja en el contrato; la auditoría sólo lleva nombres de campos, así que vive acá.</summary>
    public string? VoidReason { get; private set; }

    public DateTimeOffset? VoidedAt { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Sin responder.</summary>
    public bool IsOpen => Status is ProjectPreInvoiceStatus.Generated or ProjectPreInvoiceStatus.Sent;

    /// <summary>Vigente: abierta o aceptada. A lo sumo una por cobro.</summary>
    public bool IsLive => IsOpen || Status == ProjectPreInvoiceStatus.Accepted;

    internal static ProjectPreInvoice Create(Guid tenantId, Guid chargeId, long number, ProjectBillingAccount? account, DateTimeOffset now) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            ChargeId = chargeId,
            Number = number,
            Status = ProjectPreInvoiceStatus.Generated,
            BankName = account?.BankName,
            AccountNumber = account?.AccountNumber,
            AccountCurrency = account?.Currency,
            CreatedAt = now,
        };

    internal void Respond(ProjectPreInvoiceAnswer answer, string? comment, ProjectPreInvoiceResponder responder, DateTimeOffset now)
    {
        var trimmed = comment?.Trim();
        if (trimmed is not null)
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThan(trimmed.Length, CommentMaxLength, nameof(comment));
        }

        Status = answer == ProjectPreInvoiceAnswer.Accepted
            ? ProjectPreInvoiceStatus.Accepted
            : ProjectPreInvoiceStatus.ChangesRequested;
        Comment = string.IsNullOrEmpty(trimmed) ? null : trimmed;
        RespondedBy = responder;
        RespondedAt = now;
    }

    internal void Void(string reason, DateTimeOffset now)
    {
        Status = ProjectPreInvoiceStatus.Voided;
        VoidReason = reason;
        VoidedAt = now;
    }

    internal void CompleteAccount(ProjectBillingAccount account)
    {
        BankName = account.BankName;
        AccountNumber = account.AccountNumber;
        AccountCurrency = account.Currency;
    }
}
