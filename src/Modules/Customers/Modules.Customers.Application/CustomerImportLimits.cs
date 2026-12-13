namespace Modules.Customers.Application;

/// <summary>
/// Tarjeta gXTzsqKn, caso 3: los topes de la importación masiva de clientes que el handler necesita. Infrastructure los saca de la
/// sección <c>Customers:Import</c> (<c>CustomerImportOptions</c>), como <c>AiWorkerOptions.ToTimings()</c> lo hace con
/// <c>AiSessionTimings</c>: Application no lee configuración. <paramref name="MaxRows"/> son las filas con datos que admite un archivo;
/// el resto se rechaza con 422 <c>customers.import.too_many_rows</c> sin leerlo ni validarlo.
/// </summary>
public sealed record CustomerImportLimits(int MaxRows);
