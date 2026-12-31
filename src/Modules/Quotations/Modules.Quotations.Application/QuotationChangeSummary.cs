using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

/// <summary>
/// Redacta el texto corto que queda en <c>quotation_history.details</c>: <b>qué</b> cambió en cada
/// operación, no sólo que hubo una.
///
/// La línea de tiempo ya guardaba quién y cuándo; sin esto, cinco ediciones seguidas son cinco
/// filas idénticas que dicen "Edited" y no responden la única pregunta que se le hace a un
/// historial —"¿qué tocaron?"—. El texto es para leer, no para parsear: quien necesite el dato
/// estructurado tiene la cotización y la auditoría transversal.
///
/// En español neutro como el resto del copy que ve una persona, y **resumido**: un resumen
/// admite 500 caracteres y una fila de historial se lee de un vistazo, así que se enumera qué
/// campos se tocaron y no sus valores viejos y nuevos, salvo donde el valor <em>es</em> la noticia
/// (el cliente, la cantidad de una línea, la moneda).
///
/// <b>Nunca un id ni un dato sensible.</b> Lo lee una persona, no un sistema: un GUID no le dice
/// nada a quien audita y un número de cuenta completo no tiene por qué quedar repetido en cada
/// fila del historial. Las referencias se resuelven a nombre antes de llegar acá, y la cuenta se
/// enmascara (<see cref="MaskAccount"/>).
/// </summary>
public static class QuotationChangeSummary
{
    /// <summary>El tope de un resumen. La columna admite más (<see cref="QuotationHistoryEntry.DetailsMaxLength"/>) sólo por
    /// el texto del cliente. Un resumen que se pase se recorta acá y no en PostgreSQL, que respondería con un 500 en vez de
    /// guardar la fila.</summary>
    public const int MaxLength = 500;

    public static string Created(string? clientName, string currency) =>
        Trim(clientName is null
            ? $"Cotización creada en {currency}."
            : $"Cotización creada para {clientName}, en {currency}.");

    /// <summary>La cotización de proyecto que nace de duplicar otra (spec 794): se creó, y el texto dice de cuál salió.</summary>
    public static string ProjectDuplicated(string sourceNumber, string? clientName, string currency) =>
        Trim(clientName is null
            ? $"Cotización creada duplicando {sourceNumber}, en {currency}."
            : $"Cotización creada duplicando {sourceNumber}, para {clientName}, en {currency}.");

    /// <summary>El borrador que crea un agente IA (spec 2026-10-29 §8.2): sin persona detrás, así que la fila no lleva miembro y el
    /// texto dice de dónde salió.</summary>
    public static string CreatedByAgent(string? clientName, string currency) =>
        Trim(clientName is null
            ? $"Borrador creado por un agente IA en {currency}."
            : $"Borrador creado por un agente IA para {clientName}, en {currency}.");

    public static string ItemAdded(string productName, decimal quantity, HistoryFormat format) =>
        Trim($"Agregó {productName} x{format.Number(quantity)}.");

    public static string ItemQuantityChanged(
        string productName, decimal from, decimal to, HistoryFormat format) =>
        Trim($"Cambió la cantidad de {productName}: {format.Number(from)} → {format.Number(to)}.");

    public static string ItemRemoved(string productName) =>
        Trim($"Quitó {productName}.");

    public static string ClientChanged(string? from, string? to) =>
        Trim($"Cambió el cliente: {from ?? "sin cliente"} → {to ?? "sin cliente"}. " +
             "Se borraron los datos propios de facturación y envío.");

    /// <summary>Lo que un borrador tomó de los datos tributarios vigentes de su cliente (spec 901 §3.5): sólo las partes que
    /// cambiaron.</summary>
    public static string CustomerTaxDataSynced(CustomerTaxSync sync, HistoryFormat format)
    {
        ArgumentNullException.ThrowIfNull(sync);
        ArgumentNullException.ThrowIfNull(format);
        var parts = new List<string>();
        if (sync.VatSurplus is { } vatSurplus)
        {
            parts.Add(vatSurplus ? "ahora tiene excedente de IVA" : "ya no tiene excedente de IVA");
        }

        parts.AddRange(sync.Added.Select(rate => $"se agregó {rate.Name}"));
        parts.AddRange(sync.Removed.Select(rate => rate.Overridden
            ? $"se quitó {rate.Name} (se descartó la tarifa editada: {format.Percentage(rate.Percentage)})"
            : $"se quitó {rate.Name}"));
        return Trim($"Se actualizó con los datos tributarios vigentes del cliente: {string.Join("; ", parts)}.");
    }

