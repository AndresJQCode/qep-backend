namespace Modules.Coordinadora.Domain;

/// <summary>Lo que la pantalla de configuración guarda de una vez (spec 2026-11-21 §5.2). <paramref name="DefaultPackage"/> es nulo
/// mientras nadie lo configure.</summary>
public sealed record CoordinadoraSettingsInput(
    string? SenderName,
    string? SenderAddress,
    string? SenderPhone,
    Guid? SenderCityId,
    string? AccountCode,
    string? ProductCode,
    int? ServiceLevel,
    string? Div,
    CoordinadoraPackage? DefaultPackage,
    int PackagingType,
    decimal DeclaredValueMinimum,
    bool CollectOnDelivery,
    string? LabelId);

/// <summary>
/// Spec 2026-11-21 §5.2: la configuración de la conexión de Coordinadora, una fila por conexión (PK <see cref="ConnectionId"/>): el
/// remitente (origen del despacho), la cuenta y el producto de Coordinadora, el paquete por defecto y los interruptores. Nace vacía al
/// primer acceso. <b>Toda escritura sube <see cref="Version"/></b>, que es el <c>If-Match</c> del <c>PUT</c> y el token de concurrencia
/// de la fila. Nunca guarda una credencial: esas son de la conexión de Integrations.
/// </summary>
public sealed class CoordinadoraSettings
{
    public const int NameMaxLength = 120;
    public const int AddressMaxLength = 200;
    public const int PhoneMaxLength = 30;
    public const int CodeMaxLength = 20;
    public const int LabelIdMaxLength = 50;

    /// <summary>
    /// La lista cerrada de niveles de servicio (<c>nivel_servicio</c>) que acepta el <c>PUT</c>: <c>1</c>, <c>22</c> y <c>26</c>.
    /// Salen del desplegable que el owner pegó el 2026-12-17, no de la documentación de Coordinadora; los nombres
    /// los pone el frontend y el backend no los devuelve. Es la única fuente: el dominio (<see cref="Update"/>) y el validador la comparten.
    /// </summary>
    public static readonly IReadOnlyList<int> AllowedServiceLevels = [1, 22, 26];

    /// <summary>El mensaje del 422 por un nivel fuera de <see cref="AllowedServiceLevels"/>. Es el mismo texto en el dominio y en el validador:
    /// la lista y su forma de mostrarse viven aquí y en ningún otro lado.</summary>
    public static string ServiceLevelNotAllowedMessage { get; } =
        $"'serviceLevel' must be one of {string.Join(", ", AllowedServiceLevels)}.";

    /// <summary><c>ubl</c>: <c>0</c> automática, <c>1</c> mercancía (spec §3).</summary>
    public const int PackagingAutomatic = 0;
    public const int PackagingGoods = 1;

    /// <summary>El único <c>codigo_producto</c> que Coordinadora acepta con <c>ubl</c> automática («El codigo de producto para la ubl cero
    /// debe de ser cero», 2026-12-17). Exacto: <c>"00"</c> no cuenta mientras no se verifique con Coordinadora.</summary>
    public const string AutomaticPackagingProductCode = "0";

    private CoordinadoraSettings()
    {
    }

    /// <summary>PK; la conexión de Integrations es una referencia blanda (otro módulo, sin FK).</summary>
    public Guid ConnectionId { get; private set; }

    public Guid TenantId { get; private set; }

    public string? SenderName { get; private set; }

    public string? SenderAddress { get; private set; }

    public string? SenderPhone { get; private set; }

    /// <summary>La ciudad de origen (Geography), referencia blanda. Viaja a Coordinadora como DIVIPOLA + <c>000</c>.</summary>
    public Guid? SenderCityId { get; private set; }

    /// <summary><c>codigo_cuenta</c> / <c>cuenta</c>.</summary>
    public string? AccountCode { get; private set; }

    /// <summary><c>codigo_producto</c> / <c>producto</c>.</summary>
    public string? ProductCode { get; private set; }

    /// <summary><c>nivel_servicio</c>.</summary>
    public int? ServiceLevel { get; private set; }

    /// <summary><c>div</c>: el acuerdo mercantil; vacío si no hay.</summary>
    public string? Div { get; private set; }

    public int? DefaultHeightCm { get; private set; }

    public int? DefaultWidthCm { get; private set; }

    public int? DefaultLengthCm { get; private set; }

    public decimal? DefaultWeightKg { get; private set; }

