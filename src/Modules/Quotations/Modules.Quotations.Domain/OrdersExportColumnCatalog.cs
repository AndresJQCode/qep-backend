namespace Modules.Quotations.Domain;

/// <summary>Una columna del catálogo del Excel de pedidos: la llave estable con la que el tenant la
/// homologa, el encabezado por defecto —el de hoy, sin cambios—, el ancho de la hoja y si sale
/// visible cuando el tenant no dijo nada de ella. <c>DefaultVisible</c> es <c>true</c> salvo en
/// una columna que no debe aparecer sola en los Excel que ya existen (ajuste 2026-10-02).</summary>
public sealed record OrdersExportCatalogColumn(string Key, string DefaultHeader, double Width, bool DefaultVisible = true);

/// <summary>
/// Las columnas que el Excel de pedidos sabe producir, en su orden (spec 2026-09-24, homologación
/// de columnas). Vive en Domain porque <see cref="OrdersExportLayout.Effective(OrdersExportLayout?)"/>
/// lo necesita y Domain no referencia Application. La posición en <see cref="Columns"/> es el orden
/// del catálogo: el mismo que tenía <c>OrdersExportProcessor.Columns</c> antes de la homologación,
/// así que sin layout guardado el archivo es idéntico al de siempre.
///
/// Sólo el backend agrega o quita llaves, al sumar una columna. Una llave es un identificador y
/// no un texto: se compara ordinal y nunca se traduce ni se recorta. En el catálogo cada llave
/// está una vez; en el layout de un tenant puede repetirse bajo otros encabezados (ajuste
/// 2026-09-25).
/// </summary>
public static class OrdersExportColumnCatalog
{
    /// <summary>Cuántas fechas de pago tienen columna propia (ajuste 2026-09-20), y con ellas
    /// cuántos pares «V. Comprobante N» / «URL Comprobante N» y cuántas «Forma de pago N» (ajuste
    /// 2026-10-03).</summary>
    public const int PaymentDateColumns = 5;