    /// <summary>Con <paramref name="contactName"/> el texto nombra a la persona (spec 2026-11-10 §4.6); sin él, es el de siempre.</summary>
    public static string Sent(string? contactName = null) =>
        contactName is null ? "Enviada al cliente con su PDF." : Trim($"Enviada a {contactName} con su PDF.");

    public static string Resent(string? contactName = null) =>
        contactName is null ? "Reenviada al cliente con su PDF." : Trim($"Reenviada a {contactName} con su PDF.");

    /// <summary>Sin destinatario ni PDF: QEP no mandó nada, sólo anota lo que dice el asesor.</summary>
    public static string MarkedSent() => "Marcada como enviada por fuera de QEP.";

    /// <summary>
    /// Un intento de envío que falló, contado para quien vende y no para quien programa.
    ///
    /// Dice el paso --que es lo accionable: un cliente sin teléfono lo arregla quien vende,
    /// un WhatsApp caído no-- y **nada** del error técnico: ni la traza, ni la respuesta
    /// cruda de Zenvia, ni la URL del PDF. Todo eso vive en <c>quotation_send_failures</c>,
    /// que es de dónde lo saca el reporte de fallas de envío.
    /// </summary>
    public static string SendFailed(QuotationSendStage stage) =>
        Trim($"No se pudo enviar la cotización: {StageReason(stage)}");

    // En segunda persona y accionable donde se puede hacer algo, y neutro donde no: decirle
    // "revisa" a alguien por una caída de Zenvia lo manda a buscar un problema que no tiene.
    private static string StageReason(QuotationSendStage stage) => stage switch
    {
        QuotationSendStage.Advisor =>
            "no pudimos identificar a la asesora que la envía.",
        QuotationSendStage.Pdf =>
            "falló la generación del PDF.",
        QuotationSendStage.Publish =>
            "falló la publicación del PDF que el cliente tiene que poder descargar.",
        QuotationSendStage.Recipient =>
            "el cliente no tiene un número de WhatsApp válido. Revisa sus datos de contacto.",
        QuotationSendStage.WhatsApp =>
            "WhatsApp rechazó el mensaje.",
        QuotationSendStage.Persistence =>
            "el mensaje salió pero no pudimos registrar el envío. Revisa con el cliente antes de reintentar.",
        QuotationSendStage.Email =>
            "el proveedor de correo rechazó el mensaje. La cotización quedó como estaba y puedes reintentar.",
        _ => "falló por un motivo no previsto."
    };

    /// <summary>
    /// Sin el valor anterior, a diferencia de ClientChanged o ItemQuantityChanged: un piso de
    /// escala anterior no le dice nada a quien lee el historial, y la entrada previa ya esta
    /// ahi arriba.
    /// </summary>
    public static string GlobalScaleFloorChanged(int? floor, HistoryFormat format) => floor is { } value
        ? $"Aplicó el descuento global de la escala desde {format.Number(value)} unidades."
        : "Quitó el descuento global de escala.";

    /// <summary>
    /// Sin el valor anterior, mismo criterio que <see cref="GlobalScaleFloorChanged"/>: un
    /// booleano anterior no le dice nada a quien lee el historial, y la entrada previa ya esta
    /// ahi arriba. Al prender se nombra el efecto —"ninguna linea recibe descuento"— porque la
    /// palabra "detal" sola no dice que esto borra los descuentos que la cotizacion ya tenia
    /// resueltos, ni que se lleva por delante el piso de escala global.
    /// </summary>
    public static string RetailChanged(bool isRetail) => isRetail
        ? "Marcó la cotización como detal: ninguna línea recibe descuento."
        : "Quitó el detal: las líneas vuelven a su descuento por escala.";

    /// <summary>El asesor cambió el porcentaje de una retención municipal (spec ReteICA por empresa §7.8). Lo comparte el
    /// historial del pedido: el texto es el mismo.</summary>
    public static string WithholdingRateEdited(string name, decimal from, decimal to, HistoryFormat format) =>
        Trim($"Cambió la tarifa de {name} de {format.Percentage(from)} a {format.Percentage(to)}.");

