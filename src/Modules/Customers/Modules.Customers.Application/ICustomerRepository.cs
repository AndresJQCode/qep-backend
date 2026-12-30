using Modules.Customers.Domain;

namespace Modules.Customers.Application;

// Todo metodo recibe tenantId primero: el filtro de tenant es parte de la consulta, nunca un
// argumento opcional que el llamador se pueda olvidar.
public interface ICustomerRepository
{
    /// <summary>
    /// Una pagina del listado y el total que la acompana. El total viaja aparte porque la UI
    /// pagina: sin el no puede dibujar cuantas paginas hay, y contarlo en el cliente exigiria
    /// traerse todo — que es lo contrario de paginar.
    ///
    /// <c>Name</c>/<c>IdentificationNumber</c>/<c>Cuc</c> son tres filtros independientes
    /// (CLI-FILTROS-01): cada uno filtra su propia columna con ILIKE, y se combinan con AND
    /// cuando el llamador manda mas de uno. <c>Search</c> es el criterio OR original —sobre los
    /// mismos tres campos y el telefono— que el combobox de clientes de <c>quotes</c> todavia
    /// necesita. El telefono se compara solo por los digitos del termino contra <c>PhoneE164</c>,
    /// y solo desde seis digitos: un fragmento mas corto aparece en casi cualquier numero.
    ///
    /// <c>Phone</c> es una cuarta caja al nivel de las otras tres (AND): compara solo los digitos del
    /// valor contra <c>PhoneE164</c>, sin el minimo de seis, porque quien llena el campo Telefono ya
    /// dijo que busca un telefono. Sin ningun digito no filtra.
    ///
    /// <c>IncludeContacts</c> en <c>false</c> deja fuera a los clientes que son contacto de una empresa (spec 2026-11-10 §5); se
    /// decide a partir de <c>contacts</c> y de si hubo una búsqueda. Además, <c>Search</c> y <c>Name</c> también comparan la razón
    /// social, y la relevancia la suma.
    ///
    /// <c>CityIds</c> filtra por ciudad exacta (no ILIKE: son ids). <c>null</c> es "sin filtro";
    /// una coleccion vacia es "no matchear ninguna fila" — pasa cuando el filtro de Departamento
    /// ya resolvio que ningun id de ciudad aplica. El filtro de Departamento en si no llega hasta
    /// aca: <c>Customer</c> no guarda departamento, asi que ya viene traducido a ids de ciudad.
    ///
    /// <c>TagIds</c> deja a los clientes con al menos una de esas etiquetas; <c>null</c> es "sin filtro".
    /// </summary>
    Task<(IReadOnlyList<Customer> Items, int Total)> SearchAsync(
        Guid tenantId,
        CustomerListCriteria criteria,
        int page,
        int pageSize,
        CancellationToken cancellationToken);

    /// <summary>
    /// Desviación B1 del plan POS: los que la caja puede elegir — activos y con documento, o completos (spec 2026-11-09:
    /// un tenant puede no exigir el documento) — filtrados en la consulta y no después, porque los incompletos de WhatsApp
    /// sin documento son los más nuevos y llenarían la página.
    /// Con <paramref name="includeIncompleteWithoutDocument"/> también los activos incompletos sin documento: el tenant no
    /// exige el documento al facturar, así que la caja les puede vender y tiene que poder volver a encontrarlos.
    /// Un solo término contra nombre, documento, CUC y teléfono (mismo criterio que <c>search</c> de <see cref="SearchAsync"/>), con el orden de <see cref="SearchAsync"/>; sin término, el más nuevo primero.
    /// </summary>
    Task<IReadOnlyList<Customer>> SearchSelectableAsync(
        Guid tenantId, string? search, int take, bool includeIncompleteWithoutDocument, CancellationToken cancellationToken);

