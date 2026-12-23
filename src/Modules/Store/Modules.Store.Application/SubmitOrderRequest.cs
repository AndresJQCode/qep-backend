using BuildingBlocks.Application;
using BuildingBlocks.Domain.Identification;
using FluentValidation;
using Microsoft.Extensions.Logging;
using Modules.Store.Domain;

namespace Modules.Store.Application;

/// <param name="IdentificationType">Junto con <c>IdentificationNumber</c>, obligatorio u opcional según los ajustes de la tienda (spec
/// 2026-12-14): van los dos o ninguno.</param>
/// <param name="IdentificationNumber">El número del documento; misma regla que <c>IdentificationType</c>.</param>
/// <param name="CityName">Sólo fuera de Colombia; con <c>CO</c> van los ids de DIVIPOLA.</param>
/// <param name="Email">Obligatorio u opcional según los ajustes de la tienda (spec 2026-12-14); mal escrito es un error siempre.</param>
public sealed record PublicBillingInput(
    string Name,
    string? IdentificationType,
    string? IdentificationNumber,
    string Phone,
    string? Email,
    string Address,
    string Country,
    Guid? DepartmentId,
    Guid? CityId,
    string? CityName);

public sealed record PublicShippingInput(
    string? RecipientName,
    string Phone,
    string Address,
    string Country,
    Guid? DepartmentId,
    Guid? CityId,
    string? CityName);

/// <summary>Crear la cuenta de comprador desde el pedido: el email de ingreso es el de facturación y el perfil, los bloques del pedido.</summary>
/// <param name="AcceptsDataPolicy">Explícito (D5): sin un <c>true</c> no hay prueba de que se aceptó la política de la cuenta.</param>
public sealed record PublicBuyerSignupInput(string Password, bool AcceptsDataPolicy);

/// <summary>El cuerpo de <c>POST /order-requests</c>. La moneda y el método de pago no se validan acá: ausentes son un código de la tienda y no
/// <c>validation.failed</c>.</summary>
/// <param name="CreateAccount">Opcional; <c>null</c> = no crear cuenta.</param>
/// <param name="PaymentMethod">Obligatorio, <c>CashOnDelivery</c>, <c>Transfer</c> o <c>PayInStore</c>, prendido en la tienda y
/// compatible con el método de envío.</param>
/// <param name="UpdateProfile">Reemplaza el perfil guardado del comprador de la sesión con los bloques del pedido, después del commit.</param>
/// <param name="DeliveryMethod"><c>HomeDelivery</c> o <c>StorePickup</c>; ausente = <c>HomeDelivery</c> (el storefront anterior no lo manda).
/// Con <c>StorePickup</c> el bloque <c>Shipping</c> va en <c>null</c>.</param>
/// <param name="PickupPointId">El punto de recogida, obligatorio con <c>StorePickup</c>.</param>
public sealed record PublicOrderRequestBody(
    Guid ClientRequestId,
    string TurnstileToken,
    string? Currency,
    PublicBillingInput Billing,
    PublicShippingInput? Shipping,
    string? Note,
    bool AcceptsDataPolicy,
    IReadOnlyList<PublicCartLineRequest> Lines,
    PublicBuyerSignupInput? CreateAccount = null,
    bool UpdateProfile = false,
    string? PaymentMethod = null,
    string? DeliveryMethod = null,
    Guid? PickupPointId = null);

/// <summary>La copia del punto que quedó en el pedido, para la confirmación (BFF): no hay que buscarlo en la tienda.</summary>
public sealed record PublicReceiptPickupPointDto(string Name, string Address, string CityName, string Schedule);

/// <param name="Number">El número del pedido, con el formato de numeración del tenant.</param>
/// <param name="PaymentMethod">El método usado, por nombre: la confirmación no tiene que recordar lo que mandó (BFF).</param>
/// <param name="Transfer">La cuenta para pagar; <c>null</c> salvo con <c>Transfer</c>.</param>
/// <param name="BuyerSessionRejected"><c>true</c> sólo si se pidió <c>updateProfile</c> y la sesión no sirve: el BFF borra la cookie.</param>
/// <param name="PickupPoint">Dónde recoger; <c>null</c> con envío a domicilio.</param>
public sealed record PublicOrderRequestReceiptDto(
    Guid Id,
    string Number,
    decimal Total,
    string Currency,
    string PaymentMethod,
    PublicTransferDto? Transfer,
    bool BuyerSessionRejected = false,
    PublicReceiptPickupPointDto? PickupPoint = null);

/// <param name="VisitorIp">La IP que declaró el storefront con su clave; es la del consentimiento, nunca la del par directo.</param>
/// <param name="BuyerSessionToken">El token crudo del header de sesión de comprador: con una sesión válida la cuenta queda en el pedido,
/// y con <c>updateProfile</c> además se reemplaza su perfil.</param>
public sealed record SubmitOrderRequestCommand(
    string Host, string VisitorIp, PublicOrderRequestBody Body, string? BuyerSessionToken = null)
    : ICommand<(PublicOrderRequestReceiptDto Receipt, bool Created)>;

/// <summary>
/// La forma del cuerpo, con los límites de la tienda pública. Los nombres de propiedad son los de FluentValidation
/// (<c>Billing.Email</c>), que es la clave del mapa <c>errors</c>. Los desajustes de carril de ciudad (ids para otro país, nombre para
/// Colombia) no se juzgan acá: son <c>city_invalid</c> en el manejador. Acá sólo se rechaza un bloque sin ciudad alguna o con una pareja
/// de ids a medias.
/// </summary>
public sealed class PublicOrderRequestBodyValidator : AbstractValidator<PublicOrderRequestBody>
{
    public const int TokenMaxLength = 2048;