    /// <summary>Volvió al porcentaje del catálogo.</summary>
    public static string WithholdingRateRestored(string name, decimal catalog, HistoryFormat format) =>
        Trim($"Restableció la tarifa de {name} a {format.Percentage(catalog)}.");

    /// <summary>Una re-resolución (o «Sin retención») se llevó un porcentaje editado.</summary>
    public static string WithholdingOverrideDiscarded(string type, decimal percentage, HistoryFormat format) =>
        Trim($"Se volvió a calcular la {type} por cambio de municipio o de empresa; se descartó la tarifa editada ({format.Percentage(percentage)}).");

    /// <summary>Cambió el municipio de la operación. El llamador no lo escribe cuando no había municipio antes (la primera
    /// vez que se fija la empresa, o un documento anterior): el spec sólo tiene el texto «de … a …», y la empresa nueva ya
    /// queda en el resumen como cuenta de cobro.</summary>
    public static string OperationCityChanged(string from, string to) =>
        Trim($"Cambió el municipio de la operación de {from} a {to}.");

    /// <summary>Con facturación propia el asesor aplicó a mano la tasa municipal de la empresa (R11). Sin punto: va dentro
    /// del resumen del <c>Edited</c>.</summary>
    public static string ManualMunicipalWithholdingApplied(string type, string city) =>
        Trim($"Aplicó {type} {city} por facturación propia");

    public static string Voided() => "Anulada.";

    /// <summary>
    /// La cabecera de una cotización de proyecto con plan (spec 2026-12-15 §2): qué campos tocó la edición, sin sus valores (el
    /// pedido del cliente es largo y el líder y el estimador son ids). <c>null</c> si no cambió ninguno: guardar sin cambios no
    /// deja fila.
    /// </summary>
    public static string? ProjectHeaderChanged(
        bool name, bool clientRequest, bool lead, bool estimator, bool promisedOn)
    {
        var parts = new List<string>();
        if (name)
        {
            parts.Add("el nombre del proyecto");
        }

        if (clientRequest)
        {
            parts.Add("lo que pidió el cliente");
        }

        if (lead)
        {
            parts.Add("el líder");
        }

        if (estimator)
        {
            parts.Add("el estimador");
        }

        if (promisedOn)
        {
            parts.Add("la fecha prometida");
        }

        return parts.Count == 0 ? null : Trim($"Cambió {string.Join(", ", parts)}.");
    }

    /// <summary>«Pasar a precio» (spec 2026-12-15 §2): el estimador entregó el alcance al líder.</summary>
    public static string ProjectScopeSubmitted() => "El alcance pasó a precio.";

    /// <summary>«Lista para enviar» (spec 2026-12-15 de precio): el líder dejó el precio y el plan de pagos completos.</summary>
    public static string ProjectMarkedReady() => "La cotización quedó lista para enviar.";

    /// <summary>El líder devolvió la cotización al estimador, con la nota que le dejó (si la dejó).</summary>
    public static string ProjectReturnedToEstimation(string? note) =>
        string.IsNullOrWhiteSpace(note)
            ? "Se devolvió a estimación."
            : Trim($"Se devolvió a estimación: {note.Trim()}");

    /// <summary>El líder registró que el cliente aprobó la cotización de proyecto, y por qué medio. Sin montos: el historial los omite.</summary>
    public static string ProjectApproved(ProjectApprovalChannel channel)
    {
        var means = channel switch
        {
            ProjectApprovalChannel.Phone => "teléfono",
            ProjectApprovalChannel.Meeting => "reunión",
            ProjectApprovalChannel.WhatsApp => "WhatsApp",
            ProjectApprovalChannel.Email => "correo",
            ProjectApprovalChannel.Link => "enlace",
            _ => "otro medio",
        };
        return $"Aprobada por el cliente ({means}).";
    }

    /// <summary>Se envió la cotización de proyecto al correo del cliente con su enlace de aprobación (spec 2026-12-15 de envío). Sin la
    /// dirección ni el enlace: el historial no guarda el token ni datos personales.</summary>
    public static string ProjectSent() => "Enviada al correo del cliente con su enlace de aprobación.";

    /// <summary>Un reenvío: el enlace anterior queda cerrado y el cliente recibe uno nuevo. Mismo criterio que <see cref="ProjectSent"/>.</summary>
    public static string ProjectResent() => "Reenviada al correo del cliente con un enlace de aprobación nuevo.";

