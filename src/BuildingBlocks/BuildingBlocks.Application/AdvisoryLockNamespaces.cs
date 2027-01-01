namespace BuildingBlocks.Application;

/// <summary>
/// El catálogo de los namespaces de los candados de Postgres de dos claves, <c>pg_(try_)advisory_xact_lock(Namespace, hashtext(...))</c>.
/// La forma de dos claves comparte un solo espacio de primeras claves entre todos los módulos: dos candados con el mismo namespace hacen
/// fila por nada cuando coincide el hash de 32 bits de su segunda clave. Por eso los valores viven juntos y
/// <c>AdvisoryLockNamespaceTests</c> falla si uno se repite o si un módulo declara uno numérico fuera de esta clase.
/// <para>La forma de una clave (<c>bigint</c>, <c>hashtextextended(..., 0)</c>) es otro espacio de claves de Postgres y no entra aquí.</para>
/// <para>Una constante de módulo (<c>TenantChangeLock.Namespace</c>, <c>CopilotAskLock.Namespace</c>...) es un alias de la de esta clase:
/// su valor no cambia, porque los procesos en curso ya toman ese número. La única excepción es <c>CompanyDefaultTaxRates</c>
/// (20261117 → 20261133, porque chocaba con <c>CopilotAskLock</c>): mientras dura un despliegue, un pod viejo y uno nuevo no se excluyen al
/// sembrar el IVA de un mismo tenant, y lo peor es un 23505 del índice único de <c>tax_rates</c>.</para>
/// </summary>
public static class AdvisoryLockNamespaces
{
    /// <summary>Cambio de tenant (Tenancy): segunda clave <c>hashtext(TenantChangeLock.KeyFor(tenantId))</c>.</summary>
    public const int TenantChange = 20261008;

    /// <summary>Conversación de los bots, compartido a propósito por Automations y Ai (<c>ConversationBotLock</c>): segunda clave
    /// <c>hashtext(conversation_id::text)</c>.</summary>
    public const int ConversationBot = 20261022;

    /// <summary>Refresco y reemplazo del token de Shopify de una conexión o instalación (Integrations): segunda clave <c>hashtext(id)</c>.</summary>
    public const int ShopifyToken = 20261112;

    /// <summary>Candado de arranque de migraciones y semilla (Bootstrapper, <c>StartupLock</c>): segunda clave la constante <c>StartupLock.Key</c>.</summary>
    public const int Startup = 20261113;

    /// <summary>Refresco del token de Instagram de una conexión (Integrations): segunda clave <c>hashtext(id)</c>.</summary>
    public const int InstagramToken = 20261114;

    /// <summary>Sincronización de <c>messaging.connection_bots</c> por tenant (Bootstrapper, <c>ConnectionSlotsLock</c>): segunda clave
    /// <c>hashtext(tenant_id::text)</c>.</summary>
    public const int ConnectionSlots = 20261115;

    /// <summary>Preguntas del copiloto de un miembro (Ai, <c>CopilotAskLock</c>): segunda clave <c>hashtext(tenantId:userId)</c>.</summary>
    public const int CopilotAsk = 20261117;

    /// <summary>Producto de Shopify importado o recibido por webhook (Shopify, <c>ShopifyProductLock</c>): segunda clave
    /// <c>hashtext(connectionId:shopifyProductId)</c>.</summary>
    public const int ShopifyProduct = 20261118;

    /// <summary>Factura electrónica de un pedido (el candado del pedido al emitir, sellar o anular): segunda clave
    /// <c>hashtext(orderId)</c>. Conserva el valor de cuando la facturación vivía en Siigo: dos versiones del backend no pueden tomar
    /// candados distintos para el mismo pedido.</summary>
    public const int OrderInvoice = 20261119;

    /// <summary>Guía de un pedido en Coordinadora (Coordinadora, <c>CoordinadoraShipmentLock</c>): segunda clave <c>hashtext(orderId)</c>.</summary>
    public const int CoordinadoraShipment = 20261121;

    /// <summary>Emisión de desafíos de correo (Identity, <c>EmailChallengeIssuanceLock</c>): segunda clave <c>hashtext(email_hash)</c>. No es una
    /// fecha a propósito: una rama en paralelo podría tomar la siguiente fecha.</summary>
    public const int EmailChallengeIssuance = 20261131;

