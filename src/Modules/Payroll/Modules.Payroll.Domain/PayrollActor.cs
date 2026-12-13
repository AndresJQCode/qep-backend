namespace Modules.Payroll.Domain;

/// <summary>
/// Quien actúa sobre un período: el usuario y el nombre de su membresía en el momento de escribir o, sin él, su correo ("Sin nombre"
/// si no tenía ninguno). El nombre se corta acá a lo que caben las fotos del período y de su historial (<c>varchar(200)</c>): un
/// correo llega a 254.
/// </summary>
public sealed record PayrollActor(Guid SubjectId, string DisplayName)
{
    public const int DisplayNameMaxLength = 200;

    public string DisplayName { get; } =
        DisplayName.Length <= DisplayNameMaxLength ? DisplayName : DisplayName[..DisplayNameMaxLength];
}
