using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>
/// La huella de un perfil operativo: <c>PRM-</c> y los 6 primeros hex en mayúscula del SHA-256 de su JSON canónico, sin la estrategia
/// (spec 2026-12-07 de la simulación §2.3). Dice si el perfil sobre el que se simuló es el que se va a activar; no es una firma.
/// Se calcula siempre sobre el perfil ya normalizado, así que el orden de una lista que el mapper ordena no la cambia (equipos y
/// operarios conservan el suyo: cambiarlo es otro perfil). Las opciones son propias y fijas: cambiarlas cambia todas las huellas, así que
/// la versión guardada la conserva en columna. Pública y sin estado: las pruebas de integración la usan para armar estrategias válidas.
/// </summary>
public static class OperatingProfileFingerprint
{
    private static readonly JsonSerializerOptions Canonical = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new ScaleFreeDecimalConverter() },
    };

    public static string Of(OperatingProfileSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var json = JsonSerializer.SerializeToUtf8Bytes(settings with { Strategy = null }, Canonical);
        return "PRM-" + Convert.ToHexString(SHA256.HashData(json))[..6];
    }

    /// <summary>La huella de un cuerpo que ya pasó el validador.</summary>
    public static string Of(OperatingProfileSettingsRequest validRequest) => Of(OperatingProfileMapper.ToSettings(validRequest));

    /// <summary><c>5</c> y <c>5.00</c> son el mismo dato: un decimal conserva su escala al serializarse y la huella no puede depender de
    /// ella.</summary>
    private sealed class ScaleFreeDecimalConverter : JsonConverter<decimal>
    {
        public override decimal Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.GetDecimal();

        public override void Write(Utf8JsonWriter writer, decimal value, JsonSerializerOptions options) =>
            writer.WriteRawValue(value.ToString("G29", CultureInfo.InvariantCulture));
    }
}
