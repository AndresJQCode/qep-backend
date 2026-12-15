using FluentValidation;
using FluentValidation.Results;
using Modules.Payroll.Domain;

namespace Modules.Payroll.Application;

/// <summary>Una pestaña de la bandeja. Las anuladas caen en <see cref="Cancelled"/>: ni están vigentes ni esperan nada.</summary>
public enum LeaveRequestInboxView
{
    Pending,
    Approved,
    Rejected,
    Cancelled,
}

public static class LeaveRequestInboxViews
{
    // Sin vista es la pestaña con la que abre la pantalla; un valor desconocido se rechaza con su campo, no se ignora.
    public static IReadOnlyList<LeaveRequestStatus> StatusesOf(string? view)
    {
        if (string.IsNullOrEmpty(view))
        {
            return [LeaveRequestStatus.Pending];
        }

        if (!EnumNames.TryParse<LeaveRequestInboxView>(view, out var parsed))
        {
            throw new ValidationException(
            [
                new ValidationFailure("view", "Elige una vista válida (Pending, Approved, Rejected, Cancelled).")
            ]);
        }

        return parsed switch
        {
            LeaveRequestInboxView.Approved => [LeaveRequestStatus.Approved],
            LeaveRequestInboxView.Rejected => [LeaveRequestStatus.Rejected],
            LeaveRequestInboxView.Cancelled => [LeaveRequestStatus.Cancelled, LeaveRequestStatus.Annulled],
            _ => [LeaveRequestStatus.Pending],
        };
    }
}

public static class LeaveRequestInboxPaging
{
    public const int DefaultPageSize = 25;
    public const int MaxPageSize = 100;

    public static int NormalizePage(int page) => Math.Max(1, page);

    // Un tamaño fuera de rango no es un error: la pantalla pide lo que cabe y recibe lo permitido.
    public static int NormalizePageSize(int pageSize) =>
        pageSize < 1 ? DefaultPageSize : Math.Min(pageSize, MaxPageSize);
}
