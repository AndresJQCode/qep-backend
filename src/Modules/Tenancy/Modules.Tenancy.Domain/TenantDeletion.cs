namespace Modules.Tenancy.Domain;

/// <summary>
/// Spec 2026-12-08 (<c>tenancy.tenant_deletions</c>): el borrado irreversible de una empresa y el registro que le sobrevive, por
/// eso <see cref="TenantId"/> no tiene FK y el slug, el nombre y la nota se copian al pedirlo. El reclamo
/// (<see cref="Attempts"/>, <see cref="LeaseUntil"/>) lo escribe la cola por SQL, fuera del agregado.
/// </summary>
public sealed class TenantDeletion
{
    public const int NoteMaxLength = TenantChange.NoteMaxLength;
    public const int LastErrorMaxLength = 512;

    /// <summary>El código de dominio de toda operación que choca con una eliminación abierta.</summary>
    public const string InProgressCode = "tenancy.tenant.deletion_in_progress";

    /// <summary>Tarjeta 720: cuánto después de cerrar se purgan las filas de la empresa en el outbox, y cada cuánto se vuelve a mirar.
    /// Los eventos de cierre (<c>membership-removed</c>) se publican al completar, así que no se puede purgar antes.</summary>
    public static readonly TimeSpan OutboxPurgeDelay = TimeSpan.FromMinutes(15);

    private TenantDeletion()
    {
    }

    public Guid Id { get; private set; }

    public TenantId TenantId { get; private set; }

    public string Slug { get; private set; } = string.Empty;

    public string DisplayName { get; private set; } = string.Empty;

    public string? Note { get; private set; }

    public Guid RequestedBy { get; private set; }

    public DateTimeOffset RequestedAt { get; private set; }

    public TenantDeletionStatus Status { get; private set; }

    public int Attempts { get; private set; }

    public DateTimeOffset? LeaseUntil { get; private set; }

    public string? LastError { get; private set; }

    public DateTimeOffset? CompletedAt { get; private set; }

    /// <summary>Filas borradas por cada purgador, para el rastro; null hasta completar.</summary>
    public IReadOnlyDictionary<string, int>? PurgedRows { get; private set; }

    /// <summary>Spec 2026-12-10 §2.4: lo que pasó con cada cuenta al darla de baja ante su proveedor. Null = todavía no se dio de
    /// baja (o la eliminación es anterior a la baja); vacía = no había nada que dar de baja. Se anota una sola vez: un reintento no
    /// vuelve a llamar a los proveedores.</summary>
    public IReadOnlyList<TenantDeletionProviderEntry>? ProviderOffboarding { get; private set; }

    /// <summary>Cuándo toca purgar (o volver a mirar) las filas de la empresa en <c>platform.outbox_messages</c>. Null = no hay
    /// nada pendiente: no ha cerrado, ya no quedan filas, o cerró antes de la tarjeta 720. La pasada la corre la cola por SQL.</summary>
    public DateTimeOffset? OutboxPurgeDueAt { get; private set; }

    public static TenantDeletion Request(
        TenantId tenantId,
        string slug,
        string displayName,
        string? note,
        Guid requestedBy,
        DateTimeOffset requestedAt)
    {
        var trimmedNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (trimmedNote?.Length > NoteMaxLength)
        {
            throw new TenantDomainException(
                "tenancy.tenant.deletion_note_too_long",
                $"The note of a tenant deletion has at most {NoteMaxLength} characters.");
        }

        return new TenantDeletion
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            Slug = slug,
            DisplayName = displayName,
            Note = trimmedNote,
            RequestedBy = requestedBy,
            RequestedAt = requestedAt,
            Status = TenantDeletionStatus.Running,
        };
    }

    /// <summary>Recorta un mensaje al largo de <see cref="LastErrorMaxLength"/>, el de la columna: la única implementación, para el
    /// agregado y para quien arma el texto antes de guardarlo.</summary>
    public static string TruncateError(string error) =>
        error.Length <= LastErrorMaxLength ? error : error[..LastErrorMaxLength];

    /// <summary>Se agotaron los intentos: sólo la saca de ahí <see cref="Retry"/>.</summary>
    public void Fail(string error)
    {
        EnsureRunning();
        Status = TenantDeletionStatus.Failed;
        LastError = TruncateError(error);
    }

    public void Retry()
    {
        if (Status != TenantDeletionStatus.Failed)
        {
            throw new TenantDomainException(InProgressCode, $"Only a failed tenant deletion can be retried, not a {Status} one.");
        }

        Status = TenantDeletionStatus.Running;
        Attempts = 0;
        LeaseUntil = null;
    }

    public void Complete(DateTimeOffset occurredAt, IReadOnlyDictionary<string, int> purgedRows)
    {
        EnsureRunning();
        Status = TenantDeletionStatus.Completed;
        CompletedAt = occurredAt;
        LeaseUntil = null;
        PurgedRows = purgedRows;
        OutboxPurgeDueAt = occurredAt + OutboxPurgeDelay;
    }

    public void RecordProviderOffboarding(IReadOnlyList<TenantDeletionProviderEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        EnsureRunning();
        if (ProviderOffboarding is not null)
        {
            throw new InvalidOperationException("The provider offboarding of this tenant deletion is already recorded.");
        }

        ProviderOffboarding = [.. entries];
    }

    private void EnsureRunning()
    {
        if (Status != TenantDeletionStatus.Running)
        {
            throw new InvalidOperationException($"The tenant deletion is {Status}, not Running.");
        }
    }
}