    public const int PhoneMaxLength = 32;

    public const int AddressMaxLength = 200;

    // La nota viaja a Notes del pedido; el tope es el mismo de las notas de un pedido de la tienda.
    public const int NoteMaxLength = 1000;

    // Copia de BuyerPasswordRules (Store no ve Buyers); BuyerParityTests (Bootstrapper.UnitTests) las ata.
    public const int BuyerPasswordMinLength = 10;

    public const int BuyerPasswordMaxLength = 128;

    public PublicOrderRequestBodyValidator()
    {
        RuleFor(body => body.ClientRequestId).NotEqual(Guid.Empty);
        RuleFor(body => body.TurnstileToken).NotEmpty().MaximumLength(TokenMaxLength);
        RuleFor(body => body.Note).MaximumLength(NoteMaxLength);

        RuleFor(body => body.Billing).NotNull();
        RuleFor(body => body.Billing).SetValidator(new BillingValidator()).When(body => body.Billing is not null);
        RuleFor(body => body.Shipping!).SetValidator(new ShippingValidator()).When(body => body.Shipping is not null);
        RuleFor(body => body.Shipping)
            .Null()
            .When(body => StoreEnumNames.TryParse(body.DeliveryMethod, out StoreDeliveryMethod method) && method == StoreDeliveryMethod.StorePickup)
            .WithMessage("Al recoger en tienda no se envía dirección de entrega.");

        RuleFor(body => body.Lines)
            .NotNull()
            .Must(lines => lines is null || (lines.Count >= 1 && lines.Count <= QuotePublicCartValidator.MaxLines))
            .WithMessage($"El carrito lleva de 1 a {QuotePublicCartValidator.MaxLines} líneas.");
        RuleForEach(body => body.Lines)
            .Must(line => line is { VariantId: var id } && id != Guid.Empty)
            .WithMessage("Cada línea necesita su variante.")
            .Must(line => line is { Quantity: >= 1 and <= QuotePublicCartValidator.MaxQuantity })
            .WithMessage($"La cantidad va de 1 a {QuotePublicCartValidator.MaxQuantity}.");

        // La contraseña se juzga con el resto del cuerpo, antes de aceptar el pedido: es un error del formulario que se corrige.
        RuleFor(body => body.CreateAccount!).SetValidator(new CreateAccountValidator()).When(body => body.CreateAccount is not null);
        // La cuenta siempre tiene correo, así que pedirla sin él se rechaza aunque la tienda lo tenga opcional. Con el correo
        // obligatorio ya lo dice la regla del bloque: aquí no se repite el mensaje en la misma clave.
        RuleFor(body => body.Billing!.Email)
            .NotEmpty()
            .WithMessage("Para crear la cuenta necesitas un correo.")
            .When((body, context) => body.Billing is not null && body.CreateAccount is not null
                && context.RootContextData.ContainsKey(PublicOrderRequestValidation.EmailOptionalKey))
            .OverridePropertyName("Billing.Email");
        // D6: con sesión no hay cuenta que crear.
        RuleFor(body => body.CreateAccount)
            .Null()
            .When(body => body.UpdateProfile)
            .WithMessage("No se crea una cuenta con una sesión iniciada.");
    }

    private static bool CountryShape(string? code) => code is null || StoreCountry.IsShapeValid(code.Trim());

    private static bool HasCity(Guid? departmentId, Guid? cityId, string? cityName) =>
        departmentId.HasValue || cityId.HasValue || !string.IsNullOrWhiteSpace(cityName);

    // Con CO los dos ids van juntos y no vacíos; el resto (nombre para CO, ids para otro país) es city_invalid del manejador.
    private static bool ColombianIdsComplete(string? country, Guid? departmentId, Guid? cityId) =>
        !StoreCountry.IsColombia(country?.Trim() ?? string.Empty)
        || (departmentId.HasValue == cityId.HasValue && departmentId != Guid.Empty && cityId != Guid.Empty);