    /// <summary>El correo se rechazó y además el deshacer no se pudo guardar (otro cambió la cotización entretanto, o falló la base):
    /// no se puede decir que quedó como estaba.</summary>
    public static string ProjectSendNotRestored() =>
        "No se pudo enviar la cotización: el proveedor de correo rechazó el mensaje y no pudimos restaurarla. Revisa su estado antes de reintentar.";

    /// <summary>El cliente pidió cambios desde el enlace (spec 792). Su texto va entero: no pasa por el recorte a
    /// <see cref="MaxLength"/> y cabe en <see cref="QuotationHistoryEntry.DetailsMaxLength"/>.</summary>
    public static string ClientChangesRequested(string comment) => $"El cliente pidió cambios: {comment}";

    /// <summary>El cliente rechazó la cotización desde el enlace (spec 792), con el motivo entero si lo dejó.</summary>
    public static string ClientRejected(string? reason) =>
        reason is null ? "El cliente rechazó la cotización." : $"El cliente rechazó la cotización: {reason}";

    public static string Expired() => "Vencida automáticamente al pasar su vigencia.";

    public static string ConvertedToOrder(string orderNumber) =>
        Trim($"Convertida en el pedido {orderNumber}.");

    public static string VoidedByOrderCancellation(string orderNumber) =>
        Trim($"Anulada: se anuló el pedido {orderNumber}.");

    /// <summary>
    /// Qué campos del encabezado cambiaron entre dos fotos del mismo agregado. Devuelve
    /// <c>null</c> cuando no cambió nada: el <c>PATCH</c> del editor se manda entero en cada
    /// guardado, y una fila "no cambió nada" por cada vez que alguien apretó Guardar convierte el
    /// historial en ruido.
    /// </summary>
    public static string? HeaderChanged(
        QuotationHeaderSnapshot before, QuotationHeaderSnapshot after, HistoryFormat format)
    {
        var changes = new List<string>();

        if (before.ValidUntil != after.ValidUntil)
        {
            // "vigencia (sin vigencia)" se leia como un error de redaccion. Borrarla es un gesto
            // propio y se dice como tal.
            changes.Add(after.ValidUntil is not { } validUntil
                ? "quitó la vigencia"
                : $"vigencia ({format.Date(validUntil)})");
        }

        if (before.PaymentMethod != after.PaymentMethod)
        {
            changes.Add($"forma de pago ({after.PaymentMethod ?? "sin especificar"})");
        }

        if (before.Notes != after.Notes)
        {
            changes.Add(after.Notes is null ? "nota (borrada)" : "nota");
        }

        // Mismo motivo que el piso, y antes que él porque es la causa: prender el detal se lleva
        // el piso, y la fila tiene que leerse "detal, y por eso quitó el descuento global". Al
        // prender se nombra el efecto, igual que RetailChanged: "detal" solo no dice que borra
        // los descuentos que la cotización ya tenía.
        if (before.IsRetail != after.IsRetail)
        {
            changes.Add(after.IsRetail
                ? "detal (ninguna línea recibe descuento)"
                : "quitó el detal");
        }

        // Desde que el piso viaja con el encabezado y se persiste con "Guardar cambios", es la
        // única forma de que un guardado que sólo cambia el piso deje rastro.
        if (before.GlobalScaleFloor != after.GlobalScaleFloor)
        {
            changes.Add(after.GlobalScaleFloor is { } floor
                ? $"descuento global (escala desde {format.Number(floor)} unidades)"
                : "quitó el descuento global");
        }

        // "Propios" y "los del cliente" es la distinción que hace la pantalla (el switch), así que
        // es la que entiende quien lee esto — más que "se creó/borró una fila en parties".
        //
        // Consumidor final se cuenta como tal y tapa al de la parte, mismo criterio que recoger en
        // tienda con la entrega: marcarlo borra la fila propia, y contado por AppendParty diría
        // "vuelve a los datos del cliente", que es lo contrario de lo que pasó.
        if (before.BillsToFinalConsumer != after.BillsToFinalConsumer)
        {
            changes.Add(after.BillsToFinalConsumer
                ? "facturación (consumidor final)"
                : after.Billing is null
                    ? "facturación (vuelve a los datos del cliente)"
                    : "facturación (ahora con datos propios)");
        }
        else
        {
            AppendParty(changes, "facturación", before.Billing, after.Billing);

            // Las retenciones que elige la facturación propia tampoco viven en el texto de la fila: se comparan los
            // ids de las tasas, en orden, porque el orden es el de las filas del documento (spec §7.8).
            if (!before.BillingWithholdingTaxRateIds.SequenceEqual(after.BillingWithholdingTaxRateIds))
            {
                changes.Add("retenciones de facturación");
            }

            // Cambiar el excedente de IVA no cambia el texto de la fila (Describe no lo lee), así que sin esto una
            // edición que sólo tocara esa pregunta quedaría sin fila de historial.
            if (after.Billing is not null && before.BillingVatSurplus != after.BillingVatSurplus)
            {
                changes.Add("excedente de IVA de facturación");
            }
        }

        // Pasar a recoger en tienda borra la parte de envío. Contado por AppendParty eso diría
        // "vuelve a los datos del cliente", que es lo contrario de lo que pasó: el pedido ya no
        // va a ninguna dirección. El cambio de modalidad se cuenta como tal y tapa al de la parte.
        if (before.IsStorePickup != after.IsStorePickup)
        {
            changes.Add(after.IsStorePickup
                ? "envío (recoger en tienda)"
                : "envío (ya no se recoge en tienda)");
        }
        else
        {
            AppendParty(changes, "envío", before.Shipping, after.Shipping);
        }

        // Pasar a recoger en tienda limpia el envío, y la fila de arriba ya lo dice: contarlo campo por campo
        // sería ruido.
        if (!after.IsStorePickup)
        {
            AppendFreight(changes, before.Freight, before.PaymentMode, after.Freight, after.PaymentMode, format);
        }

        if (before.BillingAccount != after.BillingAccount)
        {
            changes.Add(after.BillingAccount is null
                ? "quitó la cuenta de cobro"
                : $"cuenta de cobro ({MaskAccount(after.BillingAccount)})");
        }

        // Va al final y aparte: cambiar de moneda revalorizó todas las líneas, que es una
        // consecuencia mucho más grande que el resto de la lista.
        if (before.Currency != after.Currency)
        {
            changes.Add($"moneda ({before.Currency} → {after.Currency}), con los precios de todas las líneas revalorizados");
        }

        return changes.Count == 0 ? null : Trim($"Editó {string.Join(", ", changes)}.");
    }