    /// <summary>Alta del sistema de una empresa (Companies, <c>CompanyProvisioningLock</c>). No es una fecha, como el de los desafíos de correo.</summary>
    public const int CompanyProvisioning = 20261132;

    /// <summary>Siembra del IVA por defecto de una empresa (Bootstrapper, <c>CompanyDefaultTaxRates</c>): segunda clave <c>hashtext(tenantId)</c>.
    /// Antes compartía el valor del copiloto (<see cref="CopilotAsk"/>); sigue la serie que no es fecha de los dos anteriores.</summary>
    public const int CompanyDefaultTaxRates = 20261133;

    /// <summary>Alta de una solicitud de vacaciones compensadas (Payroll, <c>PayrollUnitOfWork</c>): segunda clave
    /// <c>hashtext(tenantId:companyId:employeeId)</c>. Serializa las altas de un empleado en una compañía para que el tope de la mitad
    /// no se pase leyendo el saldo a la vez. Sigue la serie que no es fecha.</summary>
    public const int PayrollCompensationRequest = 20261134;

    /// <summary>Alta del sistema de la lista de precios base (Catalog, <c>PriceListProvisioningLock</c>): segunda clave
    /// <c>hashtext(tenantId)</c>. Sigue la serie que no es fecha.</summary>
    public const int PriceListProvisioning = 20261135;

    /// <summary>Variante propia de un producto del proveedor (Purchases, <c>SupplierProductVariantLock</c>): segunda clave
    /// <c>hashtext(tenantId:variantId)</c>. Serializa quién queda como proveedor preferido de la variante (tarjeta 615): sin él, dos
    /// primeros vínculos a la vez se creen los dos el primero. Lo toman el primer vínculo, cambiar el preferido, quitar un vínculo,
    /// guardar el costo confirmado, resolver una revisión y eliminar un proveedor (tarjeta 690), siempre antes que las filas de los
    /// vínculos y que el candado del proveedor. Sigue la serie que no es fecha.</summary>
    public const int SupplierProductVariant = 20261136;

    /// <summary>Borrador de una orden de compra de una persona para un proveedor (Purchases, <c>PurchaseOrderDraftLock</c>): segunda clave
    /// <c>hashtext(tenantId:memberId:supplierId)</c>. Serializa «buscar el borrador más reciente o crear uno» de <c>draft-lines</c> (tarjeta
    /// 617): sin borrador no hay fila que bloquear, y dos llamadas a la vez crearían dos. Sigue la serie que no es fecha.</summary>
    public const int PurchaseOrderDraft = 20261137;

    /// <summary>Un pedido en el embudo (Pipeline, <c>OrderDeletionGate</c>): segunda clave <c>hashtext(orderId)</c>. Serializa los eventos
    /// <c>created</c>, <c>converted</c> y <c>deleted</c> del mismo pedido (tarjeta 719). Sigue la serie que no es fecha.</summary>
    public const int PipelineOrder = 20261138;

    /// <summary>Árbol de cargos de un tenant (Hr, <c>PositionTreeLock</c>): segunda clave <c>hashtext(tenantId)</c>. Serializa los cambios
    /// de jefe para que dos a la vez no cierren un ciclo (tarjeta 963). Sigue la serie que no es fecha.</summary>
    public const int HrPositionTree = 20261139;

    /// <summary>Borradores de comanda con IA de un miembro (Pos, <c>RoundDraftMemberLock</c>): segunda clave
    /// <c>hashtext(tenantId:memberId)</c>. Serializa contar sus intentos y anotar el nuevo (spec 980). Sigue la serie que no es
    /// fecha.</summary>
    public const int RestaurantRoundDraft = 20261140;

    /// <summary>Aviso de platos listos de un mesero en una cuenta (Notifications, <c>RestaurantPushConsumer</c>): segunda clave
    /// <c>hashtext(tenantId:waiterId:checkId)</c>. Serializa mirar si ya hay uno en espera y crear el nuevo: sin él, dos platos en dos
    /// réplicas dan dos avisos inmediatos (spec 982). Sigue la serie que no es fecha.</summary>
    public const int RestaurantReadyPush = 20261141;

    /// <summary>Bodegas (Wms, <c>WmsUnitOfWork</c>): la numeración de ajustes la comparte con su propio candado bloqueante.</summary>
    public const int Wms = 7401;
}