    /// <summary><c>ubl</c>. Default <see cref="PackagingAutomatic"/>.</summary>
    public int PackagingType { get; private set; }

    /// <summary>El piso del <c>valor_declarado</c>, en pesos. Default 0.</summary>
    public decimal DeclaredValueMinimum { get; private set; }

    /// <summary>Pedir recaudo cuando el pedido es contraentrega. <b>Falso de fábrica</b> [decisión del diseño]: un recaudo es una
    /// obligación financiera y no hay cuenta de pruebas.</summary>
    public bool CollectOnDelivery { get; private set; }

    /// <summary>El <c>id_rotulo</c> de <c>Guias.imprimirRotulos</c> (texto numérico): depende de la cuenta de Coordinadora y no tiene valor por defecto.
    /// Opcional para generar la guía; hace falta para imprimir el rótulo en vivo (spec 2026-12-17). Antes se llamó <c>LabelFormat</c> (cuando era el
    /// <c>formato_impresion</c> del SOAP): la columna <c>label_format</c> y el JSON <c>labelFormat</c> conservan ese nombre (spec 2026-12-17 deuda, D-3).</summary>
    public string? LabelId { get; private set; }

    /// <summary>Concurrencia optimista e <c>If-Match</c>. Una configuración nueva vale 0; cada escritura sube uno.</summary>
    public long Version { get; private set; }

    /// <summary>El paquete por defecto, o <c>null</c> si falta alguna de sus cuatro medidas.</summary>
    public CoordinadoraPackage? DefaultPackage =>
        DefaultHeightCm is { } height && DefaultWidthCm is { } width && DefaultLengthCm is { } length && DefaultWeightKg is { } weight
            ? new CoordinadoraPackage(height, width, length, weight, 1)
            : null;

    public static CoordinadoraSettings Create(Guid connectionId, Guid tenantId) =>
        new()
        {
            ConnectionId = connectionId,
            TenantId = tenantId,
            PackagingType = PackagingAutomatic,
            DeclaredValueMinimum = 0m,
            CollectOnDelivery = false,
            Version = 0,
        };

    /// <summary>Reemplaza la configuración entera (el <c>PUT</c> manda todo) y sube la versión. Los largos y los rangos son los de las
    /// columnas: un valor que no cabe es <c>coordinadora.settings.value_invalid</c> (los validadores lo frenan antes con el campo).</summary>
    public void Update(CoordinadoraSettingsInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        SenderName = Text(input.SenderName, NameMaxLength, "senderName");
        SenderAddress = Text(input.SenderAddress, AddressMaxLength, "senderAddress");
        SenderPhone = Text(input.SenderPhone, PhoneMaxLength, "senderPhone");
        SenderCityId = input.SenderCityId;
        AccountCode = Text(input.AccountCode, CodeMaxLength, "accountCode");
        ProductCode = Text(input.ProductCode, CodeMaxLength, "productCode");
        if (!IsAllowedServiceLevel(input.ServiceLevel))
        {
            throw new CoordinadoraDomainException(CoordinadoraErrorCodes.SettingsServiceLevelNotAllowed, ServiceLevelNotAllowedMessage);
        }

        ServiceLevel = input.ServiceLevel;
        Div = Text(input.Div, CodeMaxLength, "div");
        if (input.DefaultPackage is { } package)
        {
            // El paquete ya viene validado por CoordinadoraPackage.Create; se vuelve a pasar por ahí por si alguien construyó el record a mano.
            var valid = CoordinadoraPackage.Create(package.HeightCm, package.WidthCm, package.LengthCm, package.WeightKg, 1);
            (DefaultHeightCm, DefaultWidthCm, DefaultLengthCm, DefaultWeightKg) = (valid.HeightCm, valid.WidthCm, valid.LengthCm, valid.WeightKg);
        }
        else
        {
            (DefaultHeightCm, DefaultWidthCm, DefaultLengthCm, DefaultWeightKg) = (null, null, null, null);
        }

        if (input.PackagingType is not (PackagingAutomatic or PackagingGoods))
        {
            throw Invalid("packagingType", "must be 0 (automatic) or 1 (goods)");
        }

        if (!ProductCodeFitsPackaging(input.PackagingType, input.ProductCode))
        {
            throw new CoordinadoraDomainException(
                CoordinadoraErrorCodes.SettingsProductCodeMustBeZero,
                $"The Coordinadora setting 'productCode' must be '{AutomaticPackagingProductCode}' when 'packagingType' is {PackagingAutomatic} (automatic).");
        }

        PackagingType = input.PackagingType;
        if (input.DeclaredValueMinimum < 0 || input.DeclaredValueMinimum != decimal.Truncate(input.DeclaredValueMinimum))
        {
            throw Invalid("declaredValueMinimum", "must be zero or a positive whole amount in pesos");
        }

        DeclaredValueMinimum = input.DeclaredValueMinimum;
        CollectOnDelivery = input.CollectOnDelivery;
        LabelId = Text(input.LabelId, LabelIdMaxLength, "labelFormat");
        Version++;
    }

