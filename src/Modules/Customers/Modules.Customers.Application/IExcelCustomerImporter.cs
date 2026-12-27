namespace Modules.Customers.Application;

/// <summary>
/// Las trece columnas que la importacion masiva de clientes (Fase 5) espera y que la plantilla
/// descargable (Fase 6) genera — el contrato exacto entre las dos fases. En espanol y en este
/// orden: es el mismo vocabulario que ya usa el resto del sistema, y el orden es el que la
/// plantilla escribe.
/// </summary>
public static class CustomerImportColumns
{
    /// <summary>
    /// Opcional y primera columna: vacia, la fila crea un cliente nuevo, salvo que su telefono sea de un solo cliente activo,
    /// y entonces actualiza a ese (tarjeta 846, <see cref="ExcelCustomerPhoneMatcher"/>). Con un valor, identifica un cliente existente del tenant y la fila lo
    /// actualiza en vez de crear uno — ver <c>ImportCustomersHandler</c>. La persona pega el CUC
    /// completo tal cual lo ve en la app; el handler lo resuelve contra
    /// <see cref="Modules.Customers.Domain.Customer.StableSuffixOf"/>, no contra el texto
    /// completo (el prefijo puede haber cambiado desde que se exporto ese CUC).
    /// </summary>
    public const string Cuc = "Cuc";

    public const string Name = "Nombre";

    /// <summary>
    /// Opcional (CLI-RS-01): solo la tienen los clientes que son empresas. Vacia, el cliente
    /// queda sin razon social — no se copia el nombre de contacto, porque eso afirmaria que cada
    /// cliente importado es una empresa.
    ///
    /// Sin tilde, igual que el resto de las cabeceras: el parser compara sin distinguir
    /// mayusculas pero si tildes, y una cabecera con tilde que alguien retipea a mano deja de
    /// encontrarse.
    /// </summary>
    public const string BusinessName = "Razon Social";

    public const string IdentificationType = "Tipo Identificacion";

    public const string IdentificationNumber = "Numero Identificacion";

    public const string Phone = "Telefono";

    public const string Email = "Email";

    public const string Address = "Direccion";

    public const string Department = "Departamento";

    public const string City = "Ciudad";

    // "Tamano", no "Clasificacion": mismo concepto (ClientClassification), pero la columna
    // visible en el Excel usa el nombre con el que el negocio lo conoce.
    public const string Classification = "Tamano";

    /// <summary>
    /// Spec impuestos por tipo §7.4 (D20): el <b>nombre</b> de la tasa de Retefuente del cliente, o vacia si no tiene. Reemplaza
    /// a «Con Retencion», que un archivo viejo todavia puede traer y se lee ignorandola.
    /// </summary>
    public const string Retefuente = "Retefuente";

    // Spec ReteICA por empresa §7.4 (A3): la columna «ReteICA» salió. La ReteICA es de la empresa facturadora y del municipio
    // de la operación, no del cliente; un archivo que todavía la traiga se lee ignorándola, como «Con Retencion». No se
    // reemplazó por «Municipios ReteICA»: un municipio se identifica por departamento y nombre (hay homónimos) y la lista se
    // edita en la ficha.

    /// <summary>
    /// Si el cliente tiene excedente de IVA: sus cotizaciones no pagan IVA, cualquiera sea la
    /// tasa de cada producto (<c>Quotation.CustomerVatSurplus</c>). "Si", "No" o vacia, que es "No".
    /// </summary>
    public const string VatSurplus = "Excedente Iva";

    /// <summary>
    /// Spec 2026-11-10 §4.8: el número de documento de la empresa del cliente. Opcional y **fuera de <see cref="Ordered"/>** a
    /// propósito: el importador rechaza el archivo entero si falta alguna cabecera de <see cref="Ordered"/>, y un Excel anterior a
    /// esta columna tiene que seguir siendo válido (se lee como «sin empresa»). Va siempre al final en lo que se escribe.
    /// </summary>
    public const string Company = "Empresa";

    /// <summary>Las columnas que el importador lee si la cabecera las trae y que la plantilla, las filas a corregir y la
    /// exportación escriben después de <see cref="Ordered"/>.</summary>
    /// <summary>
    /// Spec 2026-11-17: las etiquetas que la fila **suma** al cliente, separadas por <see cref="ExcelTagCell.Separator"/>. Opcional
    /// y fuera de <see cref="Ordered"/> como «Empresa»: un Excel anterior sigue siendo válido y se lee como «sin etiquetas». Nunca
    /// quita: la exportación escribe las actuales, y un archivo que las reemplazara borraría las que puso un asesor.
    /// </summary>
    public const string Tags = "Etiquetas";

    public static readonly IReadOnlyList<string> Optional = [Company, Tags];

