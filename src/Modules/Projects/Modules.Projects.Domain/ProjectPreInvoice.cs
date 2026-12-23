namespace Modules.Projects.Domain;

/// <summary>En qué va una prefactura. Viaja y se guarda por nombre. <see cref="Generated"/> y <see cref="Sent"/> están abiertas;
/// <see cref="ChangesRequested"/> y <see cref="Voided"/> son finales. <see cref="Sent"/> la escribe el envío por correo (tarjeta 659).</summary>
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

/// <summary>Lo que había antes de un envío, para deshacerlo si el correo falla (tarjeta 659). <paramref name="Id"/> es el del envío.</summary>
public readonly record struct ProjectPreInvoiceSend(
    Guid Id, ProjectPreInvoiceStatus PreviousStatus, DateTimeOffset? PreviousSentAt, Guid? PreviousSendId);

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

    /// <summary>Lo que dura el reclamo de un envío: más que los 30 s del proveedor de correo y los guardados.</summary>
    public static readonly TimeSpan SendLease = TimeSpan.FromMinutes(2);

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

    /// <summary>Cuándo se envió por última vez; <c>null</c> si nunca salió.</summary>
    public DateTimeOffset? SentAt { get; private set; }

    /// <summary>El último envío; el enlace de ese envío lleva este mismo id.</summary>
    public Guid? SendId { get; private set; }

    /// <summary>Desde cuándo hay un correo saliendo; <c>null</c> si ninguno.</summary>
    public DateTimeOffset? SendingSince { get; private set; }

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

    /// <summary>Hay un correo saliendo: el reclamo vence solo a los <see cref="SendLease"/>.</summary>
    public bool IsBeingSent(DateTimeOffset now) => SendingSince is { } since && now < since + SendLease;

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

    internal ProjectPreInvoiceSend Send(Guid sendId, DateTimeOffset now)
    {
        var previous = new ProjectPreInvoiceSend(sendId, Status, SentAt, SendId);
        Status = ProjectPreInvoiceStatus.Sent;
        SentAt = now;
        SendId = sendId;
        SendingSince = now;
        return previous;
    }

    internal void FinishSend() => SendingSince = null;

    /// <summary>El correo no salió. Si la respondió el cliente, sí llegó: sólo se suelta el reclamo. El estado vuelve sólo si sigue
    /// <see cref="ProjectPreInvoiceStatus.Sent"/>: lo que pasó mientras salía el correo se conserva.</summary>
    internal void UndoSend(ProjectPreInvoiceSend send)
    {
        SendingSince = null;
        if (RespondedBy == ProjectPreInvoiceResponder.Client)
        {
            return;
        }

        SentAt = send.PreviousSentAt;
        SendId = send.PreviousSendId;
        if (Status == ProjectPreInvoiceStatus.Sent)
        {
            Status = send.PreviousStatus;
        }
    }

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
