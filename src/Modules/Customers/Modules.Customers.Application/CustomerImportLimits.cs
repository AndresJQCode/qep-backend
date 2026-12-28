namespace Modules.Customers.Application;

/// <summary>
/// Tarjeta gXTzsqKn, caso 3: los topes de la importación masiva de clientes que el handler necesita. Infrastructure los saca de la
/// sección <c>Customers:Import</c> (<c>CustomerImportOptions</c>), como <c>AiWorkerOptions.ToTimings()</c> lo hace con
/// <c>AiSessionTimings</c>: Application no lee configuración. <paramref name="MaxRows"/> son las filas con datos que admite un archivo;
/// el resto se rechaza con 422 <c>customers.import.too_many_rows</c> sin leerlo ni validarlo. <paramref name="MaxPlanPasses"/> son las
/// pasadas con que se arma, con los bloqueos tomados, el plan de las filas con «Empresa» (revisión de seguridad, CWE-407); al llegar
/// se escribe el último plan válido. No tiene clave de configuración: es parámetro para poder probar el tope.
/// </summary>
public sealed record CustomerImportLimits(int MaxRows, int MaxPlanPasses = 100);
