using Modules.Buyers.Domain;

namespace Modules.Buyers.Application;

/// <summary>
/// Las constantes del bloqueo del login por cuenta, como <c>BuyerAccount.UnverifiedRetention</c> y los cupos de <c>Program.cs</c>: no
/// salen de configuración. Valores recomendados (ajustables por el owner): 5 intentos de contraseña por correo en una ventana fija de
/// 15 minutos; el sexto queda bloqueado, aunque traiga la contraseña correcta, hasta que la ventana vence. Una contraseña correcta o
/// un restablecimiento devuelven el contador a cero.
/// </summary>
public static class BuyerLoginLockout
{
    public const int MaxFailures = 5;

    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    /// <summary>
    /// La clave del contador: el correo normalizado, o el texto recortado en minúsculas si no normaliza. Existe o no la cuenta, para
    /// que el 429 no delate qué correos están registrados.
    /// </summary>
    public static string KeyOf(string email)
    {
        var trimmed = (email ?? string.Empty).Trim();
        return BuyerEmail.TryNormalize(trimmed, out var normalized) ? normalized : trimmed.ToLowerInvariant();
    }
}
