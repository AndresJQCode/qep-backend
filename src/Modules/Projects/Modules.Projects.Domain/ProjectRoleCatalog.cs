namespace Modules.Projects.Domain;

/// <summary>Un rol como lo pide el <c>PUT /roles</c>: la pantalla genera el <see cref="Id"/> de uno nuevo. <see cref="Rates"/> ya trae todas las
/// tarifas del rol: quien arma la entrada resuelve el cuerpo sin <c>rates</c> (cambia sólo la de la moneda de la empresa y conserva las demás).</summary>
public sealed record ProjectRoleInput(Guid Id, string Name, RoleRates Rates, bool Archived);

/// <summary>
/// La lista de roles del tenant, reemplazada entera en cada guardado (calco de <c>ReasonCatalog.Replace</c> de Pipeline). La unicidad
/// del nombre, sin distinguir mayúsculas, la garantiza esta clase sobre la lista completa y no un índice único: intercambiar dos
/// nombres en un solo guardado chocaría a mitad del <c>UPDATE</c> fila por fila y saldría un <c>name_taken</c> falso.
/// </summary>
public static class ProjectRoleCatalog
{
    public const int MaxRoles = 100;

    /// <summary>
    /// Aplica <paramref name="inputs"/> sobre <paramref name="current"/> y devuelve los roles nuevos, para que el repositorio los
    /// agregue. Orden de las comprobaciones: tope, id repetido, rol guardado que falta, nombre repetido. Después cada rol queda en la
    /// posición de su lugar en la lista (desde 1). <paramref name="tenantCurrency"/> es la moneda de la empresa: decide la base de cada rol
    /// (<see cref="ProjectRole.Place"/>) y no se completa con un valor por defecto.
    /// </summary>
    public static IReadOnlyList<ProjectRole> Replace(
        Guid tenantId,
        IReadOnlyCollection<ProjectRole> current,
        IReadOnlyList<ProjectRoleInput> inputs,
        string tenantCurrency,
        DateTimeOffset now)
    {
        if (inputs.Count > MaxRoles)
        {
            throw Failed("Roles", $"Puedes guardar hasta {MaxRoles} roles.");
        }

        if (inputs.Select(input => input.Id).Distinct().Count() != inputs.Count)
        {
            throw Failed("Roles", "Hay roles repetidos en la lista.");
        }

        var inputIds = inputs.Select(input => input.Id).ToHashSet();
        if (current.Any(role => !inputIds.Contains(role.Id)))
        {
            throw Failed("Roles", "Un rol guardado no se borra: márcalo como archivado.");
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < inputs.Count; index++)
        {
            if (!seen.Add(inputs[index].Name.Trim()))
            {
                throw new ProjectsDomainException(
                    ProjectsErrorCodes.RoleNameTaken,
                    "Another role already uses that name.",
                    new Dictionary<string, string[]>(StringComparer.Ordinal)
                    {
                        [$"Roles[{index}].Name"] = ["Ya existe un rol con ese nombre."],
                    });
            }
        }

        var existing = current.ToDictionary(role => role.Id);
        var created = new List<ProjectRole>();
        for (var index = 0; index < inputs.Count; index++)
        {
            var input = inputs[index];
            var position = index + 1;
            if (existing.TryGetValue(input.Id, out var role))
            {
                role.Place(input.Name, input.Rates, tenantCurrency, input.Archived, position, now);
            }
            else
            {
                created.Add(ProjectRole.Create(tenantId, input.Id, input.Name, input.Rates, tenantCurrency, input.Archived, position, now));
            }
        }

        return created;
    }

    private static ProjectsDomainException Failed(string field, string message) =>
        new(
            ProjectsErrorCodes.ValidationFailed,
            "The role list is not valid.",
            new Dictionary<string, string[]>(StringComparer.Ordinal) { [field] = [message] });
}
