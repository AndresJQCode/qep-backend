using Modules.Identity.Application;

namespace Bootstrapper;

/// <summary>
/// Las dos reglas del nombre visible de un miembro (decisión del owner, 2026-12-13). Interna (consola): el nombre de la membresía y,
/// sin él, el correo. Hacia el cliente (WhatsApp, PDF, correo al cliente, ticket): sólo el nombre, nunca el correo. La segunda no
/// recibe el correo a propósito: la firma la garantiza, no la disciplina de cada adaptador.
/// </summary>
internal static class MemberDisplayName
{
    public const string NoName = "Sin nombre";

    public static string? ForConsole(string? displayName, string? email) =>
        !string.IsNullOrWhiteSpace(displayName) ? displayName
        : !string.IsNullOrWhiteSpace(email) ? email
        : null;

    public static string ForConsole(string? displayName, string? email, string fallback) =>
        ForConsole(displayName, email) ?? fallback;

    public static string? ForCustomer(string? displayName) =>
        string.IsNullOrWhiteSpace(displayName) ? null : displayName;

    public static string ForCustomer(string? displayName, string fallback) => ForCustomer(displayName) ?? fallback;

    /// <summary>
    /// Los correos de los miembros sin nombre, en un solo viaje a Identity: una consulta por fila es una ida y vuelta de red por
    /// miembro con la base en otro nodo. Si todos tienen nombre no consulta.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, string>> EmailsOfUnnamedAsync(
        IUserDirectory users, IEnumerable<(Guid UserId, string? DisplayName)> members, CancellationToken cancellationToken)
    {
        var unnamed = members
            .Where(member => string.IsNullOrWhiteSpace(member.DisplayName))
            .Select(member => member.UserId)
            .Distinct()
            .ToList();
        return unnamed.Count == 0
            ? new Dictionary<Guid, string>()
            : await users.GetEmailsAsync(unnamed, cancellationToken);
    }
}