    /// <summary>
    /// Un lote del padron para exportar, con los mismos filtros que <see cref="SearchAsync"/> pero
    /// sin su tope de pagina: aquel existe para acotar una respuesta HTTP, y este camino escribe un
    /// archivo. El llamador recorre con <c>skip</c>/<c>take</c> hasta recibir menos de los que
    /// pidio, y es quien pone el limite de cuantas filas acepta exportar.
    ///
    /// El orden es estable —por CUC, que es unico dentro del tenant— y no por relevancia: recorrer
    /// en lotes un orden que no desempata puede saltear o repetir filas entre consultas.
    /// </summary>
    Task<IReadOnlyList<Customer>> ListForExportAsync(
        Guid tenantId,
        CustomerListCriteria criteria,
        int skip,
        int take,
        CancellationToken cancellationToken);

    Task<Customer?> FindAsync(
        Guid tenantId,
        CustomerId customerId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Si algun cliente del tenant referencia esta clasificacion. La usan
    /// <c>DeleteClientClassificationHandler</c>, <c>UpdateClientClassificationHandler</c> y
    /// <c>DeactivateClientClassificationHandler</c> para responder un 422 legible antes de mutar —
    /// mismo patron que <c>IProductRepository.AnyWithTaxRateAsync</c> en Catalog. Editar o
    /// inactivar una clasificacion en uso queda tan bloqueado como borrarla: el prefijo del CUC de
    /// un cliente se congela al asignarse (ver <c>Customer.Update</c>), asi que una clasificacion
    /// en uso que cambiara de prefijo, o que un cliente ya no pudiera reasignar por estar inactiva,
    /// dejaria esa asignacion en un estado que nadie pidio.
    /// </summary>
    Task<bool> AnyWithClassificationAsync(
        Guid tenantId,
        ClientClassificationId classificationId,
        CancellationToken cancellationToken);

    /// <summary>
    /// ¿Algún cliente del tenant tiene asignada esta tasa de retención, en su ficha o en un perfil de facturación? Catalog
    /// la usa (por el puerto <c>ITaxRateCustomerUsage</c>) para no desactivar ni borrar una tasa «en uso»: sin FK entre
    /// esquemas, es la única barrera. No cuenta a los fusionados: ya no se editan ni se cotizan, y la fusión no les quita
    /// sus tasas.
    /// </summary>
    Task<bool> AnyWithTaxRateAsync(
        Guid tenantId,
        Guid taxRateId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Cuales de estas identificaciones ya existen en el tenant, en una sola consulta, junto con
    /// el <see cref="CustomerId"/> que ya la usa. La usa la importacion masiva (Fase 5) para el
    /// chequeo de duplicados **contra la base** de todas las filas que pasaron la validacion de
    /// campo y la deduplicacion dentro del archivo: una consulta batch en vez de una por fila,
    /// para que una carga de mil clientes no haga mil round-trips. El dueno viaja para que una
    /// fila de actualizacion (Fase 8) que conserva su propia identificacion no se marque como
    /// "tomada por otro" — el llamador compara ese dueno contra el cliente que esa fila esta
    /// actualizando.
    /// </summary>
    Task<IReadOnlyDictionary<(IdentificationType Type, string Number), CustomerId>>
        FindExistingIdentificationsAsync(
            Guid tenantId,
            IReadOnlyCollection<(IdentificationType Type, string Number)> identifications,
            CancellationToken cancellationToken);

    /// <summary>
    /// Resuelve cada uno de estos sufijos estables de CUC (<see cref="Customer.StableSuffixOf"/>)
    /// contra el cliente del tenant que lo tiene, en una sola consulta batch — la usa la
    /// importacion masiva (Fase 8) para decidir, por fila, si la columna Cuc del Excel identifica
    /// un cliente existente. Un sufijo sin match simplemente no aparece en el resultado.
    /// </summary>
    Task<IReadOnlyDictionary<string, CustomerId>> FindIdsByCucSuffixAsync(
        Guid tenantId,
        IReadOnlyCollection<string> suffixes,
        CancellationToken cancellationToken);

    /// <summary>
    /// Spec 2026-11-10 §4.8: los clientes sin fusionar del tenant que tienen alguno de estos números de documento, **sin
    /// importar el tipo**, en una sola consulta batch. La usa la columna «Empresa» de la importación, que trae sólo el número:
    /// como el índice único es por tipo y número, uno puede tener dos dueños (de distinto tipo) y entonces es ambiguo. El
    /// número se compara tal cual está guardado (recortado, como lo deja <c>CustomerIdentification</c>). Sólo ids: no carga
    /// entidades. Un número sin dueño no aparece.
    /// </summary>
    Task<IReadOnlyDictionary<string, IReadOnlyList<CustomerId>>> FindIdsByIdentificationNumberAsync(
        Guid tenantId,
        IReadOnlyCollection<string> numbers,
        CancellationToken cancellationToken);

    /// <summary>
    /// Ids de cliente cuyo <c>IdentificationNumber</c> contiene <paramref name="term"/> (ILIKE,
    /// sin distinguir mayusculas), en una sola consulta sin paginar — la usa el filtro de
    /// cotizaciones por NIT (<c>Modules.Quotations</c>, via <c>IQuotationCustomerLookup</c>) para
    /// resolver texto libre a ids antes de filtrar <c>Quotation.ClientId</c>, que no guarda el
    /// NIT. Mismo criterio "batch, no una fila a la vez" que
    /// <see cref="FindExistingIdentificationsAsync"/>. Un fusionado que coincide trae también al que
    /// quedó, que tiene ahora sus cotizaciones (spec 2026-10-24 §3.3, desvío F7).
    /// </summary>
    Task<IReadOnlySet<Guid>> SearchIdsByIdentificationNumberAsync(
        Guid tenantId,
        string term,
        CancellationToken cancellationToken);

    /// <summary>
    /// Ids de los clientes cuyo CUC contiene <paramref name="term"/> (coincidencia parcial, sin
    /// distinguir mayusculas), en una sola consulta sin paginar — gemela de
    /// <see cref="SearchIdsByIdentificationNumberAsync"/>, la usa el filtro del listado de pedidos
    /// (<c>Modules.Quotations</c>, via <c>IQuotationCustomerLookup</c>): ni el pedido ni la
    /// cotizacion guardan el CUC. El CUC de un fusionado trae también al que quedó (spec
    /// 2026-10-24 §3.3).
    /// </summary>
    Task<IReadOnlySet<Guid>> SearchIdsByCucAsync(
        Guid tenantId,
        string term,
        CancellationToken cancellationToken);

    /// <summary>
    /// Ids de los clientes del tenant cuyo nombre o razón social contiene <paramref name="term"/>, sin distinguir mayúsculas ni
    /// tildes y con <c>%</c>, <c>_</c> y <c>\</c> literales (spec 934), para el filtro del listado de pedidos. Entran los inactivos
    /// e incompletos. Sin tope. Vacío si el término queda en blanco. No suma el cliente que quedó de una fusión.
    /// </summary>
    Task<IReadOnlySet<Guid>> SearchIdsByNameOrBusinessNameAsync(
        Guid tenantId,
        string term,
        CancellationToken cancellationToken);

    /// <summary>
    /// El nombre de cada uno de estos clientes, en una sola consulta batch — la usa el listado de
    /// cotizaciones (<c>Modules.Quotations</c>, via <c>IQuotationCustomerLookup.FindNamesAsync</c>)
    /// para que cada fila lleve el nombre del cliente sin pedir un cliente por fila. Un id que no
    /// existe en el tenant simplemente no aparece en el resultado. Mismo criterio "batch, no una
    /// fila a la vez" que <see cref="FindIdsByCucSuffixAsync"/>.
    /// </summary>
    Task<IReadOnlyDictionary<CustomerId, string>> FindNamesByIdsAsync(
        Guid tenantId,
        IReadOnlyCollection<CustomerId> customerIds,
        CancellationToken cancellationToken);

    /// <summary>
    /// La ficha completa (con su libreta de direcciones) de cada uno de estos clientes, en una
    /// sola consulta batch — mismo criterio que <see cref="FindNamesByIdsAsync"/> pero trayendo el
    /// agregado entero, para cuando quien llama necesita más que el nombre (el Excel de pedidos
    /// vía <c>IQuotationCustomerLookup.FindManyAsync</c>). Sin tracking: es lectura de reporte, no
    /// una mutación. Un id que no existe en el tenant simplemente no aparece en el resultado.
    /// </summary>
    Task<IReadOnlyDictionary<CustomerId, Customer>> FindManyAsync(
        Guid tenantId,
        IReadOnlyCollection<CustomerId> customerIds,
        CancellationToken cancellationToken);

    /// <summary>Spec 2026-10-10 §8.2: el cliente con ese BSUID. Sin tracking: el BSUID se escribe con los
    /// <c>UPDATE</c> condicionales de abajo, y una instancia rastreada quedaría vieja después de ellos.</summary>
    Task<Customer?> FindByWhatsAppUserIdAsync(Guid tenantId, string whatsAppUserId, CancellationToken cancellationToken);

    /// <summary>Spec 2026-10-14 decisión 10: el cliente con ese IGSID. Sin tracking, como el de WhatsApp.</summary>
    Task<Customer?> FindByInstagramUserIdAsync(Guid tenantId, string instagramUserId, CancellationToken cancellationToken);

    /// <summary>§8.2 con la regla de D-M7: el más viejo con ese <c>phone_e164</c>, luego el id menor. Sin tracking,
    /// por lo mismo. Los no fusionados van primero (spec 2026-10-24 §3.3): un fusionado sólo vuelve si es el único con el
    /// número, y quien llama lo resuelve por <see cref="Customer.MergedIntoId"/>.</summary>
    Task<Customer?> FindOldestByPhoneE164Async(Guid tenantId, string phoneE164, CancellationToken cancellationToken);

    /// <summary>
    /// Tarjeta 846: todos los clientes activos y sin fusionar de cada teléfono E.164, con su documento, en una sola consulta
    /// batch. Un número sin coincidencia no aparece. La usa la importación, que necesita saber si el teléfono es de uno o de
    /// varios. Sin tracking y sin cargar entidades.
    /// </summary>
    Task<IReadOnlyDictionary<string, IReadOnlyList<CustomerPhoneOwner>>> FindActiveOwnersByPhoneE164Async(
        Guid tenantId, IReadOnlyCollection<string> phonesE164, CancellationToken cancellationToken);

    /// <summary>
    /// Tienda pública, «Tomar»: <b>todos</b> los clientes activos y sin fusionar con ese <c>phone_e164</c> (el teléfono no es único),
    /// del más viejo al más nuevo y luego por id, hasta <paramref name="take"/>. Sin tracking. A diferencia de
    /// <see cref="FindOldestByPhoneE164Async"/> no devuelve fusionados ni inactivos: la bandeja sugiere a quien se puede tomar.
    /// </summary>
    Task<IReadOnlyList<Customer>> ListByPhoneE164Async(Guid tenantId, string phoneE164, int take, CancellationToken cancellationToken);

    /// <summary>
    /// Tienda pública, la bandeja: de estos teléfonos E.164, cuáles tiene algún cliente activo y sin fusionar. Una consulta para una
    /// página entera de solicitudes. Sin tracking.
    /// </summary>
    Task<IReadOnlySet<string>> FindExistingPhonesE164Async(
        Guid tenantId, IReadOnlyCollection<string> phonesE164, CancellationToken cancellationToken);

    /// <summary>Spec 2026-10-29, hallazgo F2: el más viejo con ese <c>phone</c> exacto y sin <c>phone_e164</c>, con el mismo orden que
    /// <see cref="FindOldestByPhoneE164Async"/>. Es la llave de un teléfono que la librería rechazó, que se guarda sin normalizar. Sin
    /// tracking.</summary>
    Task<Customer?> FindOldestByUnnormalizedPhoneAsync(Guid tenantId, string phone, CancellationToken cancellationToken);

    /// <summary>
    /// D-A6 atómico: <c>UPDATE … SET whatsapp_user_id = @id WHERE … AND whatsapp_user_id IS NULL</c>. <c>true</c> si
    /// lo puso; <c>false</c> si ya tenía uno (dos vinculaciones concurrentes: gana la primera, no la última). No
    /// sube la versión (P4). Lanza <see cref="WhatsAppUserIdTakenException"/> si el BSUID ya es de otro cliente.
    /// </summary>
    Task<bool> TryAttachWhatsAppUserIdAsync(Guid tenantId, CustomerId customerId, string whatsAppUserId, CancellationToken cancellationToken);

    /// <summary>
    /// §8.3 atómico: <c>UPDATE … WHERE whatsapp_user_id = @previous</c>. <c>false</c> si nadie lo tenía. Lanza
    /// <see cref="WhatsAppUserIdTakenException"/> si <paramref name="current"/> ya es de otro cliente.
    /// </summary>
    Task<bool> TryReplaceWhatsAppUserIdAsync(Guid tenantId, string previous, string current, CancellationToken cancellationToken);

    Task<IReadOnlyList<CustomerWhatsAppRef>> FindWhatsAppRefsAsync(Guid tenantId, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken);

    Task<IReadOnlyList<Guid>> FindIdsByNameAsync(Guid tenantId, string term, int cap, CancellationToken cancellationToken);

    /// <summary>
    /// Spec de Shopify 2026-10-15 §6.2.1 paso 2 (H8): el cliente del tenant con ese correo, sin distinguir mayúsculas
    /// (<c>lower(email) = lower(@email)</c>, sobre <c>IX_customers_tenant_email</c>). El correo no es único: si hay
    /// varios, el más viejo y luego el id menor, la misma regla que el teléfono (D-M7), con los fusionados al final (spec
    /// 2026-10-24 §3.3): quien llama resuelve uno por <see cref="Customer.MergedIntoId"/>.
    /// </summary>
    Task<CustomerId?> FindIdByEmailAsync(Guid tenantId, string email, CancellationToken cancellationToken);

    /// <summary>
    /// Spec 2026-11-10 §3.3: toma <c>SELECT id … ORDER BY id FOR UPDATE</c> sobre los clientes dados, en orden de id, para que dos
    /// vinculaciones concurrentes (A→B y B→A) se serialicen en vez de violar «un solo nivel». Sólo ids: no carga entidades.
    /// Dura lo que la transacción de la unidad de trabajo.
    /// </summary>
    Task LockForCompanyLinkAsync(Guid tenantId, IReadOnlyCollection<Guid> customerIds, CancellationToken cancellationToken);

    /// <summary>
    /// Como <see cref="LockForCompanyLinkAsync"/> pero en la misma sentencia, ordenada por id, también bloquea los contactos sin
    /// fusionar de <paramref name="companyIds"/> (los que la fusión va a mover). Así el conjunto que la fusión adquiere es un
    /// superconjunto ordenado del que adquiere el vínculo y el <c>UPDATE</c> posterior no toma bloqueos nuevos fuera de orden.
    /// Una ventana queda abierta: un contacto vinculado a un cliente fusionado mientras esta sentencia esperaba no está en el conjunto
    /// y lo bloquea después el repoint; ese ciclo residual se manifiesta como 412, no como 500.
    /// </summary>
    Task LockForMergeAsync(
        Guid tenantId, IReadOnlyCollection<Guid> customerIds, IReadOnlyCollection<Guid> companyIds, CancellationToken cancellationToken);

    void Add(Customer customer);
}

/// <summary>Tarjeta 846: un cliente activo y sin fusionar que tiene un teléfono, con lo que la importación necesita para saber si
/// la fila es suya. Sin documento, los dos van en null.</summary>
public sealed record CustomerPhoneOwner(CustomerId Id, IdentificationType? IdentificationType, string? IdentificationNumber);
