using FluentValidation;
using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

/// <summary>Lo del encabezado que comparten el guardado de una vez y su cálculo previo. Existe
/// para que la regla se escriba una sola vez — ver <see cref="QuotationHeaderRules"/>.</summary>
public interface IQuotationHeaderEdits
{
    string? PaymentMethod { get; }
}

/// <summary>
/// El estado deseado completo de una cotización editable: mismo cuerpo para
/// <c>PUT /quotations/{quotationId}</c> y <c>POST /quotations/{quotationId}/preview</c>, así que
/// las reglas y los pasos se escriben una vez. Sin esto el cálculo previo podría aceptar un
/// borrador que el guardado después rechaza, que es justo lo que la pantalla no puede manejar.
///
/// <c>Items</c> es la lista **completa** deseada, no un delta: el backend calcula la diferencia
/// contra lo guardado (<see cref="QuotationItemEdits"/>), igual que «Editar pedido».
/// </summary>
public interface IQuotationEdits : IQuotationHeaderEdits
{
    DateOnly? ValidUntil { get; }

    string? Notes { get; }

    QuotationPartiesRequest? Parties { get; }

    QuotationBillingAccountRequest? BillingAccount { get; }

    /// <summary>
    /// The billing company chosen before its bank account (spec 2026-11-16 withholdings by company): only the previews
    /// carry it, so withholdings are painted from the company while the account is pending. Ignored when
    /// <see cref="BillingAccount"/> is present. Null by default: the write commands never accept it.
    /// </summary>
    Guid? BillingCompanyId => null;

    IReadOnlyList<QuotationItemAddition> Items { get; }

    /// <summary>
    /// El piso de escala global, o <c>null</c> para quitarlo. Viaja con el resto del encabezado y
    /// se persiste con "Guardar cambios", no en una escritura aparte: es una decisión del asesor
    /// sobre el documento, igual que la vigencia o la cuenta de cobro.
    ///
    /// La vista previa manda exactamente este mismo cuerpo, así que la pantalla ve el efecto del
    /// piso sobre cada línea antes de guardar.
    /// </summary>
    int? GlobalScaleFloor { get; }

    /// <summary>
    /// Cotización detal: con <c>true</c> ninguna línea recibe descuento. Viaja al lado del piso y
    /// por el mismo motivo —decisión del owner, 2026-09-23: sin endpoint propio—, y se aplica
    /// **antes** que él en <c>Quotation.UpdateDetails</c>: apagar el detal y elegir un piso en el
    /// mismo cuerpo funciona; prenderlo con un piso no nulo es contradictorio y el dominio lo
    /// rechaza con <c>quotation.retail.floor_not_allowed</c>.
    /// </summary>
    bool IsRetail { get; }

    /// <summary>
    /// La entrega por envío (spec 2026-10-17 §5.4). A diferencia del resto del encabezado, <b>null es "no lo
    /// toques"</b>: un frontend viejo no lo borra. Pasar a recoger en tienda lo limpia igual (P4).
    /// </summary>
    ShippingRequest? Shipping { get; }

    /// <summary>El medio de pago del cuerpo (spec 2026-12-05), tal cual llegó: lo validan los validadores y lo resuelve
    /// <see cref="PaymentModeChoice"/> contra <see cref="Shipping"/>. Null es «decide <c>shipping.cashOnDelivery</c>», y sin envío, «consérvalo» (al crear, <c>Prepaid</c>).</summary>
    string? PaymentMode { get; }

    /// <summary>El municipio de la operación que pidió el cuerpo (spec ReteICA por empresa §9.4, plan P1): ausente,
    /// <c>null</c> (el de la empresa) o un id.</summary>
    OperationCityChoice OperationCity { get; }

    /// <summary>Los porcentajes de las retenciones municipales (§7.7); null conserva todos.</summary>
    IReadOnlyList<WithholdingPercentageRequest>? WithholdingPercentages { get; }

    /// <summary>Los tipos municipales con «Sin retención» (owner 2026-11-13); null o vacío = sin marca.</summary>
    IReadOnlyList<string>? ClearedWithholdingTypes { get; }

    /// <summary>El alcance y el precio de una cotización de proyecto (spec 2026-11-26 §6.3): reemplaza el bloque entero;
    /// null conserva el guardado. Null por defecto, como <see cref="BillingCompanyId"/>.</summary>
    ProjectScopeRequest? Project => null;
}

/// <summary>
/// Las reglas del encabezado, compartidas por el guardado de una vez y su cálculo previo a través
/// de <see cref="QuotationEditsValidator{TEdits}"/>: dos copias de la misma regla se
/// desincronizan a la primera que alguien toque.
///
/// Es un método genérico y no un validador base porque FluentValidation sólo sabe hacer
/// <c>Include</c> de un validador del **mismo** tipo, y acá los tipos son dos.
/// </summary>
internal static class QuotationHeaderRules
{
    public static void AddTo<TEdits>(AbstractValidator<TEdits> validator)
        where TEdits : IQuotationHeaderEdits
    {
        validator.RuleFor(edits => edits.PaymentMethod)
            .MaximumLength(Quotation.PaymentMethodMaxLength)
            .When(edits => edits.PaymentMethod is not null);
    }
}