    // Spec 2026-10-17 §5.4: transportadora, modo, valor y contraentrega. El valor se dice porque es la
    // noticia, como la cantidad de una línea; cambiar a gratis o quitar el modo ya lleva el valor a 0 y no
    // se repite. La contraentrega es el medio de pago desde el spec 2026-12-05, pero el texto es el mismo.
    // Interno porque el historial del pedido cuenta el mismo cambio con los mismos textos (OrderChangeSummary).
    internal static void AppendFreight(
        List<string> changes,
        ShippingDetails before,
        PaymentMode paymentBefore,
        ShippingDetails after,
        PaymentMode paymentAfter,
        HistoryFormat format)
    {
        if (before.CarrierId != after.CarrierId)
        {
            changes.Add(after.CarrierId is null
                ? "quitó la transportadora"
                : $"transportadora ({after.CarrierName})");
        }

        var modeChanged = before.ChargeMode != after.ChargeMode;
        if (modeChanged)
        {
            changes.Add(after.ChargeMode is { } mode
                ? $"cobro del envío ({ChargeModeLabel(mode)})"
                : "quitó el cobro del envío");
        }

        if (before.FreightAmount != after.FreightAmount)
        {
            if (after.FreightAmount != 0)
            {
                changes.Add($"valor del envío ({format.Number(after.FreightAmount)})");
            }
            else if (!modeChanged)
            {
                changes.Add("quitó el valor del envío");
            }
        }

        if (paymentBefore != paymentAfter)
        {
            changes.Add(paymentAfter == PaymentMode.CashOnDelivery ? "contraentrega" : "quitó la contraentrega");
        }
    }

    private static string ChargeModeLabel(FreightChargeMode mode) => mode switch
    {
        FreightChargeMode.Charged => "cobrado",
        FreightChargeMode.OnDelivery => "al cobro",
        FreightChargeMode.Free => "gratis",
        _ => mode.ToString(),
    };

