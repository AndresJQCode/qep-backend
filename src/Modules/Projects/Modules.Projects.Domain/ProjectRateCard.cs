namespace Modules.Projects.Domain;

/// <summary>De dónde sale la tarifa de un rol en un proyecto (spec 2026-12-22, tarjeta 645).</summary>
public enum ProjectRateSource
{
    /// <summary>La congelada en la cotización del proyecto: no cambia aunque cambie la configuración.</summary>
    Quoted,

    /// <summary>La de la configuración de roles, al leer: sigue a la configuración.</summary>
    Settings,
}

/// <summary>Lo que se ve de un rol en un proyecto: su nombre actual, su tarifa, de dónde sale y si la configuración lo archivó.</summary>
public sealed record ProjectRoleRateView(string Name, decimal HourlyRate, ProjectRateSource Source, bool IsArchived);

/// <summary>
/// La tarifa de cada rol en un proyecto (spec 2026-12-22, tarjeta 645), calculada al leer y nunca guardada: la cotizada ya está congelada en su
/// fuente y la de la configuración debe seguir a la configuración. El nombre es siempre el actual (sólo la tarifa se congela). Un rol que se
/// cotizó usa la tarifa congelada aunque después se archive o se renombre; uno que no se cotizó (y todo proyecto en blanco, que no trae tarifas
/// cotizadas) usa la de la configuración.
/// </summary>
public sealed class ProjectRateCard
{
    private readonly Dictionary<Guid, ProjectRole> _roles;
    private readonly IReadOnlyDictionary<Guid, decimal> _quotedRates;

    public ProjectRateCard(IReadOnlyList<ProjectRole> roles, IReadOnlyDictionary<Guid, decimal> quotedRates)
    {
        ArgumentNullException.ThrowIfNull(roles);
        ArgumentNullException.ThrowIfNull(quotedRates);
        _roles = roles.ToDictionary(role => role.Id);
        _quotedRates = quotedRates;
    }

    /// <summary>La tarifa del rol, o <c>null</c> si la configuración no lo conoce (no existe o es de otra empresa).</summary>
    public ProjectRoleRateView? Find(Guid roleId)
    {
        if (!_roles.TryGetValue(roleId, out var role))
        {
            return null;
        }

        return _quotedRates.TryGetValue(roleId, out var quoted)
            ? new ProjectRoleRateView(role.Name, quoted, ProjectRateSource.Quoted, role.IsArchived)
            : new ProjectRoleRateView(role.Name, role.HourlyRate, ProjectRateSource.Settings, role.IsArchived);
    }

    /// <summary>El rol tiene tarifa congelada en la cotización del proyecto.</summary>
    public bool IsQuoted(Guid roleId) => _quotedRates.ContainsKey(roleId);
}
