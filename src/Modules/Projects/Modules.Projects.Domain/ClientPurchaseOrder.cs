namespace Modules.Projects.Domain;

/// <summary>Lo que hace falta para registrar una orden de compra del cliente (tarjeta 664). <c>Currency</c> es la del plan al crearla: un
/// proyecto en blanco puede cambiar de moneda después.</summary>
public sealed record ClientPurchaseOrderData(
    string Number,
    DateOnly IssuedOn,
    decimal? Amount,
    string Currency,
    string? Note,
    Guid FileId,
    string FileName,
    IReadOnlyCollection<Guid> MilestoneIds);

/// <summary>
/// Orden de compra del cliente (<c>ClientPurchaseOrder</c>): el documento con que el cliente autoriza uno o varios cobros (tarjeta 664). No es la
/// orden de compra del módulo Compras, que es lo que la empresa le compra a un proveedor. Vive fuera de <see cref="Project"/> como el cobro. Los
/// cobros que cubre no se guardan aquí (cada cobro lleva la suya, así que «una como máximo» es por construcción); lo que sí se guarda son los hitos
/// y, al anularla, los cobros vivos que tenía, como historial. Se anula, no se borra.
/// </summary>
public sealed class ClientPurchaseOrder
{
    public const int NumberMaxLength = 60;

    public const int NoteMaxLength = 500;

    public const int VoidReasonMaxLength = 500;

    public const int FileNameMaxLength = 260;

    private List<Guid> _milestoneIds = [];
    private List<Guid> _voidedChargeIds = [];

    private ClientPurchaseOrder()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid ProjectId { get; private set; }

    /// <summary>El número que el cliente le puso, recortado.</summary>
    public string Number { get; private set; } = string.Empty;

    public DateOnly IssuedOn { get; private set; }

    /// <summary>Antes de IVA; <c>null</c> es sin valor.</summary>
    public decimal? Amount { get; private set; }

    public string Currency { get; private set; } = string.Empty;

    public string? Note { get; private set; }

    public Guid FileId { get; private set; }

    public string FileName { get; private set; } = string.Empty;

    public IReadOnlyList<Guid> MilestoneIds => _milestoneIds;

    public string? VoidReason { get; private set; }

    public DateTimeOffset? VoidedAt { get; private set; }

    /// <summary>Los cobros vivos que llevaba al anularla. Vacía mientras esté vigente.</summary>
    public IReadOnlyList<Guid> VoidedChargeIds => _voidedChargeIds;

    public long Version { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Vigente: no se ha anulado.</summary>
    public bool IsInForce => VoidedAt is null;

    public static ClientPurchaseOrder Create(Guid tenantId, Guid projectId, ClientPurchaseOrderData data, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(data);
        var number = data.Number?.Trim();
        ArgumentException.ThrowIfNullOrEmpty(number, nameof(data));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(number.Length, NumberMaxLength, nameof(data));
        ArgumentException.ThrowIfNullOrWhiteSpace(data.Currency);
        ArgumentException.ThrowIfNullOrWhiteSpace(data.FileName);
        var note = data.Note?.Trim();
        if (string.IsNullOrEmpty(note))
        {
            note = null;
        }
        else
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThan(note.Length, NoteMaxLength, nameof(data));
        }

        return new ClientPurchaseOrder
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            ProjectId = projectId,
            Number = number,
            IssuedOn = data.IssuedOn,
            Amount = data.Amount,
            Currency = data.Currency,
            Note = note,
            FileId = data.FileId,
            FileName = data.FileName,
            _milestoneIds = [.. data.MilestoneIds.Distinct()],
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now,
        };
    }

    /// <summary>Una orden anulada ya no cubre nada: el hito queda libre.</summary>
    public bool CoversMilestone(Guid milestoneId) => IsInForce && _milestoneIds.Contains(milestoneId);

    public void CoverMilestone(Guid milestoneId, DateTimeOffset now)
    {
        if (_milestoneIds.Contains(milestoneId))
        {
            return;
        }

        _milestoneIds = [.. _milestoneIds, milestoneId];
        Touch(now);
    }

    public void ReleaseMilestone(Guid milestoneId, DateTimeOffset now)
    {
        if (!_milestoneIds.Contains(milestoneId))
        {
            return;
        }

        _milestoneIds = [.. _milestoneIds.Where(id => id != milestoneId)];
        Touch(now);
    }

    /// <summary>Anula con su motivo (recortado) y guarda los cobros vivos que tenía. Conserva los hitos como historial. Una ya anulada es 422
    /// <c>already_voided</c> y no cambia nada.</summary>
    public void Void(string reason, IReadOnlyCollection<Guid> liveChargeIds, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(liveChargeIds);
        var trimmed = reason?.Trim();
        ArgumentException.ThrowIfNullOrEmpty(trimmed, nameof(reason));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(trimmed.Length, VoidReasonMaxLength, nameof(reason));
        if (!IsInForce)
        {
            throw new ProjectsDomainException(ProjectsErrorCodes.PurchaseOrderAlreadyVoided, "The purchase order is already voided.");
        }

        VoidReason = trimmed;
        VoidedAt = now;
        _voidedChargeIds = [.. liveChargeIds];
        Touch(now);
    }

    private void Touch(DateTimeOffset now)
    {
        Version++;
        UpdatedAt = now;
    }
}
