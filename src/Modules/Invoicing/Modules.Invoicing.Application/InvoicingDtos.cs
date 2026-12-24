namespace Modules.Invoicing.Application;

// Spec 2026-12-15 §2. La forma de cada respuesta la decide lo que la pantalla de Facturación electrónica dibuja (backend for frontend):
// el motivo de cada decisión va en el DTO que la toma.

/// <summary>El proveedor de facturación de una empresa: su clave y el nombre que se pinta.</summary>
public sealed record InvoicingProviderRefDto(string Key, string Name);

/// <summary>Una conexión del proveedor. Si la de la asignación ya no existe (se borró en Integrations) viaja con el nombre vacío: la
/// pantalla sigue mostrando que la empresa factura con una conexión y deja cambiarla o quitarla.</summary>
public sealed record InvoicingConnectionDto(Guid Id, string Name);

/// <summary>
/// Una fila de la pantalla: la empresa, su proveedor y su conexión (nulos si no factura), el estado y lo que le falta.
/// <paramref name="Status"/> (<c>Ready</c>, <c>Incomplete</c>, <c>NotInvoicing</c>, por nombre) y <paramref name="MissingSteps"/> se
/// calculan aquí porque la pantalla no conoce los pasos de cada proveedor; <paramref name="MissingSteps"/> viaja siempre, vacía si no
/// factura o si está lista. <paramref name="Version"/> 0 es una empresa sin asignación guardada: es el <c>If-Match</c> del primer
/// <c>PUT</c>.
/// </summary>
public sealed record InvoicingCompanyDto(
    Guid CompanyId,
    string Name,
    string TaxId,
    long Version,
    InvoicingProviderRefDto? Provider,
    InvoicingConnectionDto? Connection,
    string Status,
    IReadOnlyList<string> MissingSteps);

/// <summary>La pantalla entera. <paramref name="HasConnections"/> es si el tenant tiene alguna conexión de algún proveedor: sin ninguna, la
/// pantalla no muestra el selector sino el camino para crear una (mesa «sin conexiones»), y no puede deducirlo de las empresas.</summary>
public sealed record InvoicingCompaniesDto(bool HasConnections, IReadOnlyList<InvoicingCompanyDto> Companies);

/// <summary>Un proveedor con las conexiones que la empresa puede elegir: las libres y la que ya usa.</summary>
public sealed record InvoicingProviderOptionDto(string Key, string Name, IReadOnlyList<InvoicingConnectionDto> Connections);

/// <summary>
/// Los proveedores que ofrecen al menos una conexión elegible. <b>Un proveedor sin conexiones elegibles se omite, no viaja vacío</b>
/// (decisión de la tarjeta 516, excepción deliberada a la regla de CLAUDE.md de que las colecciones de tamaño fijo viajan completas
/// aun en cero). Esa regla existe para que la pantalla no tenga que conocer el enum del backend para dibujar el elemento que falta; acá
/// la lista de proveedores no es un enum que el frontend tenga: el nombre y la clave salen de este mismo endpoint, y un proveedor sin
/// conexiones elegibles no tiene nada que dibujar en un selector de conexiones (un grupo vacío obligaría a la pantalla a filtrarlo o a
/// dibujar un grupo deshabilitado sin acción). Que el tenant no tenga <b>ninguna</b> conexión ya lo dice
/// <see cref="InvoicingCompaniesDto.HasConnections"/>. Si el frontend necesita los proveedores vacíos, es una tarjeta nueva con su
/// contrato.
/// </summary>
public sealed record InvoicingOptionsDto(IReadOnlyList<InvoicingProviderOptionDto> Providers);