/// <summary>
/// Las reglas de campo de las partes, compartidas por la creación, el guardado y su cálculo
/// previo. El dominio ya las hace cumplir con su código
/// (<c>quotation.billing.identification_required</c>); esto existe para que el 422 traiga el campo
/// en el mapa <c>errors</c> —<c>Parties.Billing.IdentificationNumber</c>—, que es lo único con lo
/// que el formulario sabe marcar el input.
///
/// <paramref name="requireBillingIdentification"/> en false es el cálculo previo: la persona
/// todavía está escribiendo, y exigir el número ahí sería un 422 en cada tecla. El tope de largo
/// sí aplica siempre — un número demasiado largo no se arregla escribiendo más.
///
/// La parte de entrega no se valida: el formulario la manda siempre con
/// <c>identificationNumber: ""</c> y el dominio la descarta.
///
/// Interno a propósito: el escaneo de validadores del composition root sólo registra los
/// públicos, y éste no es un punto de entrada sino una pieza de los tres de arriba.
/// </summary>
internal sealed class QuotationPartiesRequestValidator : AbstractValidator<QuotationPartiesRequest>
{
    public QuotationPartiesRequestValidator(bool requireBillingIdentification)
    {
        // Con consumidor final una parte propia es otro error, con su propio código de dominio
        // (quotation.billing.final_consumer_conflict): un 422 de campo lo taparía.
        RuleFor(parties => parties.Billing!.IdentificationNumber)
            .NotEmpty()
            .WithMessage("The identification number is required when billing to someone else.")
            .When(parties =>
                requireBillingIdentification
                && !parties.BillsToFinalConsumer
                && !string.IsNullOrWhiteSpace(parties.Billing?.Name));

        // El tipo de documento se exige donde se exige el número (spec 2026-10-26): son un solo dato.
        RuleFor(parties => parties.Billing!.IdentificationType)
            .NotEmpty()
            .WithMessage("The identification type is required when billing to someone else.")
            .When(parties =>
                requireBillingIdentification
                && !parties.BillsToFinalConsumer
                && !string.IsNullOrWhiteSpace(parties.Billing?.Name));

        // El país de quien se factura no se asume (spec 2026-11-27): se elige. Sólo al guardar, como el documento.
        RuleFor(parties => parties.Billing!.Country)
            .NotEmpty()
            .WithMessage("The country is required when billing to someone else.")
            .When(parties =>
                requireBillingIdentification
                && !parties.BillsToFinalConsumer
                && !string.IsNullOrWhiteSpace(parties.Billing?.Name));

        // Un valor fuera de la lista es un error de campo y no una excepción de dominio: así el formulario
        // marca el input. Vale también para el cálculo previo, que no exige el campo pero no lo acepta mal escrito.
        RuleFor(parties => parties.Billing!.IdentificationType)
            .Must(type => PartyFiscalTypesParser.SupportedIdentificationTypes
                .Contains(type!.Trim(), StringComparer.OrdinalIgnoreCase))
            .WithMessage($"The identification type must be one of {string.Join(", ", PartyFiscalTypesParser.SupportedIdentificationTypes)}.")
            .When(parties => !string.IsNullOrWhiteSpace(parties.Billing?.IdentificationType));

        // Aparte de la regla anterior para que un país mal escrito se informe sólo en el país y un código
        // desconocido sólo como código desconocido: esta corre cuando el código es conocido y el país tiene forma de ISO.
        RuleFor(parties => parties.Billing!.IdentificationType)
            .Must((parties, type) => PartyFiscalTypesParser.ParseIdentificationType(type)!.Value
                .IsAllowedFor(parties.Billing!.Country))
            .WithMessage("The identification type is not allowed for the country.")
            .When(parties => PartyDocumentRules.IsKnownTypeWithAValidCountry(parties.Billing?.IdentificationType, parties.Billing?.Country));

        RuleFor(parties => parties.Billing!.PersonType)
            .Must(type => PartyFiscalTypesParser.SupportedPersonTypes
                .Contains(type!.Trim(), StringComparer.OrdinalIgnoreCase))
            .WithMessage("The person type must be one of Natural or Juridica.")
            .When(parties => !string.IsNullOrWhiteSpace(parties.Billing?.PersonType));

        // (Nombre completo: Application ya tiene un DocumentNumberFormat de numeración.)
        // NIT, CC y CE solo admiten dígitos y separadores. Aparte de la regla del tipo: un tipo desconocido no
        // tiene regla de número. También en el cálculo previo, y también para un número viejo reenviado igual.
        RuleFor(parties => parties.Billing!.IdentificationNumber)
            .Must((parties, number) => BuildingBlocks.Domain.Identification.DocumentNumberFormat.IsValidFor(parties.Billing!.IdentificationType, number))
            .WithMessage(BuildingBlocks.Domain.Identification.DocumentNumberFormat.NumericTypesMessage)
            .When(parties => !string.IsNullOrWhiteSpace(parties.Billing?.IdentificationNumber));

        // Contra el valor recortado, que es lo que el dominio guarda y compara.
        RuleFor(parties => parties.Billing!.IdentificationNumber)
            .Must(number => number!.Trim().Length <= QuotationPartyDetails.IdentificationNumberMaxLength)
            .WithMessage(
                $"The identification number cannot exceed {QuotationPartyDetails.IdentificationNumberMaxLength} characters.")
            .When(parties => parties.Billing?.IdentificationNumber is not null);
    }
}