    private sealed class BillingValidator : AbstractValidator<PublicBillingInput>
    {
        public BillingValidator()
        {
            RuleFor(b => b.Name).NotEmpty().MaximumLength(StoreRequestBilling.NameMaxLength);
            // Sin contexto el documento es obligatorio; con la tienda en opcional, sólo cuando viene una de las dos mitades.
            RuleFor(b => b.IdentificationType)
                .NotEmpty()
                .When((b, context) => PublicOrderRequestValidation.DocumentDemanded(b.IdentificationType, b.IdentificationNumber, context));
            RuleFor(b => b.IdentificationType)
                .Must(DocumentTypesByCountry.IsKnown)
                .WithMessage("El tipo de documento no es válido.")
                .When(b => !string.IsNullOrWhiteSpace(b.IdentificationType));
            // Cadena aparte para no callar la regla del código conocido; sólo corre con país de forma válida.
            RuleFor(b => b.IdentificationType)
                .Must((b, type) => DocumentTypesByCountry.IsAllowed(type, b.Country!))
                .WithMessage("El tipo de documento no es válido para el país.")
                .When(b => DocumentTypesByCountry.IsKnown(b.IdentificationType) && !string.IsNullOrWhiteSpace(b.Country) && CountryShape(b.Country));
            RuleFor(b => b.IdentificationNumber)
                .NotEmpty()
                .When((b, context) => PublicOrderRequestValidation.DocumentDemanded(b.IdentificationType, b.IdentificationNumber, context));
            RuleFor(b => b.IdentificationNumber).MaximumLength(StoreRequestBilling.IdentificationNumberMaxLength);
            // NIT, CC y CE solo llevan dígitos. Corre con un tipo conocido y un número no vacío (que falte lo dice la regla de
            // arriba); marca IdentificationNumber para que el 422 lleve el mapa errors con la clave del input.
            RuleFor(b => b.IdentificationNumber)
                .Must((b, number) => DocumentNumberFormat.IsValidFor(b.IdentificationType, number))
                .WithMessage(DocumentNumberFormat.NumericTypesMessage)
                .When(b => DocumentTypesByCountry.IsKnown(b.IdentificationType) && !string.IsNullOrWhiteSpace(b.IdentificationNumber));
            RuleFor(b => b.Phone).NotEmpty().MaximumLength(PhoneMaxLength);
            // Sin contexto el correo es obligatorio: así valida la paridad con el perfil de «Mi cuenta» y toda tienda sin el ajuste.
            RuleFor(b => b.Email)
                .NotEmpty()
                .When((_, context) => !context.RootContextData.ContainsKey(PublicOrderRequestValidation.EmailOptionalKey));
            // Cadena aparte: la forma se juzga siempre que venga algo, sea obligatorio u opcional.
            RuleFor(b => b.Email)
                .MaximumLength(StoreRequestBilling.EmailMaxLength)
                .EmailAddress()
                .When(b => !string.IsNullOrWhiteSpace(b.Email));
            RuleFor(b => b.Address).NotEmpty().MaximumLength(AddressMaxLength);
            RuleFor(b => b.Country).NotEmpty().Must(CountryShape).WithMessage("El país debe ser un código de 2 letras.");
            RuleFor(b => b.CityName).MaximumLength(StorePlace.NameMaxLength);
            RuleFor(b => b.CityName)
                .Must((b, name) => HasCity(b.DepartmentId, b.CityId, name))
                .WithMessage("La ciudad es obligatoria.");
            RuleFor(b => b.CityId)
                .Must((b, id) => ColombianIdsComplete(b.Country, b.DepartmentId, id))
                .WithMessage("En Colombia el departamento y la ciudad van juntos.");
        }
    }

    private sealed class CreateAccountValidator : AbstractValidator<PublicBuyerSignupInput>
    {
        public CreateAccountValidator()
        {
            // Una sola regla, como BuyerPasswordRules: vacía, corta y larga dan un único error.
            RuleFor(input => input.Password)
                .Must(password => password is { Length: >= BuyerPasswordMinLength and <= BuyerPasswordMaxLength })
                .WithMessage($"La contraseña debe tener entre {BuyerPasswordMinLength} y {BuyerPasswordMaxLength} caracteres.");
            RuleFor(input => input.AcceptsDataPolicy)
                .Equal(true)
                .WithMessage("Para crear la cuenta hay que aceptar la política de datos.");
        }
    }

    private sealed class ShippingValidator : AbstractValidator<PublicShippingInput>
    {
        public ShippingValidator()
        {
            RuleFor(s => s.RecipientName).MaximumLength(StoreRequestShipping.RecipientNameMaxLength);
            RuleFor(s => s.Phone).NotEmpty().MaximumLength(PhoneMaxLength);
            RuleFor(s => s.Address).NotEmpty().MaximumLength(AddressMaxLength);
            RuleFor(s => s.Country).NotEmpty().Must(CountryShape).WithMessage("El país debe ser un código de 2 letras.");
            RuleFor(s => s.CityName).MaximumLength(StorePlace.NameMaxLength);
            RuleFor(s => s.CityName)
                .Must((s, name) => HasCity(s.DepartmentId, s.CityId, name))
                .WithMessage("La ciudad es obligatoria.");
            RuleFor(s => s.CityId)
                .Must((s, id) => ColombianIdsComplete(s.Country, s.DepartmentId, id))
                .WithMessage("En Colombia el departamento y la ciudad van juntos.");
        }
    }
}

/// <summary>Valida el cuerpo del checkout con los campos que la tienda tiene opcionales, que el validador no conoce.</summary>
public static class PublicOrderRequestValidation
{
    /// <summary>La clave de <c>RootContextData</c> que vuelve opcional el correo.</summary>
    public const string EmailOptionalKey = "CheckoutEmailOptional";

    /// <summary>La clave de <c>RootContextData</c> que vuelve opcional el documento (el tipo y el número juntos).</summary>
    public const string DocumentOptionalKey = "CheckoutDocumentOptional";

    // Sin contexto, o con una de las dos mitades presente, el par se exige: así el error sale en la mitad que falta.
    internal static bool DocumentDemanded(string? type, string? number, IValidationContext context) =>
        !context.RootContextData.ContainsKey(DocumentOptionalKey)
        || !string.IsNullOrWhiteSpace(type)
        || !string.IsNullOrWhiteSpace(number);

    public static async Task ValidateAsync(
        IValidator<PublicOrderRequestBody> validator,
        PublicOrderRequestBody body,
        StoreCheckoutFields fields,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(validator);
        ArgumentNullException.ThrowIfNull(fields);
        var context = ValidationContext<PublicOrderRequestBody>.CreateWithOptions(body, options => options.ThrowOnFailures());
        if (!fields.EmailRequired)
        {
            context.RootContextData[EmailOptionalKey] = true;
        }

        if (!fields.DocumentRequired)
        {
            context.RootContextData[DocumentOptionalKey] = true;
        }

        await validator.ValidateAsync(context, cancellationToken);
    }
}