    private static void AppendParty(
        List<string> changes, string label, string? before, string? after)
    {
        if (before == after) return;

        changes.Add(after is null
            ? $"{label} (vuelve a los datos del cliente)"
            : before is null
                ? $"{label} (ahora con datos propios)"
                : $"datos de {label}");
    }

    /// <summary>
    /// El banco y los últimos cuatro dígitos, no el número entero: alcanza para distinguir dos
    /// cuentas del mismo banco, que es lo único que el historial necesita decir, sin dejar el
    /// número completo repetido en cada fila.
    /// </summary>
    private static string MaskAccount(QuotationBillingAccountSummary account) =>
        account.AccountNumber switch
        {
            // Empresa sin cuenta (spec 2026-11-17, R3).
            null => $"sin cuenta {account.Currency}",
            { Length: <= 4 } => $"{account.BankName} {account.Currency}",
            var number => $"{account.BankName} ···{number[^4..]} {account.Currency}",
        };

    /// <summary>Varias frases en una sola fila del historial, recortada al ancho de la columna.</summary>
    public static string Combine(IEnumerable<string> parts) => Trim(string.Join(" ", parts));

    private static string Trim(string summary) =>
        summary.Length <= MaxLength ? summary : summary[..(MaxLength - 1)] + "…";
}

/// <summary>
/// Una foto del encabezado de la cotización, para comparar antes y después de
/// <c>Quotation.UpdateDetails</c>. Las partes se reducen a un texto porque lo que el historial
/// necesita saber es si esa parte tiene datos propios y cuáles a grandes rasgos, no cada campo.
/// </summary>
public sealed record QuotationHeaderSnapshot(
    DateOnly? ValidUntil,
    string? PaymentMethod,
    string? Notes,
    string? Billing,
    string? Shipping,
    QuotationBillingAccountSummary? BillingAccount,
    string Currency,
    bool IsStorePickup,
    bool BillsToFinalConsumer,
    IReadOnlyList<Guid> BillingWithholdingTaxRateIds,
    bool? BillingVatSurplus,
    int? GlobalScaleFloor = null,
    bool IsRetail = false,
    Guid? CarrierId = null,
    string? CarrierName = null,
    FreightChargeMode? FreightChargeMode = null,
    decimal FreightAmount = 0m,
    PaymentMode PaymentMode = PaymentMode.Prepaid)
{
    /// <summary>Lo que el historial compara del envío. La tasa no va: no es una elección de quien edita. La contraentrega
    /// se compara aparte, con <see cref="PaymentMode"/>.</summary>
    internal ShippingDetails Freight =>
        new(CarrierId, CarrierName, FreightChargeMode, FreightAmount, 0);

    public static QuotationHeaderSnapshot Of(Quotation quotation) => new(
        quotation.ValidUntil,
        quotation.PaymentMethod,
        quotation.Notes,
        Describe(quotation.Billing),
        Describe(quotation.Shipping),
        quotation.BillingAccount is { } account
            ? new QuotationBillingAccountSummary(
                account.BankName, account.AccountNumber, account.Currency)
            : null,
        quotation.Currency,
        quotation.IsStorePickup,
        quotation.BillsToFinalConsumer,
        [.. quotation.BillingWithholdings.Select(withholding => withholding.Rate.TaxRateId)],
        quotation.PartyVatSurplus,
        quotation.GlobalScaleFloor,
        quotation.IsRetail,
        quotation.CarrierId,
        quotation.CarrierName,
        quotation.FreightChargeMode,
        quotation.FreightAmount,
        quotation.PaymentMode);

    private static string? Describe(QuotationParty? party) =>
        party is null
            ? null
            : string.Join(
                '|',
                party.Name,
                party.IdentificationNumber,
                party.Phone,
                party.Email,
                party.Address,
                party.DepartmentId,
                party.CityId,
                // El efectivo (spec 2026-11-27): una facturación vieja guardada con null y ciudad es CO, y volver a
                // guardarla con CO no debe anotar un cambio.
                party.EffectiveCountry,
                party.CityName,
                party.RegionId);
}

/// <summary>La cuenta de cobro dentro de una foto del encabezado. Es un record para que la
/// comparación entre antes y después sea por valor, y para que el enmascarado tenga sus partes
/// separadas en vez de un texto ya armado.</summary>
public sealed record QuotationBillingAccountSummary(
    string? BankName,
    string? AccountNumber,
    string Currency);