/// <summary>
/// Abstracta a propósito, igual que <see cref="OrderEditsValidator{TEdits}"/>: el escaneo de
/// validadores del composition root sólo registra las dos concretas.
///
/// <b>No exige al menos una línea</b>, a diferencia del pedido: una cotización nace sin líneas y
/// quedarse sin ninguna es un estado legítimo del editor —<c>Quotation.RemoveItem</c> no tiene la
/// regla del último ítem que sí tiene <c>RemoveItemAfterConversion</c>—. Lo que sí bloquea que una
/// cotización vacía avance es <c>EnsureComplete</c> al enviarla, donde corresponde.
/// </summary>
public abstract class QuotationEditsValidator<TEdits> : AbstractValidator<TEdits>
    where TEdits : IQuotationEdits
{
    // El guardado exige el documento de la facturación; el cálculo previo no (ver
    // QuotationPartiesRequestValidator). Es la única regla en la que los dos difieren.
    protected QuotationEditsValidator(bool requireBillingIdentification = true)
    {
        QuotationHeaderRules.AddTo(this);
        RuleFor(edits => edits.Parties!)
            .SetValidator(new QuotationPartiesRequestValidator(requireBillingIdentification))
            .When(edits => edits.Parties is not null);

        RuleFor(edits => edits.Shipping!)
            .SetValidator(new ShippingRequestValidator())
            .When(edits => edits.Shipping is not null);

        RuleFor(edits => edits.PaymentMode)
            .Must(PaymentModeChoice.IsValid)
            .WithMessage(PaymentModeChoice.InvalidMessage);

        // Con SetValidator sobre la propiedad, los errores salen como `Project.…`, que es lo que pinta la pantalla.
        RuleFor(edits => edits.Project!)
            .SetValidator(new ProjectScopeRequestValidator())
            .When(edits => edits.Project is not null);

        RuleForEach(edits => edits.Items).ChildRules(item =>
        {
            item.RuleFor(line => line.VariantId).NotEmpty();
            item.RuleFor(line => line.Quantity).GreaterThan(0m);
        });
        // El dominio ya prohíbe dos líneas de la misma variante (quotation.item.duplicate_product),
        // pero acá la lista es la clave del diff: repetida, una de las dos se perdería en silencio.
        // Por variante (spec 2026-10-20 §4): dos tallas del mismo producto sí pueden venir juntas.
        RuleFor(edits => edits.Items)
            .Must(items => items.Select(line => line.VariantId).Distinct().Count() == items.Count)
            .WithMessage("La misma variante no puede aparecer más de una vez.");
    }
}

/// <summary>
/// La compuerta de estado del guardado de una vez y de su cálculo previo. Repite lo que
/// <c>Quotation.EnsureEditable</c> (Quotation.cs:851) ya exige —y con su mismo código— porque hace
/// falta **antes** de tocar el agregado: una cotización ya convertida se edita por
/// <c>PUT /orders/{orderId}</c>, y sin esto el rechazo llegaría recién al primer método de dominio,
/// después de haber ido al catálogo a valorizar líneas que nunca se van a aplicar.
///
/// Mismo criterio que <c>SaveOrderEditsHandler</c> con <c>Order.IsEditable</c>.
/// </summary>
internal static class QuotationEditable
{
    public static void Ensure(Quotation quotation)
    {
        if (quotation.Status is QuotationStatus.Draft or QuotationStatus.Sent)
        {
            return;
        }

        throw new QuotationsDomainException(
            "quotation.quotation.not_editable",
            "The quotation cannot be edited in its current status.");
    }
}

/// <summary>
/// Una cotización de proyecto ignora el envío del cuerpo (spec 2026-11-26 §6.5), así que tampoco lo valida: el guardado y
/// su cálculo previo lo quitan antes de validar. El tipo no viene en el cuerpo, y sólo se consulta cuando el bloque no
/// pasaría: un envío bien escrito llega igual a la edición, que en un proyecto no lo aplica.
/// </summary>
internal static class ProjectIgnoredShipping
{
    public static async Task<bool> WouldFailAsync(
        IQuotationRepository repository,
        ShippingRequest? shipping,
        Guid tenantId,
        Guid quotationId,
        CancellationToken cancellationToken) =>
        !ShippingRequestValidator.Accepts(shipping)
        && await repository.FindKindAsync(tenantId, new QuotationId(quotationId), cancellationToken)
            == QuotationKind.Project;
}
