using System.Text.Json;
using System.Text.RegularExpressions;

namespace Modules.Identity.Domain;

/// <summary>Una columna tal como llega en el cuerpo: <c>Id</c> y <c>Visible</c> anulables a propósito, para que un campo
/// ausente se rechace en vez de guardarse como <c>false</c> o como cadena vacía.</summary>
public sealed record TableColumnDraft(string? Id, bool? Visible);

/// <summary>Una columna ya validada: lo que se guarda y lo que viaja de vuelta.</summary>
public sealed record TableColumn(string Id, bool Visible);

/// <summary>
/// Spec 2026-12-02 (preferencias de tabla): las columnas visibles y su orden en una tabla de la consola, por usuario y por
/// tenant. La identidad es <c>(UserId, TenantId, TableKey)</c>.
///
/// <para>El guardado es un upsert por SQL (<c>ON CONFLICT</c>), así que esta entidad sólo se lee y da forma a la tabla en EF;
/// las reglas viven en los métodos estáticos que usa el servicio.</para>
///
/// <para>El backend valida la FORMA de los ids, no el catálogo de columnas: ese catálogo es del frontend, y duplicarlo
/// acá haría que cada columna nueva pidiera un despliegue del backend. Un id bien formado que no exista se guarda y lo
/// descarta el cliente. Lo que sí es lista cerrada es la tabla: sin eso habría filas sin tope por usuario.</para>
/// </summary>
public sealed class UserTablePreference
{
    public const int MaxColumns = 50;

    public const int MaxIdLength = 32;

    /// <summary>Las tablas que guardan preferencias. Una tabla nueva se suma acá: un despliegue, sin migración.</summary>
    private static readonly string[] KnownTables = ["orders"];

    // `\z` y no `$`: en .NET `$` también casa antes de un salto de línea final, y `"client\n"` pasaría.
    private static readonly Regex ColumnIdPattern = new(
        @"^[a-zA-Z0-9_-]{1,32}\z",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private UserTablePreference()
    {
    }

    public UserId UserId { get; private set; }

    public Guid TenantId { get; private set; }

    public string TableKey { get; private set; } = string.Empty;

    /// <summary><c>[{ "id", "visible" }]</c> en <c>jsonb</c>, que conserva el orden del arreglo.</summary>
    public string ColumnsJson { get; private set; } = "[]";

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>La clave de la tabla, comparada exacta (<c>Orders</c> no vale), o <c>identity.preference.table.invalid</c>.</summary>
    public static string ParseTable(string? table)
    {
        if (table is not null && Array.Exists(KnownTables, known => string.Equals(known, table, StringComparison.Ordinal)))
        {
            return table;
        }

        throw new IdentityDomainException(
            "identity.preference.table.invalid",
            $"Table must be one of: {string.Join(", ", KnownTables)}.");
    }

    /// <summary>Valida la lista y la devuelve tal cual llegó, en su orden. Cualquier falla es
    /// <c>identity.preference.columns.invalid</c>.</summary>
    public static IReadOnlyList<TableColumn> ValidateColumns(IReadOnlyList<TableColumnDraft?>? columns)
    {
        if (columns is null || columns.Count is 0 or > MaxColumns)
        {
            throw Invalid($"Columns must have between 1 and {MaxColumns} items.");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var validated = new List<TableColumn>(columns.Count);
        foreach (var column in columns)
        {
            if (column is null)
            {
                throw Invalid("Columns cannot contain null items.");
            }

            if (column.Id is null || !ColumnIdPattern.IsMatch(column.Id))
            {
                throw Invalid("Each column id must be 1 to 32 characters of letters, digits, underscores or hyphens.");
            }

            if (column.Visible is null)
            {
                throw Invalid("Each column must say whether it is visible.");
            }

            if (!seen.Add(column.Id))
            {
                throw Invalid("Column ids cannot repeat.");
            }

            validated.Add(new TableColumn(column.Id, column.Visible.Value));
        }

        return validated;
    }

    public static string SerializeColumns(IReadOnlyList<TableColumn> columns) =>
        JsonSerializer.Serialize(columns, JsonOptions);

    public static IReadOnlyList<TableColumn> DeserializeColumns(string json) =>
        JsonSerializer.Deserialize<List<TableColumn>>(json, JsonOptions) ?? [];

    private static IdentityDomainException Invalid(string message) =>
        new("identity.preference.columns.invalid", message);
}