    public static readonly IReadOnlyList<OrdersExportCatalogColumn> Columns =
    [
        new("company", "EMPRESA", 30),
        new("product_code", "Cod. Producto", 18),
        new("quantity", "Cantidad", 12),
        new("unit_price", "Valor Unit", 16),
        new("tax", "IVA", 14),
        new("discount", "Descuento", 14),
        new("line_note", "Nota Detalle", 30),
        .. Enumerable.Range(1, PaymentDateColumns)
            .Select(number => new OrdersExportCatalogColumn($"payment_date_{number}", $"Fecha Pago {number}", 18)),
        new("city", "Ciudad", 20),
        new("document", "Documento", 16),
        new("order_number", "Pedido", 18),
        new("address", "Direccion", 40),
        // Observaciones: `Order.Notes`. Al convertir, el pedido hereda las notas de la cotización (spec
        // 2026-10-15 §6.4), así que un pedido convertido exporta lo mismo que antes; si alguien edita las
        // notas del pedido después, sale lo editado.
        new("notes", "Observaciones", 40),
        new("phone", "Telefono", 16),
        new("email", "Email", 30),
        new("advisor_code", "Cod. Asesor", 14),
        new("bank", "Banco", 24),
        new("account", "Cuenta", 20),
        .. Enumerable.Range(1, PaymentDateColumns).SelectMany(number => new OrdersExportCatalogColumn[]
        {
            new($"proof_amount_{number}", $"V. Comprobante {number}", 18),
            new($"proof_url_{number}", $"URL Comprobante {number}", 60),
        }),
        new("unit_price_without_tax", "Valor Unit sin IVA", 18),
        // Ajuste 2026-09-25, las dos que pide la hoja de importación del ERP (MIGRACION 1): el día
        // en que nació el pedido y el cliente. Al final, como toda columna nueva, para no mover lo
        // que el ERP ya importa sin layout guardado. «Cliente» y «Documento de identidad» (ajuste
        // 2026-09-26) se mudaron el 2026-10-28 al grupo customer_*, al final del catálogo.
        new("order_date", "Fecha Pedido", 14),
        // Ajuste 2026-09-26: el banco y el número de cuenta en una sola celda, que es lo que el ERP
        // del tenant importa como forma de pago, y la suma de todos los comprobantes del pedido, que
        // importa como valor consignado. No reemplazan a "bank", "account" ni "proof_amount_N":
        // otros ERP pueden estar leyéndolos por separado.
        new("bank_account", "Banco y cuenta", 36),
        new("proof_amount_total", "Total consignado", 18),
        // Ajuste 2026-09-26: la tasa de IVA de la línea como fracción (19 % → 0,19), que es lo que
        // el ERP del tenant importa en "IVA". Por línea y no fija: hay productos con otra tarifa. No
        // reemplaza a "tax", que es el monto y otro tenant puede estar leyéndolo.
        new("tax_rate", "Tasa IVA", 12),
        // Ajuste 2026-09-26: el NIT de la empresa por la que se factura —la misma que nombra
        // "company"—, que el ERP del tenant importa en "Nit". Antes era una fija con el NIT escrito a
        // mano, que dejaba de ser cierto en cuanto la cotización se facturaba por otra empresa.
        new("company_tax_id", "NIT Empresa", 18),
        // Ajuste 2026-10-02: la ciudad como la escribe Coordinadora ("ABEJORRAL (ANT)"), que el
        // tenant importa en su ERP para generar la guía de envío. No reemplaza a "city", que es el
        // nombre del DANE y otro tenant puede estar leyéndolo. Oculta por defecto porque el owner
        // pidió que no apareciera en los Excel que ya existen hasta que un tenant la prenda.
        new("coordinadora_city", "Ciudad Coordinadora", 30, DefaultVisible: false),
        // Ajuste 2026-10-03: el banco con la cuenta, una por comprobante. "bank_account" es del
        // pedido, así que repetida bajo "Forma de pago 1" y "Forma de pago 2" llenaba las dos aunque
        // el pedido tuviera un solo comprobante; "payment_method_N" sólo se llena si existe el
        // comprobante N. No reemplaza a "bank_account": otros ERP pueden estar leyéndolo. Ocultas
        // por defecto para que ningún Excel que ya existe cambie, y al final por lo mismo.
        .. Enumerable.Range(1, PaymentDateColumns)
            .Select(number => new OrdersExportCatalogColumn(
                $"payment_method_{number}", $"Forma de pago {number}", 36, DefaultVisible: false)),
        // Spec 2026-10-05 (recoger en tienda): la transportadora del pedido, "Recoger en tienda" si
        // el cliente pasa a recogerlo y "Coordinadora" si no. Antes era una fija de la hoja del
        // tenant, que no podía variar por fila. Oculta por defecto y al final, mismo criterio que
        // "coordinadora_city": un layout ya guardado la recibe sin columna sorpresa.
        new("carrier", "Transportadora", 20, DefaultVisible: false),
        // Ajuste 2026-10-05: lo facturado del pedido (Quotation.Total: Subtotal + IVA, con el
        // descuento de cada línea ya adentro; no NetTotal, que resta la retención), repetido en cada
        // línea. Iría junto a "Total consignado", pero meterla ahí correría "Tasa IVA" y "NIT
        // Empresa" en el archivo sin layout guardado: al final, como toda columna nueva. Visible por
        // decisión del owner (2026-10-05), a diferencia de las anteriores: Effective la agrega al
        // final de todo layout guardado —también el de la hoja "MIGRACION 1" del ERP—, y esa
        // columna de más en los Excel que ya existen está aceptada.
        new("order_total", "Total facturado", 18),
        // Ajuste 2026-10-06: la retención en la fuente del pedido (Quotation.RetentionAmount),
        // repetida en cada línea, justo detrás de "Total facturado". Con las dos el ERP cuadra lo
        // facturado contra lo que de verdad se cobra (NetTotal = Total − RetentionAmount): la
        // retención no rebaja la factura, pero el cliente no la paga en efectivo. Sin retención sale
        // 0, no vacía: el dominio la deja en 0 y ese 0 dice la verdad. Visible por defecto, mismo
        // criterio que "order_total": Effective la agrega al final de todo layout guardado.
        new("retention_amount", "Retencion", 16),
        // Spec 2026-10-17 flete §7 (D-F10): el flete del pedido, al final como toda columna nueva.
        // "Valor Flete" es visible; el desglose, el modo de pago del flete y la contraentrega salen
        // ocultos para que ningún Excel que ya existe cambie más de una columna.
        new("freight_amount", "Valor Flete", 16),
        new("freight_without_tax", "Flete sin IVA", 16, DefaultVisible: false),
        new("freight_tax", "IVA Flete", 16, DefaultVisible: false),
        new("freight_charge_mode", "Pago Flete", 16, DefaultVisible: false),
        new("cash_on_delivery", "Contraentrega", 16, DefaultVisible: false),
        // Spec 2026-10-20 variantes §7: el nombre visible de la variante que vendió la línea («Camiseta – M»;
        // en un producto sin opciones, el nombre del producto). Sale de la foto de la línea, no del catálogo
        // de hoy. «Cod. Producto» ya lleva el `Code` de la variante. Oculta por defecto y al final, mismo
        // criterio que «coordinadora_city»: ningún Excel que ya existe —tampoco la hoja «MIGRACION 1» del ERP,
        // que importa por encabezado— gana una columna que nadie pidió; el tenant la prende si la quiere.
        new("variant", "Variante", 36, DefaultVisible: false),
        // Reorganización 2026-10-28: la ficha del cliente y los datos para la factura en dos grupos limpios, al
        // final del catálogo, porque un pedido puede facturarse a otra persona.
        //  - customer_* = la ficha del cliente. Salen siempre de ella, aunque el pedido facture a una parte
        //    propia o al consumidor final; lo que la ficha no trae queda vacío. «Cliente» y «Documento de
        //    identidad» (el número, no el CUC; «document» sigue siendo el CUC) siguen visibles por defecto, el
        //    resto nace oculto.
        //  - billing_* = a quién se factura, con la precedencia de OrderBilledParty.SourceFor: consumidor
        //    final, la parte de facturación —lo que no trae queda vacío, nunca con lo del cliente— o la ficha.
        //    El consumidor final lleva su nombre y, según el país de la empresa (FinalConsumers.For), el número
        //    genérico (222222222222 en Colombia) o ninguno; el resto vacío.
        //    Todas nacen ocultas.
        // OJO: cambió el significado de «customer_identification» (antes el documento de quien se factura; hoy
        // el de la ficha) y de «customer_person_type» (idem, hoy la ficha); lo de antes es «billing_identification_number»
        // y «billing_person_type». Se retiraron «customer_own_name» y «customer_own_identification»: un layout
        // guardado que las nombre las pierde (Effective descarta las llaves desconocidas).
        new("customer_name", "Cliente", 30),
        new("customer_identification_type", "Tipo de identificación cliente", 16, DefaultVisible: false),
        new("customer_identification", "Documento de identidad", 18),
        new("customer_person_type", "Tipo de persona cliente", 16, DefaultVisible: false),
        new("customer_address", "Dirección cliente", 40, DefaultVisible: false),
        new("customer_city", "Ciudad cliente", 20, DefaultVisible: false),
        new("customer_department", "Departamento cliente", 20, DefaultVisible: false),
        new("customer_phone", "Teléfono cliente", 16, DefaultVisible: false),
        new("customer_email", "Email cliente", 30, DefaultVisible: false),
        new("billing_name", "Nombre facturación", 30, DefaultVisible: false),
        new("billing_identification_type", "Tipo de identificación facturación", 16, DefaultVisible: false),
        new("billing_identification_number", "Identificación facturación", 18, DefaultVisible: false),
        new("billing_person_type", "Tipo de persona facturación", 16, DefaultVisible: false),
        new("billing_address", "Dirección facturación", 40, DefaultVisible: false),
        new("billing_city", "Ciudad facturación", 20, DefaultVisible: false),
        new("billing_department", "Departamento facturación", 20, DefaultVisible: false),
        new("billing_phone", "Teléfono facturación", 16, DefaultVisible: false),
        new("billing_email", "Email facturación", 30, DefaultVisible: false),
        // Ajuste 2026-10-28: shipping_* = a quién se despacha, mismos campos y anchos que billing_*. Con parte de
        // envío salen sus datos (lo que no trae queda vacío, nunca con lo del cliente, que es otra persona). Sin
        // parte de envío —recoger en tienda incluido— caen a la ficha del cliente, la misma regla que las columnas
        // de entrega («Ciudad», «Direccion», «Telefono», «Email», «Ciudad Coordinadora»); nombre, identificación,
        // tipo de persona y departamento salen igual que su «customer_*». Todas nacen ocultas y al final, así que
        // ningún layout guardado cambia.
        new("shipping_name", "Nombre envío", 30, DefaultVisible: false),
        new("shipping_identification_type", "Tipo de identificación envío", 16, DefaultVisible: false),
        new("shipping_identification_number", "Identificación envío", 18, DefaultVisible: false),
        new("shipping_person_type", "Tipo de persona envío", 16, DefaultVisible: false),
        new("shipping_address", "Dirección envío", 40, DefaultVisible: false),
        new("shipping_city", "Ciudad envío", 20, DefaultVisible: false),
        // El nombre de esa misma ciudad como lo escribe Coordinadora (cities.coordinadora_name), con la regla de
        // «coordinadora_city» y el mismo respaldo del grupo; vacía si la ciudad no tiene nombre de Coordinadora.
        new("shipping_city_coordinadora", "Ciudad Coordinadora envío", 30, DefaultVisible: false),
        new("shipping_department", "Departamento envío", 20, DefaultVisible: false),
        new("shipping_phone", "Teléfono envío", 16, DefaultVisible: false),
        new("shipping_email", "Email envío", 30, DefaultVisible: false),
        // Spec impuestos por tipo (P12): el monto retenido por tipo, sumando las retenciones aplicadas de ese
        // tipo (0 si ninguna). «retention_amount» sigue siendo la suma de todas. Ocultas y al final: ningún
        // Excel que ya existe gana una columna visible. Sus encabezados no chocan con la hoja sembrada.
        new("withholding_retefuente", "Retefuente", 16, DefaultVisible: false),
        new("withholding_reteica", "ReteICA", 16, DefaultVisible: false),
        // Spec 2026-11-14: la nota que el comprador escribió en la tienda pública o en Shopify (Order.BuyerNotes).
        // «Observaciones» (notes) sigue siendo la del asesor. Oculta también sin layout guardado (D13): un tenant sin
        // layout puede tener un ERP leyendo la hoja por defecto. Su encabezado no choca con la hoja sembrada.
        new("buyer_notes", "Notas del cliente", 40, DefaultVisible: false),
        // Spec 2026-11-16 (tarifa de retención): la tarifa, no el monto, porque el import del sistema de facturación busca
        // el impuesto por ella y calcula el monto él mismo. Las dos en porcentaje, tal como están guardadas (2.5;
        // 1.104 la ReteICA de Bogotá): la ReteICA ya no sale por mil (owner, 2026-11-16). Ocultas y al final; el tenant las prende y les pone el encabezado que su
        // import lee. «Tarifa …» no choca con «Retefuente» ni «ReteICA», que la regla de choque escondería.
        new("withholding_retefuente_rate", "Tarifa Retefuente", 16, DefaultVisible: false),
        new("withholding_reteica_rate", "Tarifa ReteICA", 16, DefaultVisible: false),
    ];

    // Declarado después de Columns a propósito: los campos estáticos se inicializan en orden textual.
    private static readonly Dictionary<string, int> PositionByKey = Columns
        .Select((column, index) => (column.Key, Index: index))
        .ToDictionary(pair => pair.Key, pair => pair.Index, StringComparer.Ordinal);

    /// <summary>El índice de la llave en <see cref="Columns"/>, o −1 si no es del catálogo. Ordinal:
    /// <c>Company</c> no es <c>company</c> (Review Focus 5).</summary>
    public static int IndexOf(string key) =>
        PositionByKey.TryGetValue(key, out var index) ? index : -1;

    public static bool Contains(string key) => PositionByKey.ContainsKey(key);
}