/// <summary>
/// El checkout de la tienda crea el pedido real (spec 2026-11-09 §4.3). Todo lo que puede rechazar va antes de la primera escritura: lo
/// barato y local primero, Cloudflare sólo con el formulario válido. No hay una transacción que cubra Store, Customers y Quotations: un
/// cliente o una dirección creados antes de una falla al crear el pedido se quedan, y el reintento los reutiliza por documento y por
/// contenido (R1). Store escribe una sola vez, después del pedido.
/// </summary>
public sealed partial class SubmitOrderRequestHandler(
    StorefrontResolver resolver,
    IStoreGeography geography,
    IStorePhoneNormalizer phones,
    ICaptchaVerifier captcha,
    PublicCartPricing pricing,
    IStoreOrders orders,
    IStoreMemberDirectory members,
    IStoreCustomerDirectory customers,
    IStoreOrderConsents consents,
    IStoreUnitOfWork unitOfWork,
    IStoreAuditPublisher auditPublisher,
    IClock clock,
    StoreOptions options,
    IValidator<PublicOrderRequestBody> validator,
    IStoreBuyerAccounts buyers,
    IStoreOutbox outbox,
    IStoreBillingAccounts billingAccounts,
    IStoreFreightTaxRate freightTaxRate,
    ILogger<SubmitOrderRequestHandler> logger)
    : ICommandHandler<SubmitOrderRequestCommand, (PublicOrderRequestReceiptDto Receipt, bool Created)>
{
    private const string PaymentMethodUnavailableMessage = "Elige un método de pago disponible en la tienda.";

    private static readonly TimeSpan CapWindow = TimeSpan.FromHours(24);

    public async Task<(PublicOrderRequestReceiptDto Receipt, bool Created)> HandleAsync(
        SubmitOrderRequestCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var body = command.Body;

        var (store, tenant) = await resolver.ResolveAsync(command.Host, cancellationToken);
        await PublicOrderRequestValidation.ValidateAsync(validator, body, store.CheckoutFields, cancellationToken);
        var currency = StorefrontResolver.RequireCurrency(store, body.Currency);
        if (!body.AcceptsDataPolicy)
        {
            throw new StoreDomainException(StoreErrorCodes.ConsentRequired, "The data policy must be accepted.");
        }

        var deliveryMethod = RequireDeliveryMethod(store, body.DeliveryMethod);
        var paymentMethod = RequirePaymentMethod(store, body.PaymentMethod);
        EnsurePaymentFitsDelivery(deliveryMethod, paymentMethod);

        // Un reintento del mismo checkout devuelve el pedido que ya salió, en su propia moneda aunque éste nombre otra: sin captcha,
        // sin cliente, sin cuenta ni perfil (buyerSessionRejected queda en false).
        if (await orders.FindExistingAsync(store.TenantId, body.ClientRequestId, cancellationToken) is { } existing)
        {
            return (await ReceiptAsync(store.TenantId, existing, paymentMethod, cancellationToken), false);
        }

        // Después del reintento: un pedido ya creado se devuelve aunque su punto se haya desactivado.
        var isStorePickup = deliveryMethod == StoreDeliveryMethod.StorePickup;
        var pickupPoint = isStorePickup ? RequirePickupPoint(store, body.PickupPointId) : null;

        var billingPlace = await BuildPlaceAsync(
            store, body.Billing.Country, body.Billing.DepartmentId, body.Billing.CityId, body.Billing.CityName, cancellationToken);
        var shippingPlace = body.Shipping is null
            ? null
            : await BuildPlaceAsync(
                store, body.Shipping.Country, body.Shipping.DepartmentId, body.Shipping.CityId, body.Shipping.CityName, cancellationToken);

        // Cada teléfono, con el país de su propio bloque. Los bloques se arman ya: su validación de dominio también va antes del captcha.
        var billing = new StoreRequestBilling(
            body.Billing.Name,
            body.Billing.IdentificationType,
            body.Billing.IdentificationNumber,
            body.Billing.Phone,
            RequirePhone(body.Billing.Phone, billingPlace.Country),
            body.Billing.Email,
            body.Billing.Address,
            billingPlace);
        var shipping = body.Shipping is null || shippingPlace is null
            ? null
            : new StoreRequestShipping(
                body.Shipping.RecipientName,
                body.Shipping.Phone,
                RequirePhone(body.Shipping.Phone, shippingPlace.Country),
                body.Shipping.Address,
                shippingPlace);

        var hostname = command.Host.Trim().ToLowerInvariant();
        if (!await captcha.VerifyAsync(body.TurnstileToken.Trim(), command.VisitorIp, hostname, cancellationToken))
        {
            throw new StoreDomainException(StoreErrorCodes.CaptchaInvalid, "The captcha was not passed.");
        }

        // El tope cuenta los pedidos de la tienda en la ventana, anulados incluidos: un pedido basura anulado igual se recibió.
        var now = clock.UtcNow;
        if (await orders.CountCreatedSinceAsync(store.TenantId, now - CapWindow, cancellationToken) >= options.DailyRequestCap)
        {
            throw new RequestRateLimitedException(
                StoreErrorCodes.DailyCap, "The store reached its daily limit of orders.", retryAfter: null);
        }

        // Guarda defensiva: RequireCurrency ya exige una moneda que la tienda vende, y toda moneda vendida lleva su cuenta.
        var account = store.BillingAccountFor(currency)
            ?? throw new StoreDomainException(
                StoreErrorCodes.CurrencyNotInStore, "The currency is no longer one the store sells.");
        // Guarda defensiva: los ajustes no dejan prender la transferencia con una moneda sin banco o sin número.
        if (paymentMethod == StorePaymentMethod.Transfer
            && (string.IsNullOrWhiteSpace(account.BankName) || string.IsNullOrWhiteSpace(account.AccountNumber)))
        {
            throw PaymentMethodUnavailable();
        }

        var freight = isStorePickup ? null : await RequireFreightAsync(store, currency, cancellationToken);

        // La cotización sólo decide si se sigue: el pedido se precia de nuevo en Quotations con el cliente real.
        var (quote, unavailable, _) = await pricing.PriceWithOriginsAsync(
            store.TenantId, currency, store.PricingMode, body.Lines, cancellationToken, nameUnavailable: false);
        if (unavailable.Count > 0 || quote.Lines.Count == 0)
        {
            throw new StoreDomainException(StoreErrorCodes.LineUnavailable, "A line of the cart cannot be sold.");
        }

        // El único costo de la cuenta en el request: el hash, antes de escribir nada, para que la contraseña en claro nunca se persista
        // (D7). Lo que falle acá sólo se registra y el pedido sigue sin alta.
        var signup = PrepareSignup(body, hostname, store.Name ?? tenant.DisplayName, command.VisitorIp);

        var advisor = await ResolveAdvisorAsync(store, cancellationToken);
        var customer = await ResolveCustomerAsync(store.TenantId, billing, cancellationToken);
        await EnsureAddressesAsync(store.TenantId, customer, billing, shipping, cancellationToken);
        var buyerAccountId = await ResolveBuyerAccountAsync(
            hostname, command.BuyerSessionToken, body.Billing.Email, cancellationToken);

        var (cashOnDelivery, orderPaymentMethod) = StoreOrderPaymentTerms.For(paymentMethod);
        var draft = new StoreOrderDraft(
            store.TenantId,
            body.ClientRequestId,
            customer.Id,
            advisor,
            store.PricingMode == StorePricingMode.RetailOnly,
            account,
            StoreCheckoutParties.BillingParty(billing),
            StoreCheckoutParties.ShippingParty(billing, shipping),
            customer.VatSurplus,
            quote.Lines.Select(line => new StoreOrderLineInput(line.VariantId, line.Quantity)).ToList(),
            body.Note,
            buyerAccountId,
            cashOnDelivery,
            orderPaymentMethod,
            freight,
            isStorePickup,
            pickupPoint is null
                ? null
                : new StoreOrderPickupPoint(pickupPoint.Name, pickupPoint.Address, pickupPoint.CityName, pickupPoint.Schedule));
        StoreOrderCreated order;
        try
        {
            order = await orders.CreateAsync(draft, cancellationToken);
        }
        catch (StoreDomainException exception) when (exception.CustomerUnavailable)
        {
            // Una fusión ganó entre resolver al cliente y guardar el pedido. Se resuelve otra vez y se intenta una sola vez más: un
            // segundo rechazo sale como cualquier otro.
            LogCustomerUnavailableRetry(logger, customer.Id, store.TenantId);
            var current = await ResolveCustomerAsync(store.TenantId, billing, cancellationToken);
            await EnsureAddressesAsync(store.TenantId, current, billing, shipping, cancellationToken);
            order = await orders.CreateAsync(
                draft with { ClientId = current.Id, BillingVatSurplus = current.VatSurplus }, cancellationToken);
        }

        if (order.AlreadyExisted)
        {
            // Otro envío con el mismo id ganó la carrera de la clave: ése ya escribió su consentimiento, su auditoría y su alta.
            return (await ReceiptAsync(store.TenantId, order, paymentMethod, cancellationToken), false);
        }

        var consent = new StoreConsent(now, command.VisitorIp, store.DataPolicyUrl, store.DataPolicySetAt);
        await RecordAfterOrderAsync(store, order, body, consent, signup, now, cancellationToken);

        var receipt = await ReceiptAsync(store.TenantId, order, paymentMethod, cancellationToken);
        if (body.UpdateProfile)
        {
            receipt = receipt with
            {
                BuyerSessionRejected = await ProfileUpdateRejectedAsync(
                    hostname, command.BuyerSessionToken, body, isStorePickup, order.OrderId),
            };
        }

        return (receipt, true);
    }

    // Precio 0 es envío gratis y no necesita tasa. Con precio, la tasa pudo desactivarse después de guardar los ajustes: el
    // pedido no se crea, y antes de tocar al cliente.
    private async Task<StoreOrderFreight> RequireFreightAsync(
        OnlineStore store, string currency, CancellationToken cancellationToken)
    {
        var price = store.ShippingPriceFor(currency)!.Value;
        if (price == 0m)
        {
            return new StoreOrderFreight(0m, 0);
        }

        var percentage = await freightTaxRate.FindActivePercentageAsync(store.TenantId, cancellationToken)
            ?? throw new StoreDomainException(
                StoreErrorCodes.ShippingUnavailable, "El envío no está disponible en este momento. Intenta más tarde.");
        return new StoreOrderFreight(price, percentage);
    }

    // El asesor configurado si sigue activo; si no, el owner del tenant, que no se puede quitar ni suspender mientras lo sea (D2).
    private async Task<Guid> ResolveAdvisorAsync(OnlineStore store, CancellationToken cancellationToken)
    {
        if (store.AdvisorMembershipId is { } configured)
        {
            if (await members.IsActiveMemberAsync(store.TenantId, configured, cancellationToken))
            {
                return configured;
            }

            LogAdvisorFallback(logger, configured, store.TenantId);
        }

        return await members.FindOwnerMembershipIdAsync(store.TenantId, cancellationToken);
    }

    // §4.5: por documento; el teléfono no decide. Sin documento (la tienda lo tiene opcional) va directo a un incompleto. Con él,
    // existente se usa (y se completa si está incompleto, sin pisar nada); inexistente se
    // crea completo. Si Customers no lo da completo, o el documento es de un cliente inactivo o fusionado (D8), se crea un incompleto
    // sin documento y el pedido sigue: el asesor lo fusiona después.
    private async Task<StoreCustomerRef> ResolveCustomerAsync(Guid tenantId, StoreRequestBilling billing, CancellationToken cancellationToken)
    {
        // Sin documento (spec 2026-12-14) no hay a quién buscar, ni se busca por correo o teléfono: un incompleto que el asesor fusiona.
        if (!billing.HasDocument)
        {
            LogCustomerCreatedWithoutDocument(logger, tenantId);
            return await customers.CreateIncompleteAsync(
                tenantId, billing.Name, billing.Phone, billing.Email, billing.Place.Country, cancellationToken);
        }

        var data = StoreCheckoutParties.BillingData(billing, classificationId: null);
        var found = await customers.FindByDocumentAsync(tenantId, billing.IdentificationType, billing.IdentificationNumber, cancellationToken);
        if (found is not null)
        {
            return await CompleteIfIncompleteAsync(tenantId, found, data, cancellationToken);
        }

        var creation = await customers.CreateAsync(tenantId, actorUserId: null, data, cancellationToken);
        switch (creation.Outcome)
        {
            case StoreCustomerCreationOutcome.Created:
                return creation.Customer!;
            case StoreCustomerCreationOutcome.ExistingByDocument:
                // Otra alta ganó el documento entre la búsqueda y ésta: se usa ese cliente, completándolo si hace falta.
                return await CompleteIfIncompleteAsync(tenantId, creation.Customer!, data, cancellationToken);
            default:
                LogCustomerCreatedIncomplete(logger, tenantId, creation.Outcome);
                return await customers.CreateIncompleteAsync(
                    tenantId, billing.Name, billing.Phone, billing.Email, billing.Place.Country, cancellationToken);
        }
    }

    private async Task<StoreCustomerRef> CompleteIfIncompleteAsync(
        Guid tenantId, StoreCustomerRef customer, StoreNewCustomer data, CancellationToken cancellationToken) =>
        customer.IsComplete
            ? customer
            : await customers.CompleteAsync(tenantId, actorUserId: null, customer.Id, data, cancellationToken);

    // Idempotente y nunca pisa. A un incompleto Customers no le deja tocar la libreta: se registra y el pedido sigue, porque la
    // dirección de envío ya viaja en la parte Shipping del pedido.
    private async Task EnsureAddressesAsync(
        Guid tenantId,
        StoreCustomerRef customer,
        StoreRequestBilling billing,
        StoreRequestShipping? shipping,
        CancellationToken cancellationToken)
    {
        var outcomes = await customers.EnsureAddressesAsync(
            tenantId, customer.Id, StoreCheckoutParties.AddressInputs(billing, shipping), cancellationToken);
        if (outcomes.Contains(StoreAddressOutcome.Skipped))
        {
            LogAddressesSkipped(logger, customer.Id, tenantId);
        }
    }

    // La única escritura de Store, en un solo guardado: consentimiento (D9), auditoría anónima y, si se pidió, el alta de la cuenta. Si
    // falla después de que Quotations confirmó, el pedido queda sin esto y el reintento no lo repone (R4, R6).
    private async Task RecordAfterOrderAsync(
        OnlineStore store,
        StoreOrderCreated order,
        PublicOrderRequestBody body,
        StoreConsent consent,
        PendingSignup? signup,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        consents.Add(StoreOrderConsent.Create(order.OrderId, store.TenantId, consent));
        auditPublisher.PublishAnonymous(
            store.TenantId,
            StoreAuditActions.OrderCreated,
            StoreAuditActions.Resources.Order,
            order.OrderId.ToString(),
            now);
        if (signup is not null)
        {
            outbox.Add(
                StoreIntegrationEvents.BuyerSignupRequested,
                new StoreBuyerSignupRequestedPayload(
                    order.OrderId,
                    store.TenantId,
                    body.ClientRequestId,
                    signup.StoreHost,
                    signup.StoreName,
                    signup.VisitorIp,
                    signup.Email,
                    signup.PasswordHash,
                    body.Billing,
                    body.Shipping),
                now);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
    }

    private PendingSignup? PrepareSignup(PublicOrderRequestBody body, string storeHost, string storeName, string visitorIp)
    {
        if (body.CreateAccount is null)
        {
            return null;
        }

        // La misma normalización que la cuenta (BuyerEmail): un email que no la pasa no da de alta nada, y el pedido sigue.
        if (!StoreBuyerSignup.TryNormalizeEmail(body.Billing.Email, out var email))
        {
            LogSignupSkippedInvalidEmail(logger);
            return null;
        }

        try
        {
            return new PendingSignup(storeHost, storeName, visitorIp, email, buyers.HashPassword(body.CreateAccount.Password));
        }
        catch (Exception exception)
        {
            LogSignupHashFailed(logger, exception.GetType().Name);
            return null;
        }
    }

    // Pedidos del comprador §4.2(1): con sesión, la cuenta va en el pedido. Se mira siempre, no sólo con updateProfile, y antes de
    // crearlo. Una sesión que no sirve no marca el recibo (eso sigue siendo cosa de updateProfile). Sin una sesión que resuelva, va la
    // cuenta verificada del correo de facturación (spec 2026-11-15 §3.1); la sesión gana siempre, aunque el correo sea de otra cuenta.
    // Sin correo (spec 2026-12-14) no hay cuenta que buscar. Una falla de Buyers sólo se registra: la cuenta nunca hace fallar el pedido.
    private async Task<Guid?> ResolveBuyerAccountAsync(
        string storeHost, string? sessionToken, string? billingEmail, CancellationToken cancellationToken)
    {
        return await ResolveSessionAccountAsync(storeHost, sessionToken, cancellationToken)
            ?? (string.IsNullOrWhiteSpace(billingEmail) ? null : await FindVerifiedAccountAsync(billingEmail, cancellationToken));
    }

    private async Task<Guid?> ResolveSessionAccountAsync(string storeHost, string? sessionToken, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(sessionToken))
        {
            return null;
        }

        try
        {
            return await buyers.ResolveAccountIdAsync(storeHost, sessionToken, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogBuyerAccountLookupFailed(logger, exception.GetType().Name);
            return null;
        }
    }

    private async Task<Guid?> FindVerifiedAccountAsync(string billingEmail, CancellationToken cancellationToken)
    {
        try
        {
            return await buyers.FindVerifiedAccountIdAsync(billingEmail, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogBuyerEmailLookupFailed(logger, exception.GetType().Name);
            return null;
        }
    }

    // Después de guardar: el pedido ya está aceptado y nada de esto lo cambia. Sólo una sesión que no sirve marca el recibo; un error
    // se registra (sin email ni token) y el recibo queda intacto.
    private async Task<bool> ProfileUpdateRejectedAsync(
        string storeHost, string? sessionToken, PublicOrderRequestBody body, bool isStorePickup, Guid orderId)
    {
        try
        {
            // Sin el token del request: el pedido ya existe y un corte del visitante no debe dejar el perfil a medias.
            if (await buyers.ReplaceProfileAsync(
                storeHost, sessionToken, body.Billing, body.Shipping, keepSavedShipping: isStorePickup, CancellationToken.None))
            {
                return false;
            }

            LogProfileSessionRejected(logger, orderId);
            return true;
        }
        catch (Exception exception)
        {
            LogProfileUpdateFailed(logger, orderId, exception.GetType().Name);
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Store advisor {MembershipId} of tenant {TenantId} is no longer active; the store order goes to the owner.")]
    private static partial void LogAdvisorFallback(ILogger logger, Guid membershipId, Guid tenantId);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Store checkout created an incomplete customer in tenant {TenantId}: the complete profile gave outcome {Outcome}.")]
    private static partial void LogCustomerCreatedIncomplete(ILogger logger, Guid tenantId, StoreCustomerCreationOutcome outcome);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Store checkout created an incomplete customer in tenant {TenantId}: the order has no document.")]
    private static partial void LogCustomerCreatedWithoutDocument(ILogger logger, Guid tenantId);

    // Antes del pedido no hay id de pedido: se registra el cliente, que es lo que el asesor revisa.
    [LoggerMessage(Level = LogLevel.Information,
        Message = "Store checkout skipped the address book of incomplete customer {CustomerId} in tenant {TenantId}; the order carries the addresses.")]
    private static partial void LogAddressesSkipped(ILogger logger, Guid customerId, Guid tenantId);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Store checkout customer {CustomerId} of tenant {TenantId} became unavailable before the order was saved; resolving again.")]
    private static partial void LogCustomerUnavailableRetry(ILogger logger, Guid customerId, Guid tenantId);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Store order {OrderId} asked to update the buyer profile with a session that is not valid on its store; it was ignored.")]
    private static partial void LogProfileSessionRejected(ILogger logger, Guid orderId);

    [LoggerMessage(Level = LogLevel.Error,
        Message = "Updating the buyer profile after store order {OrderId} failed with {ExceptionType}; the order stands.")]
    private static partial void LogProfileUpdateFailed(ILogger logger, Guid orderId, string exceptionType);

    // Sólo el tipo de la excepción: ni el token ni el mensaje, que podría arrastrarlo.
    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Resolving the buyer account of the checkout session failed with {ExceptionType}; the order goes out as a guest order.")]
    private static partial void LogBuyerAccountLookupFailed(ILogger logger, string exceptionType);

    // Sólo el tipo de la excepción: ni el correo ni el mensaje, que podría arrastrarlo.
    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Looking up the verified buyer account of the billing email failed with {ExceptionType}; the order goes out as a guest order.")]
    private static partial void LogBuyerEmailLookupFailed(ILogger logger, string exceptionType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Checkout buyer signup skipped: the billing email does not normalize.")]
    private static partial void LogSignupSkippedInvalidEmail(ILogger logger);

    // Sólo el tipo de la excepción: el mensaje de un hasher ajeno no se loguea por si arrastra la entrada.
    [LoggerMessage(Level = LogLevel.Error, Message = "Checkout buyer signup skipped: hashing the password failed with {ExceptionType}.")]
    private static partial void LogSignupHashFailed(ILogger logger, string exceptionType);

    private async Task<StorePlace> BuildPlaceAsync(
        OnlineStore store, string country, Guid? departmentId, Guid? cityId, string? cityName, CancellationToken cancellationToken)
    {
        var code = StoreCountry.Normalize(country);
        if (!store.SellsTo(code))
        {
            throw new StoreDomainException(StoreErrorCodes.CountryNotSold, "The store does not sell to that country.");
        }

        if (!StoreCountry.IsColombia(code))
        {
            if (departmentId is not null || cityId is not null)
            {
                throw new StoreDomainException(StoreErrorCodes.CityInvalid, "Outside Colombia the city is written, with no ids.");
            }

            return new StorePlace(code, null, null, null, cityName ?? string.Empty);
        }

        if (!string.IsNullOrWhiteSpace(cityName) || departmentId is null || cityId is null)
        {
            throw new StoreDomainException(StoreErrorCodes.CityInvalid, "A Colombian address carries department and city ids.");
        }

        var city = await geography.FindCityAsync(cityId.Value, cancellationToken);
        if (city is null || city.DepartmentId != departmentId.Value)
        {
            throw new StoreDomainException(StoreErrorCodes.CityInvalid, "The city does not belong to the department.");
        }

        return new StorePlace(code, city.DepartmentId, city.DepartmentName, city.CityId, city.CityName);
    }

    private string RequirePhone(string phone, string country) =>
        phones.ToE164(phone.Trim(), country)
        ?? throw new StoreDomainException(StoreErrorCodes.PhoneInvalid, "The phone does not normalize in the country of its block.");

    // Ausente = envío a domicilio: el storefront anterior no manda el campo.
    private static StoreDeliveryMethod RequireDeliveryMethod(OnlineStore store, string? deliveryMethod)
    {
        var method = StoreDeliveryMethod.HomeDelivery;
        if (deliveryMethod is not null && !StoreEnumNames.TryParse(deliveryMethod, out method))
        {
            throw DeliveryFieldError(
                StoreErrorCodes.DeliveryMethodUnavailable, "deliveryMethod", "Elige un método de envío disponible en la tienda.");
        }

        return store.DeliveryMethods.Accepts(method)
            ? method
            : throw DeliveryFieldError(
                StoreErrorCodes.DeliveryMethodUnavailable, "deliveryMethod", "Elige un método de envío disponible en la tienda.");
    }

    private static void EnsurePaymentFitsDelivery(StoreDeliveryMethod delivery, StorePaymentMethod payment)
    {
        if (!StoreDeliveryPaymentRules.Allows(delivery, payment))
        {
            throw DeliveryFieldError(
                StoreErrorCodes.PaymentMethodNotAllowed, "paymentMethod", "Ese método de pago no aplica para el método de envío elegido.");
        }
    }

    private static StorePickupPoint RequirePickupPoint(OnlineStore store, Guid? pickupPointId) =>
        (pickupPointId is { } id ? store.ActivePickupPoint(id) : null)
        ?? throw DeliveryFieldError(
            StoreErrorCodes.PickupPointUnavailable, "pickupPointId", "Elige un punto de recogida disponible.");

    private static StoreDomainException DeliveryFieldError(string code, string field, string message) =>
        new(code, message, new Dictionary<string, string[]>(StringComparer.Ordinal) { [field] = [message] });

    private static StorePaymentMethod RequirePaymentMethod(OnlineStore store, string? paymentMethod) =>
        StoreEnumNames.TryParse(paymentMethod, out StorePaymentMethod method) && store.PaymentMethods.Accepts(method)
            ? method
            : throw PaymentMethodUnavailable();

    private static StoreDomainException PaymentMethodUnavailable() =>
        new(
            StoreErrorCodes.PaymentMethodUnavailable,
            PaymentMethodUnavailableMessage,
            new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["paymentMethod"] = [PaymentMethodUnavailableMessage],
            });

    // El método sale del pedido, como la moneda: el reenvío responde lo que se guardó. Sólo si el pedido no se reconoce (anterior a
    // los métodos de pago, o editado por el asesor entre los dos envíos) vale el que pidió este cuerpo. La cuenta es la congelada en
    // el pedido, nunca la vigente de la tienda.
    private async Task<PublicOrderRequestReceiptDto> ReceiptAsync(
        Guid tenantId, StoreOrderCreated order, StorePaymentMethod requested, CancellationToken cancellationToken)
    {
        var payment = order.Payment;
        var method = StoreOrderPaymentTerms.TryRecognize(payment.CashOnDelivery, payment.PaymentMethod, out var recognized)
            ? recognized
            : requested;

        PublicTransferDto? transfer = null;
        if (method == StorePaymentMethod.Transfer
            && payment is { BillingCompanyId: { } companyId, BankName: { } bankName, AccountNumber: { } accountNumber })
        {
            var holderName = await billingAccounts.FindCompanyNameAsync(tenantId, companyId, cancellationToken) ?? string.Empty;
            transfer = new PublicTransferDto(bankName, accountNumber, holderName, order.Total, order.Currency);
        }

        // La copia del pedido, nunca el punto de los ajustes.
        var pickupPoint = order.PickupPoint is { } copy
            ? new PublicReceiptPickupPointDto(copy.Name, copy.Address, copy.CityName, copy.Schedule)
            : null;

        return new PublicOrderRequestReceiptDto(
            order.OrderId, order.OrderNumber, order.Total, order.Currency, method.ToString(), transfer,
            PickupPoint: pickupPoint);
    }

    // Lo que el alta necesita, calculado antes de escribir. Nunca la contraseña en claro.
    private sealed record PendingSignup(string StoreHost, string StoreName, string VisitorIp, string Email, string PasswordHash);
}