    /// <summary>
    /// El <c>id_rotulo</c> para imprimir: sólo dígitos. Un valor vacío, o uno que no es el número del rótulo (p. ej. <c>PDF</c>, de cuando el campo era
    /// el <c>formato_impresion</c>), es <c>coordinadora.settings.value_invalid</c> y no se llama a Coordinadora. El valor guardado no se reescribe ni
    /// se devuelve en el mensaje. El «sólo dígitos» sale de la única evidencia del contrato (<c>"58"</c>): si aparece un <c>id_rotulo</c> con letras, se ensancha.
    /// </summary>
    public string LabelIdForPrinting()
    {
        var id = LabelId?.Trim();
        return !string.IsNullOrEmpty(id) && id.All(char.IsAsciiDigit)
            ? id
            : throw Invalid("labelFormat", "must be the number of the label (id_rotulo) of the Coordinadora account to print the label");
    }

    /// <summary>Los códigos de lo que falta para generar una guía (spec §5.3): <c>sender_incomplete</c> (algún campo del remitente o de la
    /// cuenta) y <c>package_defaults_missing</c>. Que la ciudad del remitente exista y la atienda Coordinadora lo decide Application, que
    /// es quien ve Geography.</summary>
    public IReadOnlyList<string> MissingForShipping()
    {
        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(SenderName)
            || string.IsNullOrWhiteSpace(SenderAddress)
            || string.IsNullOrWhiteSpace(SenderPhone)
            || SenderCityId is null
            || string.IsNullOrWhiteSpace(AccountCode)
            || string.IsNullOrWhiteSpace(ProductCode)
            || ServiceLevel is null)
        {
            missing.Add(CoordinadoraSettingsReadiness.SenderIncomplete);
        }

        if (DefaultPackage is null)
        {
            missing.Add(CoordinadoraSettingsReadiness.PackageDefaultsMissing);
        }

        return missing;
    }

    /// <summary>La regla del nivel de servicio, compartida por el dominio y el validador: sin nivel (nulo, la configuración queda incompleta) o uno de
    /// <see cref="AllowedServiceLevels"/>. Sólo se aplica al guardar: una fila anterior con otro nivel se lee y se manda tal cual.</summary>
    public static bool IsAllowedServiceLevel(int? serviceLevel) => serviceLevel is null || AllowedServiceLevels.Contains(serviceLevel.Value);

    /// <summary>La regla de la combinación, compartida por el dominio y el validador. Con <see cref="PackagingAutomatic"/> un código de producto
    /// presente (no nulo ni en blanco) tiene que ser <see cref="AutomaticPackagingProductCode"/> tras recortarlo. Con cualquier otro tipo de
    /// empaque (incluido uno inválido, que ya rechaza su propia regla) o sin código, no hay restricción.</summary>
    public static bool ProductCodeFitsPackaging(int packagingType, string? productCode)
    {
        if (packagingType != PackagingAutomatic)
        {
            return true;
        }

        var trimmed = productCode?.Trim();
        return string.IsNullOrEmpty(trimmed) || string.Equals(trimmed, AutomaticPackagingProductCode, StringComparison.Ordinal);
    }

    private static string? Text(string? value, int maxLength, string field)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        return trimmed.Length <= maxLength ? trimmed : throw Invalid(field, $"cannot exceed {maxLength} characters");
    }

    private static CoordinadoraDomainException Invalid(string field, string rule) =>
        new(CoordinadoraErrorCodes.SettingsValueInvalid, $"The Coordinadora setting '{field}' {rule}.");
}

/// <summary>Los códigos de <see cref="CoordinadoraSettings.MissingForShipping"/>. Son contrato con la pantalla.</summary>
public static class CoordinadoraSettingsReadiness
{
    public const string SenderIncomplete = "sender_incomplete";
    public const string PackageDefaultsMissing = "package_defaults_missing";
}
