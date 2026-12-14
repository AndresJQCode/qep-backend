namespace Modules.Store.Domain;

/// <summary>Todos los códigos <c>store.*</c> del contrato HTTP; el status lo decide el manejador central por tipo de excepción.</summary>
public static class StoreErrorCodes
{
    // Los 422 de forma viajan con el código genérico del resto de la API.
    public const string ValidationFailed = "validation.failed";

    public const string SlugTaken = "store.settings.slug_taken";
    public const string SlugInvalid = "store.settings.slug_invalid";
    public const string SlugReserved = "store.settings.slug_reserved";
    public const string ColorInvalid = "store.settings.color_invalid";
    public const string UrlInvalid = "store.settings.url_invalid";
    public const string CurrencyInvalid = "store.settings.currency_invalid";
    public const string CurrencyDuplicate = "store.settings.currency_duplicate";
    public const string CurrencyMismatch = "store.settings.currency_mismatch";
    public const string PrimaryCurrencyInvalid = "store.settings.primary_currency_invalid";
    public const string CategoryNotFound = "store.settings.category_not_found";
    // Spec 2026-12-05: un código por versión del banner, para que el backoffice marque el campo que corresponde.
    public const string DesktopBannerInvalid = "store.settings.desktop_banner_invalid";
    public const string MobileBannerInvalid = "store.settings.mobile_banner_invalid";
    public const string IconInvalid = "store.settings.icon_invalid";
    public const string SalesCountryInvalid = "store.settings.sales_country_invalid";
    public const string SalesCountryDuplicate = "store.settings.sales_country_duplicate";
    public const string SlugRequired = "store.settings.slug_required";
    public const string CurrencyRequired = "store.settings.currency_required";
    public const string SalesCountryRequired = "store.settings.sales_country_required";
    public const string AdvisorNotFound = "store.settings.advisor_not_found";
    public const string PaymentMethodRequired = "store.settings.payment_method_required";
    public const string TransferAccountMissing = "store.settings.transfer_account_missing";
    public const string ShippingPriceInvalid = "store.settings.shipping_price_invalid";
    public const string FreightTaxRateMissing = "store.settings.freight_tax_rate_missing";
    public const string DeliveryMethodRequired = "store.settings.delivery_method_required";
    public const string PickupPointRequired = "store.settings.pickup_point_required";

    // Es el literal del contrato aprobado, aunque el resto del checkout usa el prefijo store.order_request.*.
    public const string PaymentMethodUnavailable = "store.order.payment_method_unavailable";

    // Del checkout con envío o recogida, con el prefijo del contrato como PaymentMethodUnavailable.
    public const string DeliveryMethodUnavailable = "store.order.delivery_method_unavailable";
    public const string PickupPointUnavailable = "store.order.pickup_point_unavailable";
    public const string PaymentMethodNotAllowed = "store.order.payment_method_not_allowed";

    // La tasa de IVA del flete se desactivó después de guardar los precios: el pedido no se puede armar.
    public const string ShippingUnavailable = "store.order.shipping_unavailable";

    public const string PublicClientUnauthorized = "store.public.client_unauthorized";
    public const string PublicVisitorIpRequired = "store.public.visitor_ip_required";
    public const string PublicNotFound = "store.public.not_found";
    public const string PublicProductNotFound = "store.public.product_not_found";
    public const string PublicCurrencyInvalid = "store.public.currency_invalid";
    public const string PublicDepartmentNotFound = "store.public.department_not_found";

    // El checkout público conserva el prefijo store.order_request.*: es el contrato que ya consume el storefront.
    public const string CurrencyNotInStore = "store.order_request.currency_not_in_store";
    public const string ConsentRequired = "store.order_request.consent_required";
    public const string CaptchaInvalid = "store.order_request.captcha_invalid";
    public const string CountryNotSold = "store.order_request.country_not_sold";
    public const string CityInvalid = "store.order_request.city_invalid";
    public const string DocumentTypeNotAllowed = "store.order_request.document_type_not_allowed";
    public const string IdentificationNumberNotNumeric = "store.order_request.identification_number_not_numeric";
    public const string PhoneInvalid = "store.order_request.phone_invalid";
    public const string LineUnavailable = "store.order_request.line_unavailable";
    public const string DailyCap = "store.order_request.daily_cap";

    public const string CaptchaUnavailable = "store.captcha.unavailable";

    public static string For(StorePublishBlocker blocker) => blocker switch
    {
        StorePublishBlocker.SlugRequired => SlugRequired,
        StorePublishBlocker.CurrencyRequired => CurrencyRequired,
        StorePublishBlocker.SalesCountryRequired => SalesCountryRequired,
        _ => throw new ArgumentOutOfRangeException(nameof(blocker)),
    };
}
