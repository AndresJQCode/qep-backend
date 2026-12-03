namespace Modules.Wms.Domain.Control;

/// <summary>Lo que el estado de un ajuste deja hacer (<see cref="Adjustment.AllowedActions"/>). El orden de los miembros es el del
/// contrato, y la pantalla pinta los botones en ese orden.</summary>
public enum AdjustmentAction
{
    Approve,
    Post,
    Reject,
}