    public static readonly IReadOnlyList<string> Ordered =
    [
        Cuc,
        Name,
        BusinessName,
        IdentificationType,
        IdentificationNumber,
        Phone,
        Email,
        Address,
        Department,
        City,
        Classification,
        Retefuente,
        VatSurplus
    ];

    /// <summary>
    /// Las columnas por tipo de retencion son opcionales en la cabecera de un archivo a importar: uno armado antes de que
    /// existieran no las trae y tiene que seguir entrando (en una actualizacion conserva las tasas del cliente). Son parte de
    /// <see cref="Ordered"/> (se escriben en su lugar); <see cref="Optional"/> son las que van después.
    /// </summary>
    public static readonly IReadOnlyList<string> WithholdingTypes = [Retefuente];
}

/// <summary>
/// Una fila del Excel de importacion, **sin ninguna validacion de negocio todavia**: cada celda
/// llega como el texto crudo que la persona tipeo (recortado y vacio-a-null, nada mas), y
/// <c>RowNumber</c> es el numero de fila real del Excel (arranca en 2: la fila 1 es la cabecera),
/// para que un error se pueda reportar con el mismo numero que la persona ve al abrir el archivo.
///
/// Decidir si una fila es valida —campos obligatorios, formato, si el departamento/ciudad/
/// clasificacion existen— es una regla de negocio y vive en Application
/// (<c>ExcelCustomerRowRules</c> y <c>ImportCustomersHandler</c>), no aca.
/// </summary>
public sealed record ExcelCustomerRow(
    int RowNumber,
    string? Cuc,
    string? Name,
    string? BusinessName,
    string? IdentificationType,
    string? IdentificationNumber,
    string? Phone,
    string? Email,
    string? Address,
    string? Department,
    string? City,
    string? Classification,
    string? Retefuente,
    string? VatSurplus,
    // Últimos y con valor por defecto: null cuando el archivo no trae la cabecera o la celda está vacía.
    string? CompanyIdentificationNumber = null,
    string? Tags = null);

/// <summary>
/// El resultado de parsear un Excel: si la cabecera trae las columnas esperadas y, si las
/// trae, las filas de datos ya leidas. Cuando <see cref="HasExpectedColumns"/> es falso,
/// <see cref="Rows"/> viene vacio — no tiene sentido leer datos de columnas que no se pudieron
/// ubicar, y el llamador trata eso como un archivo estructuralmente invalido, no como un reporte
/// por fila.
/// </summary>
/// <param name="WithholdingColumns">Las columnas por tipo de retención (<see cref="CustomerImportColumns.WithholdingTypes"/>) que
/// trae la cabecera; null = todas. Es por tipo y del archivo, no de la fila: una columna ausente no es lo mismo que una
/// celda vacía, y en una actualización conserva las tasas de ese tipo que el cliente ya tiene.</param>
/// <param name="ExceedsRowLimit">Tarjeta gXTzsqKn: el archivo se pasa del tope que se le pidió al importador: o trae más filas con datos que el tope, o la hoja
/// llega hasta una fila usada más allá de diez veces el tope (<c>SpreadsheetUploadGuard.SheetRowsPerDataRow</c>), p. ej. una celda suelta al final aunque las filas
/// de en medio estén en blanco. El importador deja de leer ahí y <see cref="Rows"/> viene vacío; el handler lo rechaza con 422 <c>customers.import.too_many_rows</c>
/// antes de validar ninguna fila.</param>
public sealed record ExcelCustomerImportFile(
    bool HasExpectedColumns,
    IReadOnlyList<ExcelCustomerRow> Rows,
    IReadOnlyCollection<string>? WithholdingColumns = null,
    bool ExceedsRowLimit = false);

/// <summary>
/// Lee un Excel de clientes y devuelve sus filas en crudo. Puerto en Application, adaptador en
/// Infrastructure (<c>ClosedXmlCustomerImporter</c>) — el mecanismo de lectura (que libreria, que
/// formato de archivo) es un detalle de infraestructura, igual que <c>ICucGenerator</c> separa la
/// concurrencia del contador de las reglas que lo usan.
///
/// Solo hace parseo **estructural**: ¿tiene las columnas esperadas la cabecera? ¿esta vacio el
/// archivo? Ninguna regla de negocio (formato de email, si la ciudad existe, duplicados) vive aca.
/// </summary>
public interface IExcelCustomerImporter
{
    /// <param name="maxRows">Las filas con datos que se leen como máximo: al pasarse, el importador deja de leer la hoja y marca
    /// <see cref="ExcelCustomerImportFile.ExceedsRowLimit"/>. Las filas en blanco no cuentan, salvo que la hoja llegue hasta una fila usada más allá de diez veces el tope (una celda suelta al final).</param>
    ExcelCustomerImportFile Parse(Stream content, int maxRows, CancellationToken cancellationToken);
}
