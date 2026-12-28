using BuildingBlocks.Application;
using BuildingBlocks.Domain.Identification;
using FluentValidation;
using FluentValidation.Results;
using Modules.Customers.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Customers.Application;

/// <summary>
/// La carga de un Excel de clientes. Lleva el nombre, el tamano y el contenido: a diferencia del
/// slice original (`CLI-01`, que dejaba el procesamiento fuera de alcance a proposito), esta es la
/// Fase 5 y el contenido si se lee — <see cref="Content"/> es el stream que abre el endpoint sobre
/// el <c>IFormFile</c> subido, y el handler lo consume por completo antes de que el request
/// termine.
/// </summary>
public sealed record ImportCustomersCommand(
    Guid TenantId,
    string FileName,
    long SizeInBytes,
    Stream Content) : ICommand<ImportCustomersResponse>;

/// <summary>
/// Las reglas de una fila del Excel de importacion. Texto crudo entrando, a diferencia de
/// <c>CustomerWriteRules</c> (que valida un comando ya tipado con <c>CityId</c>/
/// <c>ClassificationId</c> como <see cref="Guid"/>): una fila de Excel trae "Antioquia"/"Medellin"/
/// "Mayorista" como texto, y esas cadenas no son campos que este validador pueda resolver — solo
/// puede comprobar que no esten vacias. Resolverlas contra la base (¿existe el departamento? ¿la
/// ciudad, dentro de ese departamento? ¿la clasificacion, en este tenant?) es trabajo de
/// <c>ImportCustomersHandler</c>, no de este validador.
///
/// Publico y no <c>internal</c> como <c>CustomerWriteRules</c>: a diferencia de esa, esta SI se
/// resuelve directo desde el contenedor de DI como <c>IValidator&lt;ExcelCustomerRow&gt;</c> en el
/// handler, y no solo se incluye desde otro validador publico.
/// </summary>
public sealed class ExcelCustomerRowRules : AbstractValidator<ExcelCustomerRow>
{
    private static readonly string[] SiNoValues = ["SI", "NO"];

    /// <summary>
    /// La importación es colombiana: ofrece y acepta sólo los códigos de <c>CO</c>, aunque Customers ya conozca
    /// los diez. Un NIF, un NIE o un documento de Costa Rica se da de alta a mano, donde se ve el país.
    /// </summary>
    public static IReadOnlyList<string> IdentificationTypes => DocumentTypesByCountry.AllowedFor("CO");

    /// <summary>La fila que apunta a un cliente que ya existe: vacío es «no se envía»; medio par sigue siendo un error.</summary>
    public static ExcelCustomerRowRules ForExistingCustomer { get; } =
        new(new CustomerFieldPolicy(new FieldRequirement(false, false), new FieldRequirement(false, false)));

    /// <summary>Sin politica del tenant rige la de siempre: documento y ciudad obligatorios.</summary>
    public ExcelCustomerRowRules() : this(CustomerFieldPolicy.Default)
    {
    }

    public ExcelCustomerRowRules(CustomerFieldPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var documentRequired = policy.Document.OnCustomerSave;
        var cityRequired = policy.City.OnCustomerSave;

        // Opcional a proposito: vacio significa "esta fila crea un cliente", salvo que su telefono sea de uno que ya existe
        // (tarjeta 846); con un valor, "esta fila actualiza el cliente con ese CUC" (ImportCustomersHandler resuelve cual).
        // El resto de las reglas de esta clase NO se condicionan por Cuc — una fila de
        // actualizacion tiene que traer el registro completo igual que el PUT de un cliente,
        // porque Customer.Update reemplaza todo lo que no viene.
        RuleFor(row => row.Cuc)
            .Must(value => value!.Trim().Length >= Customer.CucSuffixLength)
                .WithErrorCode("customers.import.row.cuc_invalid")
                .WithMessage(
                    $"The Cuc must be at least {Customer.CucSuffixLength} characters.")
            .When(row => !string.IsNullOrWhiteSpace(row.Cuc));

        RuleFor(row => row.Name)
            .NotEmpty()
                .WithErrorCode("customers.import.row.name_required")
                .WithMessage("The customer name is required.")
            .MaximumLength(Customer.NameMaxLength)
                .WithErrorCode("customers.import.row.name_too_long")
                .WithMessage($"The customer name cannot exceed {Customer.NameMaxLength} characters.");

        // Se mide como el dominio, recortada (Customer.NormalizeBusinessName): con MaximumLength se rechazarían espacios
        // sobrantes que hoy entran. Sin esta regla, la fila lanzaba en el dominio y tumbaba el archivo.
        RuleFor(row => row.BusinessName)
            .Must(value => value!.Trim().Length <= Customer.NameMaxLength)
                .WithErrorCode("customers.import.row.business_name_too_long")
                .WithMessage($"The customer business name cannot exceed {Customer.NameMaxLength} characters.")
            .When(row => !string.IsNullOrWhiteSpace(row.BusinessName));

        // Dos RuleFor separados y no uno encadenado (NotEmpty().Must().When(...)): el When() de
        // FluentValidation, sin ApplyConditionTo.AllValidators explicito, puede terminar
        // gobernando el chequeo completo de la propiedad segun como se encadene, no solo el
        // validador al que sigue textualmente — el defecto que encontro
        // ExcelCustomerRowRulesTests.AMissingIdentificationTypeFailsWithTheRequiredCodeAndNotTheFormatCode
        // (RED: con el tipo vacio, el resultado daba valido). Dos reglas independientes, cada una
        // con su propio When() cuando lo necesita, no dejan ambiguedad de alcance.
        // El documento es un par (tipo, numero). Ambos vacios solo se rechaza si la politica del tenant lo pide al
        // guardar; la mitad de un par nunca pasa. Tipo sin numero conserva identification_number_required (Ruling P2);
        // numero sin tipo es identification_incomplete, reportado sobre el tipo, que es la celda que falta.
        RuleFor(row => row.IdentificationType)
            .Must(_ => false)
            .WithErrorCode("customers.import.row.identification_type_required")
            .WithMessage("The identification type is required.")
            .When(row => !IsUpdate(row) && documentRequired && IsBlank(row.IdentificationType) && IsBlank(row.IdentificationNumber));

        RuleFor(row => row.IdentificationType)
            .Must(_ => false)
            .WithErrorCode("customers.import.row.identification_incomplete")
            .WithMessage("The identification needs both its type and its number.")
            .When(row => IsBlank(row.IdentificationType) && !IsBlank(row.IdentificationNumber));

        RuleFor(row => row.IdentificationType)
            .Must(IsSupportedIdentificationType)
            .WithErrorCode("customers.import.row.identification_type_invalid")
            .WithMessage(
                $"The identification type must be one of " +
                $"{Join(IdentificationTypes)}.")
            .When(row => !IsBlank(row.IdentificationType));

        RuleFor(row => row.IdentificationNumber)
            .Must(_ => false)
                .WithErrorCode("customers.import.row.identification_number_required")
                .WithMessage("The identification number is required.")
            .When(row => IsBlank(row.IdentificationNumber) &&
                (!IsBlank(row.IdentificationType) || (!IsUpdate(row) && documentRequired)));

        RuleFor(row => row.IdentificationNumber)
            .MaximumLength(CustomerIdentification.NumberMaxLength)
                .WithErrorCode("customers.import.row.identification_number_too_long")
                .WithMessage(
                    "The identification number cannot exceed " +
                    $"{CustomerIdentification.NumberMaxLength} characters.");

        // NIT, CC y CE solo llevan digitos (con punto, guion y espacio). Regla aparte de las anteriores, por lo mismo
        // que arriba: corre solo con el tipo reconocido y el numero presente, y no tapa la causa de otro rechazo.
        RuleFor(row => row.IdentificationNumber)
            .Must(_ => false)
                .WithErrorCode("customers.import.row.identification_number_not_numeric")
                .WithMessage(DocumentNumberFormat.NumericTypesMessage)
            .When(row => IsSupportedIdentificationType(row.IdentificationType)
                && !IsBlank(row.IdentificationNumber)
                && !DocumentNumberFormat.IsValidFor(row.IdentificationType, row.IdentificationNumber));

        // El telefono es obligatorio (CustomerContactInfo). Se rechaza como fila, con su codigo,
        // por la misma razon que la direccion: si llegara vacio al dominio, la
        // CustomersDomainException reventaria a mitad del archivo y se llevaria el lote entero.
        RuleFor(row => row.Phone)
            .NotEmpty()
                .WithErrorCode("customers.import.row.phone_required")
                .WithMessage("The phone is required.")
            .MaximumLength(CustomerContactInfo.PhoneMaxLength)
                .WithErrorCode("customers.import.row.phone_too_long")
                .WithMessage($"The phone cannot exceed {CustomerContactInfo.PhoneMaxLength} characters.");

        // La celda es el domicilio del cliente (Customer.Address, CustomerContactInfo.AddressMaxLength) y es
        // opcional, igual que en el formulario de alta (CustomerWriteRules): el dominio acepta la calle vacia
        // (CustomerContactInfo.NormalizeAddress la vuelve null) y sin ella el cliente nace sin libreta
        // (CustomerMapping.ToFirstAddress). Una lista de contactos con solo nombre y celular tiene que entrar.
        // Solo se limita el largo, y se rechaza como fila para no reventar el lote a mitad del archivo.
        RuleFor(row => row.Address)
            .MaximumLength(CustomerContactInfo.AddressMaxLength)
                .WithErrorCode("customers.import.row.address_too_long")
                .WithMessage(
                    $"The address cannot exceed {CustomerContactInfo.AddressMaxLength} characters.");

        // El correo es opcional, igual que en el formulario (CustomerContactInfo): una celda vacia
        // no rechaza la fila; si viene, tiene que ser una direccion, con la misma comprobacion del dominio.
        RuleFor(row => row.Email)
            .MaximumLength(CustomerContactInfo.EmailMaxLength)
                .WithErrorCode("customers.import.row.email_too_long")
                .WithMessage($"The email cannot exceed {CustomerContactInfo.EmailMaxLength} characters.")
            .Must(value => CustomerContactInfo.IsPlausibleEmail(value!.Trim()))
                .WithErrorCode("customers.import.row.email_invalid")
                .WithMessage("The email is not a valid address.")
            .When(row => !string.IsNullOrWhiteSpace(row.Email));

        // Solo "no vacio" aca: si el departamento y la ciudad existen, y si la ciudad pertenece a
        // ese departamento, lo resuelve el handler contra Geography — este validador no tiene
        // acceso a la base ni la necesita para esto.
        // En una fila de actualizacion (Cuc lleno) las celdas vacias significan "no se envia" y conservan lo guardado,
        // asi que "vacio los dos" nunca se exige ahi; las mitades de un par si siguen fallando.
        // Departamento y ciudad viajan como par (G9): los dos vacios solo se rechazan si la politica pide la ciudad al
        // guardar; uno sin el otro siempre conserva su codigo.
        RuleFor(row => row.Department)
            .Must(_ => false)
                .WithErrorCode("customers.import.row.department_required")
                .WithMessage("The department is required.")
            .When(row => IsBlank(row.Department) && (!IsBlank(row.City) || (!IsUpdate(row) && cityRequired)));

        RuleFor(row => row.City)
            .Must(_ => false)
                .WithErrorCode("customers.import.row.city_required")
                .WithMessage("The city is required.")
            .When(row => IsBlank(row.City) && (!IsBlank(row.Department) || (!IsUpdate(row) && cityRequired)));

        // La celda «Etiquetas» (spec 2026-11-17) se lee con ExcelTagCell, la misma lectura del handler: cada nombre con el largo
        // de una etiqueta, y nunca más de las que un cliente puede tener. Lo que depende de la base (las que el cliente ya tiene,
        // el tope del tenant) lo decide el handler, también como error de fila.
        // La celda que no cabe ni se parte: la regla del largo va aparte y las otras dos corren sólo si cabe.
        RuleFor(row => row.Tags)
            .Must(_ => false)
                .WithErrorCode("customers.import.row.tag_limit_per_customer")
                .WithMessage($"The tags cell cannot exceed {ExcelTagCell.MaxLength} characters.")
            .When(row => !TagCellFits(row));

        RuleFor(row => row.Tags)
            .Must(cell => ExcelTagCell.Parse(cell).All(name => name.Length <= Tag.NameMaxLength))
                .WithErrorCode("customers.import.row.tag_name_too_long")
                .WithMessage($"A tag name cannot exceed {Tag.NameMaxLength} characters.")
            .Must(cell => ExcelTagCell.Parse(cell).Count <= CustomerTagAssignment.MaxPerCustomer)
                .WithErrorCode("customers.import.row.tag_limit_per_customer")
                .WithMessage($"A customer cannot have more than {CustomerTagAssignment.MaxPerCustomer} tags.")
            .When(TagCellFits);

        RuleFor(row => row.VatSurplus)
            .Must(BeSiOrNoOrEmpty)
                .WithErrorCode("customers.import.row.vat_surplus_invalid")
                .WithMessage("The 'Excedente Iva' column must be 'Si', 'No' or empty.");
    }

    private static bool IsUpdate(ExcelCustomerRow row) => !string.IsNullOrWhiteSpace(row.Cuc);

    private static bool TagCellFits(ExcelCustomerRow row) => row.Tags is null || row.Tags.Length <= ExcelTagCell.MaxLength;

    private static bool IsBlank(string? value) => string.IsNullOrWhiteSpace(value);

    private static bool IsSupportedIdentificationType(string? value) =>
        value is not null && IdentificationTypes.Contains(value.Trim(), StringComparer.OrdinalIgnoreCase);

    private static bool BeSiOrNoOrEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) || SiNoValues.Contains(value.Trim().ToUpperInvariant());

    private static string Join(IReadOnlyCollection<string> values) =>
        string.Join(", ", values.Order(StringComparer.Ordinal));
}

public sealed class ImportCustomersHandler(
    ICustomerRepository customerRepository,
    ICustomerCompanyDirectory companyDirectory,
    ICustomerTagRepository tags,
    IClientClassificationRepository classificationRepository,
    ICustomerGeographyLookup geographyLookup,
    ICustomerTaxRateLookup taxRateLookup,
    ICucGenerator cucGenerator,
    IExcelCustomerImporter excelImporter,
    ICustomersUnitOfWork unitOfWork,
    ICustomersAuditPublisher auditPublisher,
    IExecutionContext executionContext,
    IClock clock,
    ITenantDirectory tenantDirectory,
    IPhoneNumberNormalizer phoneNormalizer,
    CustomerImportLimits limits)
    : ICommandHandler<ImportCustomersCommand, ImportCustomersResponse>
{
    /// <summary>
    /// Las extensiones que el modal de importacion ya ofrece
    /// (<c>ACCEPTED_EXTENSIONS</c> en <c>import-customers-modal.tsx</c>).
    /// </summary>
    private static readonly string[] AcceptedExtensions = [".xlsx", ".xls"];

    /// <summary>
    /// 10 MB, el mismo tope que el frontend ya aplica antes de subir. Duplicarlo aca no es
    /// redundancia: la validacion del navegador la elige el llamador, y un cliente que no sea ese
    /// formulario puede mandar lo que quiera.
    /// </summary>
    private const long MaxSizeInBytes = 10 * 1024 * 1024;

    public async Task<ImportCustomersResponse> HandleAsync(
        ImportCustomersCommand command,
        CancellationToken cancellationToken)
    {
        CustomersAuthorization.EnsureAuthorized(
            executionContext, command.TenantId, CustomersPermissions.CustomerImport);

        var fileName = EnsureAcceptableFile(command.FileName, command.SizeInBytes);

        // Estructural, no de negocio: ¿el Excel tiene las once columnas esperadas? Un archivo
        // corrupto, protegido con contrasena, o que no es realmente un .xlsx tambien cae aca
        // (ClosedXmlCustomerImporter lo homogeneiza a "columnas no encontradas") — desde afuera es
        // indistinguible de una cabecera equivocada, y los dos son "el archivo no sirve".
        var parsed = excelImporter.Parse(command.Content, limits.MaxRows, cancellationToken);
        if (!parsed.HasExpectedColumns)
        {
            throw new CustomersDomainException(
                "customers.import.file_invalid",
                "The file does not have the expected columns. Download the template and try again.");
        }

        // Tarjeta gXTzsqKn, caso 3: la importación entera vive en una unidad de trabajo, así que el tope de filas se cobra antes de
        // validar nada (ni una sola consulta a la base). El tope viaja en el mensaje; el contrato es el código.
        if (parsed.ExceedsRowLimit)
        {
            throw new CustomersDomainException(
                "customers.import.too_many_rows",
                $"The file goes over the limit of {limits.MaxRows} data rows. If it has fewer, the sheet reaches past its data: delete the leftover rows or cells at the end of the sheet. Otherwise, split it into smaller files and try again.");
        }

        if (parsed.Rows.Count == 0)
        {
            throw new CustomersDomainException(
                "customers.import.file_empty_data",
                "The file has the expected columns but no data rows.");
        }

        // Antes de validar: una fila que apunta por teléfono a un cliente que ya existe no exige los datos del alta.
        var phoneMatches = await MatchPhonesAsync(command.TenantId, parsed.Rows, cancellationToken);
        var (candidates, errors) = await ValidateRowsAsync(command.TenantId, parsed.Rows, phoneMatches, cancellationToken);
        candidates = await ResolveCucTargetsAsync(
            command.TenantId, candidates, errors, cancellationToken);
        candidates = ResolvePhoneTargets(candidates, errors);
        candidates = await RemoveExistingIdentificationsAsync(
            command.TenantId, candidates, errors, cancellationToken);

        var now = clock.UtcNow;

        // Spec 2026-11-10 §4.8. Sin celdas de «Empresa» el camino es el de siempre: ni transacción ni bloqueos. Con ellas, todo lo
        // que sigue vive en una transacción que sólo se confirma al final: los bloqueos del vínculo duran lo que ella, y si algo
        // revienta a mitad no queda ninguna fila a medias.
        ICustomersTransaction? transaction = null;
        List<ImportedCustomerRow> imported;
        try
        {
            var companyNumbers = candidates
                .Select(candidate => candidate.CompanyNumber)
                .OfType<string>()
                // Más largo que un documento no es de nadie: ni se consulta (CompanyView lo rechaza como no encontrado).
                .Where(number => number.Length <= CustomerIdentification.NumberMaxLength)
                .Distinct()
                .ToArray();
            IReadOnlyDictionary<string, IReadOnlyList<CustomerId>> ownersByNumber =
                new Dictionary<string, IReadOnlyList<CustomerId>>();
            if (companyNumbers.Length > 0)
            {
                // Una sola consulta de ids para todo el archivo, antes de bloquear: dice a quién bloquear, no con qué se decide.
                ownersByNumber = await customerRepository.FindIdsByIdentificationNumberAsync(
                    command.TenantId, companyNumbers, cancellationToken);
                transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
                // Los mismos bloqueos que la acción de vincular (`SetCustomerCompanyHandler`), en un solo llamado y en orden de id:
                // los contactos y las empresas que este archivo toca. Todo lo que se lee de aquí en adelante ya los tiene.
                await customerRepository.LockForCompanyLinkAsync(
                    command.TenantId, LockIdsFor(candidates, ownersByNumber), cancellationToken);
            }

            // Orden: (1) leer de la base todo lo que se necesita para decidir, (2) decidir en memoria qué filas se escriben, (3)
            // escribir todos los clientes, (4) recién entonces vincular. Una fila sólo se escribe si todo lo suyo —incluida su
            // empresa— ya está decidido, así ninguna queda a medias.
            var facts = await LoadFactsAsync(command.TenantId, candidates, ownersByNumber, cancellationToken);
            var plan = PlanRows(candidates, facts, cancellationToken);
            errors.AddRange(plan.Errors);
            var written = await CreateOrUpdateCustomersAsync(
                command.TenantId, plan.Accepted, facts.Loaded, parsed.WithholdingColumns ?? CustomerImportColumns.WithholdingTypes,
                now, cancellationToken);
            imported = written.Imported;
            var companyChanged = ApplyCompanyLinks(plan.Links, written.CustomersByRow, now);
            var tagsCreated = ApplyTags(command.TenantId, plan.Tags, written.CustomersByRow, now);

            // Un solo evento por el import completo, no uno por cliente: mil clientes importados de
            // una vez no deben dejar mil filas en el outbox. Los conteos van en el resourceId porque
            // ICustomersAuditPublisher.Publish no tiene un campo propio para ellos y el resto del
            // modulo ya usa ese parametro para identificar "sobre que fue esta accion". Decisión del owner 2026-11-16: los
            // vínculos de empresa que cambian se cuentan aquí (companyChanged), sin un company_changed por contacto; un vínculo
            // repetido no cambia nada y no cuenta.
            auditPublisher.Publish(
                command.TenantId,
                executionContext.SubjectId,
                "customers.customer.imported",
                // El nombre del archivo es texto del usuario y resource_id es varchar(150): se recorta el nombre, y los conteos se conservan.
                AuditResourceIds.Fit(
                    fileName, $" (imported={imported.Count}, errors={errors.Count}, companyChanged={companyChanged}, tagsCreated={tagsCreated})"),
                "success",
                now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }
        }
        finally
        {
            if (transaction is not null)
            {
                await transaction.DisposeAsync();
            }
        }

        return new ImportCustomersResponse(
            fileName,
            now,
            StatusOf(imported.Count, errors.Count),
            parsed.Rows.Count,
            imported.Count,
            errors.Count,
            imported,
            errors.OrderBy(error => error.RowNumber).ToArray());
    }

    private static string StatusOf(int importedCount, int errorCount) => (importedCount, errorCount) switch
    {
        (_, 0) => "completed",
        (0, _) => "failed",
        _ => "completed_with_errors"
    };

    /// <summary>A quién apunta por su teléfono cada fila sin CUC, con una sola consulta para todo el archivo.</summary>
    private async Task<IReadOnlyDictionary<int, ExcelRowPhoneMatch>> MatchPhonesAsync(
        Guid tenantId, IReadOnlyList<ExcelCustomerRow> rows, CancellationToken cancellationToken)
    {
        var phonesByRow = ExcelCustomerPhoneMatcher.PhonesByRow(rows, phoneNormalizer);
        if (phonesByRow.Count == 0)
        {
            return new Dictionary<int, ExcelRowPhoneMatch>();
        }

        var owners = await customerRepository.FindActiveOwnersByPhoneE164Async(
            tenantId, phonesByRow.Values.Distinct().ToArray(), cancellationToken);
        return ExcelCustomerPhoneMatcher.Match(rows, phonesByRow, owners);
    }

    /// <summary>
    /// El primer paso de la fila: campos obligatorios/longitudes/formato con
    /// <see cref="ExcelCustomerRowRules"/>, resolver Departamento+Ciudad y Clasificacion contra la
    /// base, y el duplicado **dentro del archivo** — todo sin abortar en la primera fila mala.
    ///
    /// El chequeo de duplicados contra la base NO va aca: ese es un solo query batch sobre las
    /// filas que ya pasaron este paso (<see cref="RemoveExistingIdentificationsAsync"/>), no una
    /// consulta por fila.
    /// </summary>
    private async Task<(List<CandidateRow> Candidates, List<ImportRowError> Errors)> ValidateRowsAsync(
        Guid tenantId,
        IReadOnlyList<ExcelCustomerRow> rows,
        IReadOnlyDictionary<int, ExcelRowPhoneMatch> phoneMatches,
        CancellationToken cancellationToken)
    {
        var errors = new List<ImportRowError>();
        var candidates = new List<CandidateRow>();

        // Primera pasada: solo campos, sin tocar la base. Separa las filas con formato valido de
        // las que no, sin abortar el archivo por una fila mala.
        // La politica del tenant se lee una sola vez por archivo, no por fila.
        var settings = await tenantDirectory.GetRegionalSettingsAsync(new TenantId(tenantId), cancellationToken);
        var rowValidator = new ExcelCustomerRowRules(settings?.EffectiveCustomerFieldPolicy ?? CustomerFieldPolicy.Default);

        // Las tasas de retencion activas del tenant, una sola vez por archivo y solo si alguna fila trae el nombre de una.
        IReadOnlyList<CustomerTaxRateRef>? withholdingRates = null;

        var fieldValidRows = new List<ExcelCustomerRow>();
        foreach (var row in rows)
        {
            var validator = phoneMatches.ContainsKey(row.RowNumber) ? ExcelCustomerRowRules.ForExistingCustomer : rowValidator;
            var validation = validator.Validate(row);
            if (validation.IsValid)
            {
                fieldValidRows.Add(row);
            }
            else
            {
                errors.AddRange(ToRowErrors(validation, row));
            }
        }

        // El duplicado **dentro del archivo** es una decision que no necesita la base: dos filas
        // con la misma identificacion se distinguen solo mirando el archivo. Partition es pura
        // (ver ExcelCustomerRowDeduplicator) y se prueba unitariamente sin infraestructura.
        var (firstOccurrences, duplicates) = ExcelCustomerRowDeduplicator.Partition(fieldValidRows);
        errors.AddRange(duplicates.Select(row => new ImportRowError(
            row.RowNumber,
            "customers.import.row.duplicate_in_file",
            "Another row earlier in this file already uses this identification.",
            nameof(ExcelCustomerRow.IdentificationNumber),
            ToRowData(row))));

        // Segunda pasada, solo sobre las filas que ya pasaron campo y deduplicacion: resolver
        // Departamento+Ciudad y Clasificacion contra la base. Esta si necesita infraestructura, y
        // por eso queda separada de la particion pura de arriba.
        foreach (var row in firstOccurrences)
        {
            // Sin documento (politica relajada) la fila no lleva par; las reglas ya descartaron las mitades.
            var hasDocument = !string.IsNullOrWhiteSpace(row.IdentificationType)
                && !string.IsNullOrWhiteSpace(row.IdentificationNumber);
            IdentificationType? type = hasDocument ? IdentificationTypeParser.Parse(row.IdentificationType) : null;
            var number = hasDocument ? row.IdentificationNumber!.Trim() : null;

            // Departamento y ciudad vacios son una fila sin ciudad (las reglas ya exigieron el par completo).
            var hasCity = !string.IsNullOrWhiteSpace(row.Department) && !string.IsNullOrWhiteSpace(row.City);
            var city = hasCity
                ? await geographyLookup.FindCityByNameAsync(
                    row.Department!.Trim(), row.City!.Trim(), cancellationToken)
                : null;
            if (hasCity && city is null)
            {
                errors.Add(new ImportRowError(
                    row.RowNumber,
                    "customers.import.row.city_not_found",
                    "The city was not found in the given department.",
                    null,
                    ToRowData(row)));
                continue;
            }

            // Opcional desde la decision del 2026-10-19 (Customer.cs): vacia es "sin clasificacion",
            // pero un nombre dado que no existe sigue siendo un error de la fila.
            ClientClassification? classification = null;
            if (!string.IsNullOrWhiteSpace(row.Classification))
            {
                classification = await classificationRepository.FindByNameAsync(
                    tenantId, row.Classification.Trim(), cancellationToken);
            }

            if (classification is null && !string.IsNullOrWhiteSpace(row.Classification))
            {
                errors.Add(new ImportRowError(
                    row.RowNumber,
                    "customers.import.row.classification_not_found",
                    "The client classification was not found in this tenant.",
                    nameof(ExcelCustomerRow.Classification),
                    ToRowData(row)));
                continue;
            }

            var withholdingTaxRateIds = Array.Empty<Guid>();
            if (!string.IsNullOrWhiteSpace(row.Retefuente))
            {
                withholdingRates ??= await taxRateLookup.ListWithholdingAsync(tenantId, cancellationToken);
                var (resolvedIds, withholdingError) = ResolveWithholdings(row, withholdingRates);
                if (withholdingError is not null)
                {
                    errors.Add(withholdingError);
                    continue;
                }

                withholdingTaxRateIds = resolvedIds;
            }

            candidates.Add(new CandidateRow(
                row.RowNumber,
                string.IsNullOrWhiteSpace(row.Cuc) ? null : row.Cuc.Trim(),
                row.Name!.Trim(),
                // Vacia es "no es una empresa", no una cadena vacia -- lo mismo que hace el
                // formulario. El agregado lo vuelve a normalizar igual.
                string.IsNullOrWhiteSpace(row.BusinessName) ? null : row.BusinessName.Trim(),
                type,
                number,
                row.Phone,
                row.Email,
                row.Address,
                city,
                classification,
                ParseSiNo(row.VatSurplus),
                withholdingTaxRateIds,
                null,
                row,
                // Lo que exige un alta (la política del tenant más las reglas de fila), sobre la fila sola: decide si completa a
                // un cliente incompleto y qué errores salen si al final crea. Sin coincidencia por teléfono ya pasó esas reglas.
                phoneMatches.ContainsKey(row.RowNumber) ? ToRowErrors(rowValidator.Validate(row), row) : [],
                phoneMatches.GetValueOrDefault(row.RowNumber)));
        }

        return (candidates, errors);
    }

    /// <summary>
    /// Las tasas del cliente que una actualizacion no toca: las de un tipo cuya columna no vino en el archivo. Una tasa que
    /// el catalogo ya no tiene (borrada) no tiene tipo que comparar y tambien se conserva: la importacion no borra lo que
    /// no sabe leer. Con las dos columnas presentes no consulta el catalogo.
    /// </summary>
    private async Task<IReadOnlyList<Guid>> KeptWithholdingsAsync(
        Guid tenantId,
        Customer customer,
        IReadOnlyCollection<string> withholdingColumns,
        CancellationToken cancellationToken)
    {
        if (customer.WithholdingTaxRateIds.Count == 0
            || CustomerImportColumns.WithholdingTypes.All(withholdingColumns.Contains))
        {
            return [];
        }

        var rates = await taxRateLookup.FindManyAsync(tenantId, customer.WithholdingTaxRateIds, cancellationToken);
        return
        [
            .. customer.WithholdingTaxRateIds.Where(id =>
                !rates.TryGetValue(id, out var rate) || !withholdingColumns.Contains(rate.Type))
        ];
    }

    /// <summary>
    /// Resuelve las columnas por tipo (hoy sólo Retefuente: la ReteICA ya no es del cliente, spec ReteICA por empresa A3) al
    /// id de la tasa del catalogo, por nombre y sin importar mayusculas. Una celda vacia no asigna tasa. Un nombre que no es una tasa activa de ese tipo es un error de la fila,
    /// con la columna como campo; el resultado pasa por las mismas reglas que el alta por API
    /// (<see cref="CustomerWithholdingRules"/>), asi el Excel no se salta ningun invariante.
    /// </summary>
    private static (Guid[] Ids, ImportRowError? Error) ResolveWithholdings(
        ExcelCustomerRow row, IReadOnlyList<CustomerTaxRateRef> activeWithholdingRates)
    {
        (string Type, string? Cell, string Field)[] columns =
        [
            (CustomerImportColumns.Retefuente, row.Retefuente, nameof(ExcelCustomerRow.Retefuente)),
        ];

        var chosen = new Dictionary<Guid, CustomerTaxRateRef>();
        foreach (var (type, cell, field) in columns)
        {
            if (string.IsNullOrWhiteSpace(cell))
            {
                continue;
            }

            // Dos paises pueden llamar igual a sus tasas; la importacion es colombiana, asi que gana la de CO.
            var matches = activeWithholdingRates
                .Where(rate => rate.Type == type && string.Equals(rate.Name, cell.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (matches.Length > 1)
            {
                matches = [.. matches.Where(rate => rate.Country == Customer.ColombiaCountryCode)];
            }

            if (matches.Length != 1)
            {
                return ([], new ImportRowError(
                    row.RowNumber,
                    "customers.customer.withholding_tax_rate_invalid",
                    $"The {type} column must hold the name of an active {type} rate, or be empty.",
                    field,
                    ToRowData(row)));
            }

            chosen[matches[0].Id] = matches[0];
        }

        try
        {
            CustomerWithholdingRules.Validate(chosen, [.. chosen.Keys]);
        }
        catch (CustomersDomainException exception)
        {
            return ([], new ImportRowError(row.RowNumber, exception.Code, exception.Message, null, ToRowData(row)));
        }

        return ([.. chosen.Keys], null);
    }

    /// <summary>
    /// Las candidatas con Cuc son actualizaciones: resuelve cada una contra un cliente existente
    /// del tenant, en una sola consulta batch por sufijo estable (ver
    /// <see cref="Customer.StableSuffixOf"/>), no una por fila. Una candidata cuyo Cuc no matchea
    /// ningun cliente pasa a error <c>cuc_not_found</c> — el pedido es explicito: traer Cuc es
    /// pedir una actualizacion, y si no hay a quien actualizar la fila falla, no cae a crear.
    /// </summary>
    private async Task<List<CandidateRow>> ResolveCucTargetsAsync(
        Guid tenantId,
        List<CandidateRow> candidates,
        List<ImportRowError> errors,
        CancellationToken cancellationToken)
    {
        var suffixes = candidates
            .Where(candidate => candidate.Cuc is not null)
            .Select(candidate => Customer.StableSuffixOf(candidate.Cuc!))
            .Distinct()
            .ToArray();
        if (suffixes.Length == 0)
        {
            return candidates;
        }

        var targetIdsBySuffix = await customerRepository.FindIdsByCucSuffixAsync(
            tenantId, suffixes, cancellationToken);
        var survivorCucs = await SurvivorCucsAsync(tenantId, targetIdsBySuffix.Values, cancellationToken);

        var resolved = new List<CandidateRow>(candidates.Count);
        foreach (var candidate in candidates)
        {
            if (candidate.Cuc is null)
            {
                resolved.Add(candidate);
                continue;
            }

            if (targetIdsBySuffix.TryGetValue(Customer.StableSuffixOf(candidate.Cuc), out var targetId))
            {
                // Spec 2026-10-24 §3.3 (D-F6): el CUC impreso de un fusionado no lo actualiza. Se decide acá, antes de
                // RemoveExistingIdentificationsAsync, para que la fila diga «fusionado» y traiga el CUC del que quedó aunque
                // su documento sea el del que quedó (ese sería un identification_taken que manda a corregir el campo que
                // está bien). También va antes del chequeo de inactivo: un fusionado siempre lo está.
                if (survivorCucs.TryGetValue(targetId, out var survivorCuc))
                {
                    errors.Add(new ImportRowError(
                        candidate.RowNumber,
                        "customers.import.row.customer_merged",
                        $"The customer with that Cuc was merged into {survivorCuc}.",
                        nameof(ExcelCustomerRow.Cuc),
                        ToRowData(candidate.SourceRow),
                        survivorCuc));
                    continue;
                }

                resolved.Add(candidate.WithTargetId(targetId));
            }
            else
            {
                errors.Add(new ImportRowError(
                    candidate.RowNumber,
                    "customers.import.row.cuc_not_found",
                    "No customer with that Cuc was found in this tenant.",
                    nameof(ExcelCustomerRow.Cuc),
                    ToRowData(candidate.SourceRow)));
            }
        }

        return resolved;
    }

    /// <summary>Las filas reconocidas por teléfono toman su cliente; las de un número que es de varios fallan sin escribir
    /// nada de ellas.</summary>
    private static List<CandidateRow> ResolvePhoneTargets(List<CandidateRow> candidates, List<ImportRowError> errors)
    {
        var resolved = new List<CandidateRow>(candidates.Count);
        foreach (var candidate in candidates)
        {
            if (candidate.PhoneMatch is not { } match)
            {
                resolved.Add(candidate);
            }
            else if (match.TargetId is { } targetId)
            {
                resolved.Add(candidate.WithTargetId(targetId));
            }
            else
            {
                errors.Add(new ImportRowError(
                    candidate.RowNumber,
                    "customers.import.row.phone_ambiguous",
                    "More than one active customer has that phone. Add the Cuc of the one to update.",
                    nameof(ExcelCustomerRow.Phone),
                    ToRowData(candidate.SourceRow)));
            }
        }

        return resolved;
    }

    /// <summary>De los clientes que resolvieron un CUC, los fusionados con el CUC del que quedó (dos consultas batch, no una
    /// por fila). El que quedó siempre es completo (<c>survivor_incomplete</c>), así que trae CUC; si faltara, el campo va
    /// en null y la fila igual falla como fusionada.</summary>
    private async Task<IReadOnlyDictionary<CustomerId, string?>> SurvivorCucsAsync(
        Guid tenantId, IEnumerable<CustomerId> targetIds, CancellationToken cancellationToken)
    {
        var targets = await customerRepository.FindManyAsync(tenantId, targetIds.Distinct().ToArray(), cancellationToken);
        var survivorOf = targets.Values
            .Where(customer => customer.MergedIntoId.HasValue)
            .ToDictionary(customer => customer.Id, customer => customer.MergedIntoId.GetValueOrDefault());
        if (survivorOf.Count == 0)
        {
            return new Dictionary<CustomerId, string?>();
        }

        var survivors = await customerRepository.FindManyAsync(tenantId, survivorOf.Values.Distinct().ToArray(), cancellationToken);
        return survivorOf.ToDictionary(
            pair => pair.Key,
            pair => survivors.TryGetValue(pair.Value, out var survivor) ? survivor.Cuc : null);
    }

    /// <summary>
    /// El chequeo de duplicados **contra la base**, en una sola consulta batch sobre todas las
    /// filas que pasaron <see cref="ValidateRowsAsync"/> — no una consulta por fila. Las que ya
    /// existen se sacan de la lista de candidatas y pasan a errores.
    /// </summary>
    private async Task<List<CandidateRow>> RemoveExistingIdentificationsAsync(
        Guid tenantId,
        List<CandidateRow> candidates,
        List<ImportRowError> errors,
        CancellationToken cancellationToken)
    {
        if (candidates.Count == 0)
        {
            return candidates;
        }

        // Las filas sin documento no chocan con nadie: no se consultan.
        var withDocument = candidates
            .Where(candidate => candidate.Type is not null && candidate.Number is not null)
            .Select(candidate => (candidate.Type!.Value, candidate.Number!))
            .ToArray();
        if (withDocument.Length == 0)
        {
            return candidates;
        }

        var existing = await customerRepository.FindExistingIdentificationsAsync(
            tenantId, withDocument, cancellationToken);
        if (existing.Count == 0)
        {
            return candidates;
        }

        var stillValid = new List<CandidateRow>(candidates.Count);
        foreach (var candidate in candidates)
        {
            // Una fila de actualizacion que conserva su propia identificacion no esta "tomada":
            // el dueno existente y el objetivo de esta fila (TargetId) son el mismo cliente. Para
            // una fila de creacion, TargetId siempre es null, asi que cualquier dueno encontrado
            // cuenta como "otro" — mismo comportamiento que antes.
            if (candidate.Type is { } type && candidate.Number is { } number &&
                existing.TryGetValue((type, number), out var ownerId) &&
                ownerId != candidate.TargetId)
            {
                errors.Add(IdentificationTaken(candidate));
            }
            else
            {
                stillValid.Add(candidate);
            }
        }

        return stillValid;
    }

    /// <summary>
    /// Lo que se lee de la base para decidir qué filas se escriben, una sola vez y ya con los bloqueos tomados, si los hay. Antes
    /// de ellos sólo se consultó a quién apunta cada teléfono, CUC, documento y número de «Empresa», para saber a quién bloquear:
    /// aquí se vuelve a mirar lo que decide (el teléfono, en <c>SweepRows</c> con el cliente cargado; el documento de las filas
    /// por teléfono; y quién sigue teniendo cada número de «Empresa»).
    /// </summary>
    private sealed record ImportFacts(
        // Los clientes que el archivo actualiza, con seguimiento de EF: son los que se escriben.
        IReadOnlyDictionary<CustomerId, Customer> Loaded,
        IReadOnlyDictionary<(IdentificationType Type, string Number), CustomerId> DocumentOwners,
        // Los que alguna fila reconoció por teléfono: sólo de ellos importa qué teléfono les queda.
        IReadOnlySet<CustomerId> ReachedByPhone,
        IReadOnlyDictionary<string, IReadOnlyList<CustomerId>> CompanyOwners,
        IReadOnlyDictionary<CustomerId, Customer> Companies,
        IReadOnlyDictionary<Guid, int> ContactCounts,
        IReadOnlyDictionary<string, Tag> TagsByName,
        IReadOnlyDictionary<CustomerId, IReadOnlySet<TagId>> StoredTags,
        int TenantTagCount);

    /// <summary>Las etiquetas y los contactos se consultan sólo si alguna fila trae esa celda.</summary>
    private async Task<ImportFacts> LoadFactsAsync(
        Guid tenantId,
        List<CandidateRow> candidates,
        IReadOnlyDictionary<string, IReadOnlyList<CustomerId>> companyOwners,
        CancellationToken cancellationToken)
    {
        // Lo que se consultó antes de los bloqueos sirve para saber a quién bloquear, no para decidir. La fila por teléfono que
        // resulta ser otra persona crea un cliente: sus documentos se preguntan de nuevo (en las demás, la red es el índice único).
        var phoneDocuments = candidates
            .Where(candidate => candidate.PhoneMatch is not null && candidate.Type is not null && candidate.Number is not null)
            .Select(candidate => (candidate.Type!.Value, candidate.Number!))
            .ToArray();
        IReadOnlyDictionary<(IdentificationType Type, string Number), CustomerId> documentOwners =
            phoneDocuments.Length == 0
                ? new Dictionary<(IdentificationType Type, string Number), CustomerId>()
                : await customerRepository.FindExistingIdentificationsAsync(tenantId, phoneDocuments, cancellationToken);

        // Uno por cliente distinto: FindManyAsync no sirve aquí, porque lee sin seguimiento.
        var loaded = new Dictionary<CustomerId, Customer>();
        foreach (var targetId in candidates.Select(candidate => candidate.TargetId).OfType<CustomerId>().Distinct())
        {
            loaded[targetId] = await customerRepository.FindAsync(tenantId, targetId, cancellationToken)
                ?? throw new InvalidOperationException(
                    $"Customer '{targetId}' resolved by Cuc or phone was not found when applying the update.");
        }

        IReadOnlyDictionary<CustomerId, Customer> companies = new Dictionary<CustomerId, Customer>();
        IReadOnlyDictionary<Guid, int> contactCounts = new Dictionary<Guid, int>();
        var withCompanyCell = candidates.Where(candidate => candidate.CompanyNumber is not null).ToArray();
        if (withCompanyCell.Length > 0)
        {
            var companyIds = companyOwners.Values.SelectMany(owners => owners).Distinct().ToArray();
            if (companyIds.Length > 0)
            {
                companies = await customerRepository.FindManyAsync(tenantId, companyIds, cancellationToken);
                // Con los bloqueos tomados, sólo es dueño quien todavía tiene ese número exacto.
                companyOwners = companyOwners.ToDictionary(
                    pair => pair.Key,
                    pair => (IReadOnlyList<CustomerId>)pair.Value
                        .Where(id => companies.TryGetValue(id, out var company) && company.IdentificationNumber == pair.Key)
                        .ToArray());
            }

            // Una consulta para todos los clientes existentes que una fila quiere volver contactos.
            var contactTargets = withCompanyCell
                .Where(candidate => candidate.TargetId.HasValue)
                .Select(candidate => candidate.TargetId!.Value.Value)
                .Distinct()
                .ToArray();
            if (contactTargets.Length > 0)
            {
                contactCounts = await companyDirectory.CountContactsAsync(tenantId, contactTargets, cancellationToken);
            }
        }

        var tagsByName = new Dictionary<string, Tag>(StringComparer.OrdinalIgnoreCase);
        var storedTags = new Dictionary<CustomerId, IReadOnlySet<TagId>>();
        var tenantTagCount = 0;
        var withTagCell = candidates.Where(candidate => candidate.TagNames.Count > 0).ToArray();
        if (withTagCell.Length > 0)
        {
            tagsByName = (await tags.ListAsync(tenantId, cancellationToken))
                .Select(item => item.Tag)
                .ToDictionary(tag => tag.Name, StringComparer.OrdinalIgnoreCase);
            var targets = withTagCell.Select(candidate => candidate.TargetId).OfType<CustomerId>().Distinct().ToArray();
            storedTags = (await tags.ListForCustomersAsync(tenantId, targets, cancellationToken))
                .GroupBy(row => row.Customer)
                .ToDictionary(group => group.Key, group => (IReadOnlySet<TagId>)group.Select(row => row.Tag.Id).ToHashSet());
            tenantTagCount = await tags.CountAsync(tenantId, cancellationToken);
        }

        var reachedByPhone = candidates
            .Where(candidate => candidate.PhoneMatch is not null)
            .Select(candidate => candidate.TargetId)
            .OfType<CustomerId>()
            .ToHashSet();

        return new ImportFacts(
            loaded, documentOwners, reachedByPhone, companyOwners, companies, contactCounts, tagsByName, storedTags,
            tenantTagCount);
    }

    /// <summary>Lo que un cliente va a tener con las filas aceptadas hasta aquí.</summary>
    private sealed record PlannedCustomer(CustomerIdentification? Document, string Country, string? PhoneE164, bool IsComplete);

    /// <summary>Una fila apartada que pasó el recorrido en su posición, y el número con que quedaría su cliente si se
    /// escribiera.</summary>
    private sealed record Probe(CandidateRow Row, string? Number);

    /// <summary>Lo que dejó el recorrido: las filas que se escriben, los errores de las que no, las etiquetas de cada una, lo que
    /// van a tener los clientes y las apartadas que todavía caben.</summary>
    private sealed record RowSweep(
        List<CandidateRow> Accepted,
        List<ImportRowError> Errors,
        List<TagPlanRow> Tags,
        IReadOnlyDictionary<CustomerId, PlannedCustomer> Planned,
        List<Probe> Probes);

    /// <summary>Qué filas se escriben, con sus etiquetas y sus vínculos, y los errores de las demás.</summary>
    private sealed record WritePlan(
        List<CandidateRow> Accepted, List<TagPlanRow> Tags, List<CompanyLink> Links, List<ImportRowError> Errors);

    private sealed record PlanPass(
        RowSweep Sweep, CompanyView View, List<CompanyLink> Links, List<ImportRowError> Rejections);

    /// <summary>El teléfono normalizado de cada (texto, país) durante todo el plan: normalizar cuesta, y se repetiría en cada
    /// pasada con los bloqueos tomados.</summary>
    private sealed class PhoneCache(IPhoneNumberNormalizer normalizer)
    {
        private readonly Dictionary<(string? Phone, string Country), string?> known = [];

        public string? ToE164(string? phone, string country)
        {
            if (!known.TryGetValue((phone, country), out var normalized))
            {
                normalized = normalizer.ToE164(phone, country);
                known[(phone, country)] = normalized;
            }

            return normalized;
        }
    }

    // Las veces que una fila apartada puede volver: las paradojas (cada una de dos filas estorba a la otra) se agotan solas, sin
    // gastar el turno de las demás.
    private const int MaxReturnsPerRow = 3;

    /// <summary>
    /// Decide en memoria qué filas se escriben. El tope de etiquetas depende sólo de las filas anteriores y cabe en el
    /// recorrido; la empresa puede estar más abajo. El cliente de una fila con «Empresa» que se escribe es un contacto y nunca
    /// puede ser empresa de otro, así que: se recorre todo; si la empresa rechaza alguna, se apartan todas las filas con
    /// «Empresa»; y con el plan válido de las demás se juzga cada apartada, y vuelven las que caben (tarjeta 854). Una fila
    /// rechazada no le deja nada a ninguna otra. No se consulta la base aquí.
    /// <para>
    /// Termina: una fila vuelve a lo sumo <see cref="MaxReturnsPerRow"/> veces y entre dos regresos cada pasada con rechazos
    /// aparta al menos una. Además el tope de <see cref="CustomerImportLimits.MaxPlanPasses"/> acota el tiempo con los bloqueos
    /// tomados; al llegar se escribe el último plan válido.
    /// </para>
    /// </summary>
    private WritePlan PlanRows(List<CandidateRow> candidates, ImportFacts facts, CancellationToken cancellationToken)
    {
        var phones = new PhoneCache(phoneNormalizer);
        var aside = new HashSet<int>();

        PlanPass Pass()
        {
            var sweep = SweepRows(candidates, aside, facts, phones, cancellationToken);
            var view = new CompanyView(sweep, facts);
            var (links, rejections) = PlanCompanyLinks(sweep, view);
            return new PlanPass(sweep, view, links, rejections);
        }

        var whole = Pass();
        if (whole.Rejections.Count == 0)
        {
            return new WritePlan(whole.Sweep.Accepted, whole.Sweep.Tags, whole.Links, whole.Sweep.Errors);
        }

        aside.UnionWith(candidates.Where(row => row.CompanyNumber is not null).Select(row => row.RowNumber));
        var lastRejection = new Dictionary<int, ImportRowError>();
        var returns = new Dictionary<int, int>();
        WritePlan? valid = null;
        for (var pass = 2; pass <= limits.MaxPlanPasses; pass++)
        {
            var current = Pass();
            if (current.Rejections.Count > 0)
            {
                foreach (var rejection in current.Rejections)
                {
                    aside.Add(rejection.RowNumber);
                    lastRejection[rejection.RowNumber] = rejection;
                }

                continue;
            }

            var probes = JudgeProbes(
                current.Sweep, current.View, current.Links, row => returns.GetValueOrDefault(row) < MaxReturnsPerRow);
            // Si el plan se queda aquí, las que cabrían salen con su último rechazo o, si nunca las rechazó nadie, con el
            // genérico.
            valid = new WritePlan(
                current.Sweep.Accepted,
                current.Sweep.Tags,
                current.Links,
                [
                    .. current.Sweep.Errors,
                    .. probes.Errors,
                    .. probes.Fitting.Select(row => lastRejection.GetValueOrDefault(row.RowNumber) ?? TooManyDependentRows(row)),
                ]);
            if (probes.Returning.Count == 0)
            {
                return valid;
            }

            foreach (var row in probes.Returning)
            {
                aside.Remove(row);
                returns[row] = returns.GetValueOrDefault(row) + 1;
            }
        }

        // La pasada 2 siempre lo llena: no hay aceptadas con «Empresa», así que no tiene rechazos.
        return valid!;
    }

    private static ImportRowError TooManyDependentRows(CandidateRow row) => CompanyError(
        row, "too_many_dependent_rows", "Too many rows depend on other rows for their company. Import this row again.");

    /// <summary>
    /// Recorre las filas en el orden del archivo y decide cada una completa antes de pasar a la siguiente: un inactivo, un
    /// documento que el cliente no admite o un tope de etiquetas la rechazan, y una fila rechazada no le deja nada a las que
    /// siguen. Una fila apartada (<paramref name="aside"/>) es una sonda: pasa por lo mismo y ve lo que dejaron las aceptadas
    /// anteriores, pero no deja nada. Va antes de decidir las empresas porque un cliente que no se escribe no puede ser contacto
    /// ni empresa de nadie.
    /// </summary>
    private static RowSweep SweepRows(
        List<CandidateRow> candidates,
        HashSet<int> aside,
        ImportFacts facts,
        PhoneCache phones,
        CancellationToken cancellationToken)
    {
        var accepted = new List<CandidateRow>(candidates.Count);
        var errors = new List<ImportRowError>();
        var tagPlan = new List<TagPlanRow>();
        var tagTally = new TagTally(facts);
        var planned = new Dictionary<CustomerId, PlannedCustomer>();
        // La última fila aceptada con CUC que le escribe documento a cada cliente, y las sondas sin su número todavía.
        var lastCucDocument = new Dictionary<CustomerId, int>();
        var probes = new List<(CandidateRow Row, bool Leaves, string? LeftNumber)>();
        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var row = candidate;
            // Lo que esta fila le deja planeado a su cliente, sólo si al final se acepta.
            (CustomerId Id, PlannedCustomer Current, PlannedCustomer Next)? writes = null;
            if (candidate.TargetId is { } targetId)
            {
                var customer = facts.Loaded[targetId];
                var current = planned.GetValueOrDefault(targetId)
                    ?? new PlannedCustomer(
                        StoredIdentification(customer), customer.Country ?? Customer.ColombiaCountryCode, customer.PhoneE164,
                        customer.IsComplete);

                // Un fusionado ya salió como customer_merged en ResolveCucTargetsAsync (spec 2026-10-24 §3.3).
                // Mismo chequeo que UpdateCustomerHandler hace via Customer.Update, pero
                // adelantado: Update() lanza CustomersDomainException si el cliente esta
                // inactivo, y esta funcion no tiene un try/catch por fila — dejarlo pasar
                // abortaria el import entero por una sola fila en vez de reportarla como error.
                if (!customer.IsActive)
                {
                    // El mensaje y la celda nombran aquello por lo que la fila llegó a ese cliente.
                    var (reachedBy, field) = candidate.PhoneMatch is null
                        ? ("Cuc", nameof(ExcelCustomerRow.Cuc))
                        : ("phone", nameof(ExcelCustomerRow.Phone));
                    errors.Add(new ImportRowError(
                        candidate.RowNumber,
                        "customers.import.row.customer_inactive",
                        $"The customer with that {reachedBy} is inactive and cannot be edited.",
                        field,
                        ToRowData(candidate.SourceRow)));
                    continue;
                }

                // La coincidencia se vuelve a mirar con lo que el cliente va a tener (tarjetas 846 y 854): si ya no va a tener ese
                // teléfono, o la fila trae un documento distinto, es otra persona y la fila sigue como alta.
                if (candidate.PhoneMatch is { } match
                    && (current.PhoneE164 != match.PhoneE164 || IsAnotherDocument(candidate, current.Document)))
                {
                    if (!candidate.MeetsCreationRules)
                    {
                        errors.AddRange(candidate.CreationErrors);
                        continue;
                    }

                    // Como alta, su documento ya no puede ser «el suyo»: se comprueba como el de cualquier fila que crea.
                    if (candidate is { Type: { } type, Number: { } number } && facts.DocumentOwners.ContainsKey((type, number)))
                    {
                        errors.Add(IdentificationTaken(candidate));
                        continue;
                    }

                    row = candidate.AsNewCustomer();
                }
                // Un incompleto (sólo se llega a él por teléfono: no tiene CUC) se completa si la fila trae lo que exige un
                // alta; si no, sólo se le suman las etiquetas, y no corren los chequeos de lo que no se va a escribir (tarjeta
                // 846, D1).
                else if (!customer.IsComplete && !candidate.MeetsCreationRules)
                {
                    row = candidate.AsTagsOnly();
                }
                else
                {
                    // Documento vacío en la fila = conserva el que va a tener, y Update lo vuelve a validar. Un NIT/CC/CE con
                    // letras guardado antes de la regla numérica lo rechazaría y, sin try/catch por fila, tumbaría el archivo
                    // entero sin decir qué fila. Se adelanta para reportar sólo esa fila: la persona no envió el número, así
                    // que el error nombra la fila.
                    if (ToIdentification(candidate) is null
                        && current.Document is { } kept
                        && !DocumentNumberFormat.IsValidFor(kept.Type.ToWireValue(), kept.Number))
                    {
                        errors.Add(new ImportRowError(
                            candidate.RowNumber,
                            "customers.import.row.identification_number_not_numeric",
                            DocumentNumberFormat.NumericTypesMessage,
                            nameof(ExcelCustomerRow.IdentificationNumber),
                            ToRowData(candidate.SourceRow)));
                        continue;
                    }

                    // El documento que quedaría tiene que valer para el país que quedaría y el tipo de persona: Update y
                    // Complete lanzarían y, sin try/catch por fila, tumbarían el archivo (spec 2026-10-26; tarjeta 854). La
                    // regla es la del dominio.
                    var document = MergedIdentification(candidate, current.Document);
                    var country = MergedCountry(candidate, current.Country);
                    if (document is not null
                        && Customer.IdentificationRejectionCode(document.Type, customer.PersonType, country) is { } rejection)
                    {
                        errors.Add(IdentificationRejected(candidate, rejection, customer.PersonType, country));
                        continue;
                    }

                    // Completar a un incompleto crea su primera dirección, cuyo nombre admite menos que el del cliente.
                    if (!current.IsComplete
                        && NameTooLongForFirstAddress(candidate, MergedContact(candidate, customer)))
                    {
                        errors.Add(NameTooLongForFirstAddressError(candidate));
                        continue;
                    }

                    // Una fila con CUC escribe su teléfono (con el país que queda, como lo hará Update); una por teléfono no lo cambia.
                    var phone = candidate.PhoneMatch is null && facts.ReachedByPhone.Contains(targetId)
                        ? phones.ToE164(candidate.Phone, country)
                        : current.PhoneE164;
                    writes = (targetId, current, new PlannedCustomer(document, country, phone, IsComplete: true));
                }
            }

            // La fila que crea arma la primera dirección con lo suyo.
            if (row.TargetId is null && NameTooLongForFirstAddress(row, address: row.Address, phone: row.Phone))
            {
                errors.Add(NameTooLongForFirstAddressError(row));
                continue;
            }

            // Una fila sin «Empresa» (o que sólo etiqueta) no la puede rechazar la empresa: nunca es sonda.
            var isProbe = row.CompanyNumber is not null && aside.Contains(row.RowNumber);
            if (row.TagNames.Count > 0 && tagTally.TryAdd(row, tagPlan, keep: !isProbe) is { } tagError)
            {
                errors.Add(tagError);
                continue;
            }

            if (isProbe)
            {
                // Lo que deja: un documento, o un teléfono nuevo con el que una posterior por teléfono sería otra persona.
                var leaves = writes is { } probed
                    && (probed.Next.Document is not null || probed.Next.PhoneE164 != probed.Current.PhoneE164);
                probes.Add((row, leaves, writes?.Next.Document?.Number));
                continue;
            }

            if (writes is { } write)
            {
                planned[write.Id] = write.Next;
                if (candidate.PhoneMatch is null && candidate.Number is not null)
                {
                    lastCucDocument[write.Id] = row.RowNumber;
                }
            }

            accepted.Add(row);
        }

        // El número con que quedaría el cliente de una sonda: el suyo si crea; si no, el planeado al final cuando una aceptada
        // posterior con CUC lo escribe; si no, el que ella deja; si no deja nada, el planeado al final.
        string? NumberOfProbe((CandidateRow Row, bool Leaves, string? LeftNumber) probe)
        {
            if (probe.Row.TargetId is not { } id)
            {
                return probe.Row.Number;
            }

            var overwritten = lastCucDocument.TryGetValue(id, out var writer) && writer > probe.Row.RowNumber;
            if (!overwritten && probe.Leaves)
            {
                return probe.LeftNumber;
            }

            return planned.TryGetValue(id, out var last) ? last.Document?.Number : facts.Loaded[id].IdentificationNumber;
        }

        return new RowSweep(
            accepted, errors, tagPlan, planned, [.. probes.Select(probe => new Probe(probe.Row, NumberOfProbe(probe)))]);
    }

    private static ImportRowError IdentificationTaken(CandidateRow row) => new(
        row.RowNumber,
        "customers.import.row.identification_taken",
        "Another customer in this tenant already uses that identification.",
        nameof(ExcelCustomerRow.IdentificationNumber),
        ToRowData(row.SourceRow));

    // El motivo es el que da el dominio. La única traducción propia: en Colombia la jurídica sólo admite NIT, así que ahí un tipo
    // que el país no admite significa que le falta.
    private static ImportRowError IdentificationRejected(
        CandidateRow row, string domainCode, PersonType? personType, string country)
    {
        const string requiresNit = "customers.import.row.person_type_requires_nit";
        var requiresNitMessage = "The customer is a legal entity and is identified by its NIT.";
        var (code, message) = domainCode switch
        {
            CustomersErrorCodes.PersonTypeRequiresNit => (requiresNit, requiresNitMessage),
            CustomersErrorCodes.DocumentTypeNotAllowed
                when personType == PersonType.Juridica && country == Customer.ColombiaCountryCode => (requiresNit, requiresNitMessage),
            CustomersErrorCodes.DocumentTypeNotAllowed => ("customers.import.row.identification_type_invalid",
                "The identification type is not allowed for the country of the customer."),
            CustomersErrorCodes.PersonTypeRequiresCedJur => ("customers.import.row.person_type_requires_ced_jur",
                "The customer is a legal entity and is identified by its CED_JUR."),
            CustomersErrorCodes.CedJurRequiresJuridica => ("customers.import.row.ced_jur_requires_juridica",
                "The CED_JUR is only for legal entities."),
            _ => throw new InvalidOperationException($"The document rejection '{domainCode}' has no import row code."),
        };
        return new ImportRowError(
            row.RowNumber, code, message, nameof(ExcelCustomerRow.IdentificationType), ToRowData(row.SourceRow));
    }

    // Los mismos argumentos con que se escribe (CreateOrUpdateCustomersAsync): si hay primera dirección, su nombre es el del
    // cliente y admite menos.
    private static bool NameTooLongForFirstAddress(CandidateRow row, string? address, string? phone) =>
        CustomerMapping.ToFirstAddress(row.Name, address, row.City, phone) is not null
        && row.Name.Length > CustomerAddress.NameMaxLength;

    private static bool NameTooLongForFirstAddress(CandidateRow row, CustomerContactInfo contact) =>
        NameTooLongForFirstAddress(row, contact.Address, contact.Phone);

    private static ImportRowError NameTooLongForFirstAddressError(CandidateRow row) => new(
        row.RowNumber,
        "customers.import.row.name_too_long",
        $"The customer name cannot exceed {CustomerAddress.NameMaxLength} characters when the row creates its first address.",
        nameof(ExcelCustomerRow.Name),
        ToRowData(row.SourceRow));

    /// <summary>
    /// Con las filas que quedaron realmente validas: las que no tienen <c>TargetId</c> crean y las que si tienen actualizan
    /// ese cliente (<see cref="Customer.Update"/>, mismo reemplazo total que usa el PUT de un cliente), lo completan si era
    /// incompleto (<see cref="Customer.Complete"/>) o sólo le suman etiquetas. Los CUC de las que crean y de las que
    /// completan salen de un solo bloque (<see cref="ICucGenerator.NextBatchAsync"/>), en el orden del archivo. Un
    /// solo recorrido en orden de archivo para que <c>imported</c> salga en ese mismo orden sin
    /// importar la mezcla de creaciones y actualizaciones. Devuelve también el cliente de cada fila, para vincular después.
    /// </summary>
    private async Task<(List<ImportedCustomerRow> Imported, Dictionary<int, Customer> CustomersByRow)> CreateOrUpdateCustomersAsync(
        Guid tenantId,
        List<CandidateRow> candidates,
        IReadOnlyDictionary<CustomerId, Customer> loaded,
        IReadOnlyCollection<string> withholdingColumns,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var imported = new List<ImportedCustomerRow>(candidates.Count);
        var customersByRow = new Dictionary<int, Customer>(candidates.Count);
        if (candidates.Count == 0)
        {
            return (imported, customersByRow);
        }

        // Un CUC por cada fila que crea y por cada incompleto que se completa: dos filas que completan al mismo toman uno solo.
        var createCount = candidates.Count(candidate => candidate.TargetId is null);
        var completeCount = candidates
            .Where(candidate => candidate.TargetId is { } id && !candidate.TagsOnly && !loaded[id].IsComplete)
            .Select(candidate => candidate.TargetId)
            .Distinct()
            .Count();
        var cucCount = createCount + completeCount;
        var nextSequence = cucCount > 0
            ? await cucGenerator.NextBatchAsync(tenantId, cucCount, cancellationToken)
            : 0L;

        // Los consecutivos del bloque se consumen en el orden del archivo.
        string NextCuc(CandidateRow row, ClientClassification? rowClassification) => CucFormatter.Build(
            rowClassification?.Prefix,
            row.City?.DepartmentDivipolaCode ?? CucFormatter.ForeignDepartmentCode,
            nextSequence++);

        foreach (var candidate in candidates)
        {
            if (candidate.TargetId is { } targetId)
            {
                var customer = loaded[targetId];
                if (candidate.TagsOnly)
                {
                    imported.Add(new ImportedCustomerRow(
                        candidate.RowNumber, customer.Cuc, candidate.Name, "updated", TagsOnly: true));
                    customersByRow[candidate.RowNumber] = customer;
                    continue;
                }

                // Una celda de clasificacion vacia en una actualizacion conserva la que el cliente ya tiene: la columna es
                // opcional desde el 2026-10-19 y reimportar un archivo sin ella no puede borrarla ni quitarle el prefijo al
                // CUC. El prefijo se relee porque Update lo exige siempre que haya clasificacion, aunque no cambie el CUC.
                var classification = candidate.Classification;
                if (classification is null && customer.ClassificationId is { } currentClassificationId)
                {
                    classification = await classificationRepository.FindAsync(
                        tenantId, currentClassificationId, cancellationToken);
                }

                var contact = MergedContact(candidate, customer);
                // Se mira al escribir: si dos filas completan al mismo incompleto, la primera completa y la segunda actualiza.
                if (customer.IsComplete)
                {
                    // La fila actualiza el domicilio del cliente (address, ciudad) y el resto de la
                    // ficha; la libreta de envio no se toca, mismo criterio que UpdateCustomerHandler
                    // (spec 2026-09-18).
                    customer.Update(
                        candidate.Name,
                        MergedBusinessName(candidate, customer),
                        MergedIdentification(candidate, StoredIdentification(customer)),
                        // La planilla no trae tipo de persona: reimportar no borra el que ya tenía (spec 2026-10-26).
                        customer.PersonType,
                        contact,
                        MergedCommercialInfo(candidate, customer, classification),
                        classification?.Prefix,
                        now,
                        phoneNormalizer);
                }
                else
                {
                    // Como el PUT sobre un incompleto (UpdateCustomerHandler): emite el CUC y siembra la libreta. Sin evento
                    // customers.customer.completed por cliente: la importación audita el archivo entero.
                    customer.Complete(
                        NextCuc(candidate, classification),
                        candidate.Name,
                        MergedBusinessName(candidate, customer),
                        CustomerMapping.ToFirstAddress(candidate.Name, contact.Address, candidate.City, contact.Phone),
                        MergedIdentification(candidate, StoredIdentification(customer)),
                        customer.PersonType,
                        contact,
                        MergedCommercialInfo(candidate, customer, classification),
                        now,
                        phoneNormalizer);
                }

                await ApplyWithholdingsAsync(tenantId, customer, candidate, withholdingColumns, now, cancellationToken);

                imported.Add(new ImportedCustomerRow(
                    candidate.RowNumber, customer.Cuc, candidate.Name, "updated", TagsOnly: false));
                customersByRow[candidate.RowNumber] = customer;
                continue;
            }

            var cuc = NextCuc(candidate, candidate.Classification);

            var newCustomer = Customer.Create(
                CustomerId.New(),
                tenantId,
                cuc,
                candidate.Name,
                candidate.BusinessName,
                // Sin ciudad no hay libreta: nace sin primera direccion, como en el formulario.
                CustomerMapping.ToFirstAddress(candidate.Name, candidate.Address, candidate.City, candidate.Phone),
                ToIdentification(candidate),
                // La planilla no trae tipo de persona (spec 2026-10-26).
                null,
                // Solo colombiana, por lo mismo que la rama de actualizacion de arriba.
                new CustomerContactInfo
                {
                    Phone = candidate.Phone,
                    Email = candidate.Email,
                    Address = candidate.Address ?? string.Empty,
                    Country = Customer.ColombiaCountryCode,
                    CityId = candidate.City?.CityId
                },
                new CustomerCommercialInfo
                {
                    ClassificationId = candidate.Classification?.Id,
                    VatSurplus = candidate.VatSurplus
                },
                now,
                phoneNormalizer);

            if (candidate.WithholdingTaxRateIds.Count > 0)
            {
                newCustomer.SetWithholdingTaxRates(candidate.WithholdingTaxRateIds, now);
            }

            customerRepository.Add(newCustomer);
            imported.Add(new ImportedCustomerRow(candidate.RowNumber, cuc, candidate.Name, "created", TagsOnly: false));
            customersByRow[candidate.RowNumber] = newCustomer;
        }

        return (imported, customersByRow);
    }

    /// <summary>El campo de los errores de la columna «Empresa» (G6): el que el modal de errores marca y el frontend traduce.</summary>
    private const string CompanyField = "companyIdentificationNumber";

    /// <summary>
    /// Los ids que el vínculo bloquea (<see cref="ICustomerRepository.LockForCompanyLinkAsync"/>): los dueños de cada número
    /// nombrado —las posibles empresas— y todos los clientes existentes que el archivo actualiza. Todo en una sola llamada, que ordena por id.
    /// </summary>
    private static Guid[] LockIdsFor(
        List<CandidateRow> candidates, IReadOnlyDictionary<string, IReadOnlyList<CustomerId>> ownersByNumber)
    {
        var ids = new HashSet<Guid>(ownersByNumber.Values.SelectMany(owners => owners).Select(id => id.Value));
        foreach (var candidate in candidates)
        {
            // Todo cliente que el archivo actualiza, no sólo los que se vuelven contactos: una operación concurrente que
            // bloquee estas filas en otro orden (otra importación, una fusión) se serializa con ésta en vez de abrazarse.
            if (candidate.TargetId is { } targetId)
            {
                ids.Add(targetId.Value);
            }
        }

        return [.. ids];
    }

    /// <summary>Una fila con su empresa decidida: la empresa es otra fila de este archivo, o un cliente que ya existía.</summary>
    private sealed record CompanyLink(CandidateRow Contact, CandidateRow? CompanyRow, Customer? CompanyEntity);

    /// <summary>El cliente del archivo al que pertenece una fila: el que ya existe, o el que crea la propia fila.</summary>
    private readonly record struct FileCustomer(CustomerId? Id, int NewRow)
    {
        public static FileCustomer Of(CandidateRow row) => row.TargetId is { } id ? new(id, 0) : new(null, row.RowNumber);
    }

    /// <summary>Lo que se concluye de la «Empresa» de una fila: un vínculo posible, con el cliente que es su empresa, o el
    /// error.</summary>
    private readonly record struct CompanyVerdict(CompanyLink? Link, FileCustomer? Company, ImportRowError? Error);

    private static ImportRowError CompanyError(CandidateRow row, string suffix, string message) => new(
        row.RowNumber, "customers.import.row." + suffix, message, CompanyField, ToRowData(row.SourceRow));

    private static ImportRowError CompanyNotFound(CandidateRow row) =>
        CompanyError(row, "company_not_found", "No customer in this tenant or in this file has that document number.");

    private static ImportRowError CompanyRowRejected(CandidateRow row) => CompanyError(
        row, "company_not_found", "The row of that company in this file was rejected, so it will not exist.");

    private static ImportRowError CompanyIsContact(CandidateRow row) =>
        CompanyError(row, "company_is_contact", "A contact cannot be the company of another customer.");

    /// <summary>
    /// Lo que una pasada deja para buscar empresas, armado una vez: los clientes del archivo por número y los dueños de fuera.
    /// Juzga a una fila, aceptada o sonda, con las reglas de <see cref="Customer.LinkToCompany"/> en su mismo orden (ella las
    /// vuelve a hacer al aplicar el vínculo).
    /// </summary>
    private sealed class CompanyView
    {
        private readonly ImportFacts facts;
        private readonly RowSweep sweep;
        private readonly ILookup<FileCustomer, CandidateRow> rowsByCustomer;
        private readonly ILookup<string, FileCustomer> customersByNumber;
        private readonly HashSet<CustomerId> inTheFile;

        public CompanyView(RowSweep sweep, ImportFacts facts)
        {
            this.sweep = sweep;
            this.facts = facts;
            rowsByCustomer = sweep.Accepted.ToLookup(FileCustomer.Of);
            customersByNumber = sweep.Accepted
                .Select(row => (Number: NumberOf(row), Customer: FileCustomer.Of(row)))
                .Where(pair => pair.Number is not null)
                .Distinct()
                .ToLookup(pair => pair.Number!, pair => pair.Customer);
            // Un cliente que el archivo actualiza se ve por el documento que va a tener, no por el que tiene en la base (el
            // archivo puede cambiárselo): por eso el dueño guardado de un número no cuenta como «otro cliente» si está en él.
            inTheFile = sweep.Accepted.Select(row => row.TargetId).OfType<CustomerId>().ToHashSet();
        }

        /// <summary>El documento con el que el cliente de una fila aceptada va a quedar: el planeado; el guardado si ninguna fila
        /// se lo toca; el de la fila si es nuevo.</summary>
        public string? NumberOf(CandidateRow row) =>
            row.TargetId is not { } id ? row.Number
            : sweep.Planned.TryGetValue(id, out var planned) ? planned.Document?.Number
            : facts.Loaded[id].IdentificationNumber;

        public bool Holds(FileCustomer customer) => rowsByCustomer.Contains(customer);

        public IEnumerable<CandidateRow> RowsOf(FileCustomer customer) => rowsByCustomer[customer];

        public CompanyVerdict Judge(CandidateRow row, string? ownNumber)
        {
            var key = row.CompanyNumber!;
            if (ownNumber == key)
            {
                return new(null, null, CompanyError(row, "company_is_self", "A customer cannot be its own company."));
            }

            // Nadie puede tener un número así de largo, y la celda no tiene tope: ni se busca.
            if (key.Length > CustomerIdentification.NumberMaxLength)
            {
                return new(null, null, CompanyNotFound(row));
            }

            // El cliente de la fila no cuenta: una sonda puede ser de uno que no está en el plan.
            var own = FileCustomer.Of(row);
            var sameFile = customersByNumber[key].Where(customer => customer != own).Take(2).ToArray();
            var elsewhere = facts.CompanyOwners.TryGetValue(key, out var owners)
                ? owners.Where(id => !inTheFile.Contains(id) && id != row.TargetId).Take(2).ToArray()
                : [];
            if (sameFile.Length + elsewhere.Length == 0)
            {
                return new(null, null, CompanyNotFound(row));
            }

            if (sameFile.Length + elsewhere.Length > 1)
            {
                return new(null, null, CompanyError(
                    row, "company_ambiguous", "More than one customer has that document number, so the company is ambiguous."));
            }

            var current = row.TargetId is { } targetId ? facts.Loaded[targetId] : null;
            var hasContacts = row.TargetId is { } contactId && facts.ContactCounts.ContainsKey(contactId.Value);
            var withContacts = new CompanyVerdict(
                null, null, CompanyError(row, "has_contacts", "A customer that has contacts cannot become a contact."));

            if (sameFile.Length == 1)
            {
                var fileCompany = sameFile[0];
                var companyNow = fileCompany.Id is { } companyTarget ? facts.Loaded[companyTarget] : null;
                // La que ya existe se vincula por su entidad; la nueva, por la fila que la crea.
                var link = companyNow is null
                    ? new CompanyLink(row, rowsByCustomer[fileCompany].First(), null)
                    : new CompanyLink(row, null, companyNow);
                if (current?.CompanyId is { } linkedTo && linkedTo == fileCompany.Id)
                {
                    return new(link, fileCompany, null);
                }

                // Un cliente que ya es contacto y cuya celda vacía no lo desvincula: sigue siendo contacto.
                if (companyNow?.CompanyId is not null)
                {
                    return new(null, null, CompanyIsContact(row));
                }

                return hasContacts ? withContacts : new(link, fileCompany, null);
            }

            // Como Customer.LinkToCompany: una empresa fusionada ya no existe, ni siquiera para el no-op de abajo.
            var companyId = elsewhere[0];
            if (!facts.Companies.TryGetValue(companyId, out var company) || company.IsMerged)
            {
                return new(null, null, CompanyNotFound(row));
            }

            var existing = new CompanyVerdict(new CompanyLink(row, null, company), new FileCustomer(companyId, 0), null);
            if (current?.CompanyId == companyId)
            {
                return existing;
            }

            if (!company.IsActive)
            {
                return new(null, null, CompanyError(row, "company_inactive", "The company is inactive."));
            }

            if (company.CompanyId is not null)
            {
                return new(null, null, CompanyIsContact(row));
            }

            return hasContacts ? withContacts : existing;
        }
    }

    /// <summary>
    /// Spec 2026-11-10 §4.8. Decide, mirando **todas** las filas aceptadas a la vez y sin escribir nada, qué filas con «Empresa»
    /// quedan vinculadas. La unidad es el cliente y no la fila: varias filas del mismo no lo vuelven ambiguo (tarjeta 854).
    ///
    /// Dos pasadas, para que el resultado no dependa del orden de las filas:
    /// (A) cada fila resuelve su empresa por el número, entre los clientes del archivo y los del tenant sin fusionar, y comprueba
    /// las reglas contra el estado ya bloqueado (<see cref="CompanyView.Judge"/>);
    /// (B) las que pasaron la A son «contactos en potencia»: quien nombre a uno de ellos como empresa rompe «un solo nivel» y se
    /// rechaza (A→B y B→A se rechazan las dos, y en C→X, Z→C sólo Z). Quien nombre a un cliente del archivo al que la A le
    /// rechazó todas las filas, que no se va a escribir, tampoco puede quedar vinculado a él.
    /// </summary>
    private static (List<CompanyLink> Links, List<ImportRowError> Rejections) PlanCompanyLinks(RowSweep sweep, CompanyView view)
    {
        var rejections = new List<ImportRowError>();
        var tentative = new List<(CompanyLink Link, FileCustomer? Company)>();
        foreach (var row in sweep.Accepted.Where(candidate => candidate.CompanyNumber is not null))
        {
            var verdict = view.Judge(row, view.NumberOf(row));
            if (verdict.Error is { } error)
            {
                rejections.Add(error);
            }
            else
            {
                tentative.Add((verdict.Link!, verdict.Company));
            }
        }

        var rejectedByRule = rejections.Select(rejection => rejection.RowNumber).ToHashSet();
        var contactsToBe = tentative.Select(entry => FileCustomer.Of(entry.Link.Contact)).ToHashSet();
        var links = new List<CompanyLink>(tentative.Count);
        foreach (var (link, fileCompany) in tentative)
        {
            if (fileCompany is { } company && view.Holds(company))
            {
                // Se rechazó sólo si se rechazaron todas sus filas: con una en pie, el cliente se escribe igual.
                if (view.RowsOf(company).All(companyRow => rejectedByRule.Contains(companyRow.RowNumber)))
                {
                    rejections.Add(CompanyRowRejected(link.Contact));
                    continue;
                }

                if (contactsToBe.Contains(company))
                {
                    rejections.Add(CompanyIsContact(link.Contact));
                    continue;
                }
            }

            links.Add(link);
        }

        return (links, rejections);
    }

    /// <summary>Lo que resulta de juzgar las sondas contra un plan válido: los errores de las que no caben, las que cabrían y,
    /// de ésas, las que todavía pueden volver.</summary>
    private sealed record ProbeVerdicts(List<ImportRowError> Errors, List<CandidateRow> Fitting, List<int> Returning);

    // Una sonda que puede volver: el cliente del archivo que nombra como empresa y si esa empresa existe aunque él no vuelva.
    private sealed record ProbeNode(CandidateRow Row, FileCustomer Company, bool ExistsWithoutIt);

    /// <summary>
    /// Juzga a cada fila apartada contra el plan. Las que caben, más las que sólo fallan porque su empresa es el cliente de otra
    /// sonda, forman un grafo en el que cada una apunta a la primera sonda del cliente que nombra: volver las convierte en
    /// contactos, así que la que nombra a una que vuelve no cabe, y las que se nombran en ciclo no caben ninguna. Se camina sin
    /// recursión (una cadena puede tener miles de filas) y una sola vez por nodo.
    /// </summary>
    private static ProbeVerdicts JudgeProbes(
        RowSweep sweep, CompanyView view, List<CompanyLink> links, Func<int, bool> mayReturn)
    {
        var errors = new List<ImportRowError>();
        var fitting = new List<CandidateRow>();
        var nodes = new List<ProbeNode>();
        var contactsToBe = links.Select(link => FileCustomer.Of(link.Contact)).ToHashSet();
        var probesByNumber = sweep.Probes
            .Where(probe => probe.Number is not null)
            .Select(probe => (Number: probe.Number!, Customer: FileCustomer.Of(probe.Row)))
            .Distinct()
            .ToLookup(pair => pair.Number, pair => pair.Customer);

        foreach (var probe in sweep.Probes)
        {
            var row = probe.Row;
            var verdict = view.Judge(row, probe.Number);
            FileCustomer company;
            bool exists;
            if (verdict.Error is null)
            {
                company = verdict.Company!.Value;
                if (contactsToBe.Contains(company))
                {
                    errors.Add(CompanyIsContact(row));
                    continue;
                }

                exists = true;
            }
            else
            {
                var own = FileCustomer.Of(row);
                var others = probesByNumber[row.CompanyNumber!].Where(customer => customer != own).Take(1).ToArray();
                if (verdict.Error.Code != "customers.import.row.company_not_found" || others.Length == 0)
                {
                    errors.Add(verdict.Error);
                    continue;
                }

                company = others[0];
                exists = false;
            }

            if (mayReturn(row.RowNumber))
            {
                nodes.Add(new ProbeNode(row, company, exists));
            }
            else
            {
                fitting.Add(row);
            }
        }

        var firstOf = new Dictionary<FileCustomer, int>();
        for (var index = 0; index < nodes.Count; index++)
        {
            firstOf.TryAdd(FileCustomer.Of(nodes[index].Row), index);
        }

        int? Next(int index) => firstOf.TryGetValue(nodes[index].Company, out var next) ? next : null;

        var returning = new List<int>();
        var returns = new bool?[nodes.Count];
        var onPath = new bool[nodes.Count];
        var path = new List<int>();
        for (var start = 0; start < nodes.Count; start++)
        {
            int? at = start;
            while (at is { } node && returns[node] is null && !onPath[node])
            {
                onPath[node] = true;
                path.Add(node);
                at = Next(node);
            }

            // Se volvió a un nodo del mismo camino: de ahí al final es un ciclo.
            if (at is { } repeated && returns[repeated] is null)
            {
                var cycleStart = path.IndexOf(repeated);
                for (var index = cycleStart; index < path.Count; index++)
                {
                    returns[path[index]] = false;
                    errors.Add(CompanyIsContact(nodes[path[index]].Row));
                }

                path.RemoveRange(cycleStart, path.Count - cycleStart);
            }

            for (var index = path.Count - 1; index >= 0; index--)
            {
                var node = path[index];
                var (row, _, exists) = nodes[node];
                if (Next(node) is { } next && returns[next] == true)
                {
                    returns[node] = false;
                    errors.Add(CompanyIsContact(row));
                }
                else if (!exists)
                {
                    returns[node] = false;
                    errors.Add(CompanyRowRejected(row));
                }
                else
                {
                    returns[node] = true;
                    fitting.Add(row);
                    returning.Add(row.RowNumber);
                }
            }

            path.Clear();
        }

        return new ProbeVerdicts(errors, fitting, returning);
    }

    // El mismo Field que el validador de la fila (PropertyName): un solo nombre por columna para que el frontend resalte la celda.
    private const string TagsField = nameof(ExcelCustomerRow.Tags);

    /// <summary>
    /// Qué etiquetas suma cada fila aceptada (spec 2026-11-17): las que ya existen en el tenant (sin distinguir mayúsculas) se
    /// asignan; las que no, se crean una sola vez aunque varias filas las traigan. Una fila que dejaría al cliente con más de
    /// <see cref="CustomerTagAssignment.MaxPerCustomer"/> etiquetas, o que necesite crear una por encima de
    /// <see cref="Tag.MaxPerTenant"/>, falla con su código, no se escribe y no suma a ningún conteo. Nunca quita una etiqueta.
    /// </summary>
    private sealed class TagTally(ImportFacts facts)
    {
        // Lo que cada cliente tiene y va a tener. Son copias: lo que las filas van sumando no muta lo leído. Dos filas de
        // actualización pueden apuntar al mismo cliente (mismo Cuc, sin documento que las deduplique): lo que la primera suma
        // cuenta para la segunda, y la misma etiqueta no se asigna dos veces.
        private readonly Dictionary<CustomerId, (HashSet<TagId> Current, HashSet<string> New)> byCustomer = [];

        // Las que el propio archivo va creando, para el tope del tenant.
        private readonly HashSet<string> allowedNew = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Mira si las etiquetas de la fila caben y, con <paramref name="keep"/>, las suma al plan; si no caben, devuelve
        /// el error con que se rechaza. Una sonda sólo pregunta.</summary>
        public ImportRowError? TryAdd(CandidateRow row, List<TagPlanRow> plan, bool keep)
        {
            var (current, plannedNew) = TagsOf(row.TargetId);
            var toAssign = new List<TagId>();
            var toCreate = new List<string>();
            foreach (var name in row.TagNames)
            {
                if (facts.TagsByName.TryGetValue(name, out var tag))
                {
                    if (!current.Contains(tag.Id) && !toAssign.Contains(tag.Id))
                    {
                        toAssign.Add(tag.Id);
                    }
                }
                else if (!plannedNew.Contains(name))
                {
                    toCreate.Add(name);
                }
            }

            if (current.Count + plannedNew.Count + toAssign.Count + toCreate.Count > CustomerTagAssignment.MaxPerCustomer)
            {
                return Rejected(
                    row, "tag_limit_per_customer", $"A customer cannot have more than {CustomerTagAssignment.MaxPerCustomer} tags.");
            }

            var pending = toCreate.Where(name => !allowedNew.Contains(name)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (facts.TenantTagCount + allowedNew.Count + pending.Length > Tag.MaxPerTenant)
            {
                return Rejected(row, "tag_limit_reached", $"A tenant cannot have more than {Tag.MaxPerTenant} tags.");
            }

            if (keep)
            {
                current.UnionWith(toAssign);
                plannedNew.UnionWith(toCreate);
                allowedNew.UnionWith(pending);
                plan.Add(new TagPlanRow(row.RowNumber, toAssign, toCreate));
            }

            return null;
        }

        private (HashSet<TagId> Current, HashSet<string> New) TagsOf(CustomerId? customerId)
        {
            if (customerId is not { } id)
            {
                return ([], new(StringComparer.OrdinalIgnoreCase));
            }

            if (!byCustomer.TryGetValue(id, out var tally))
            {
                tally = (
                    [.. facts.StoredTags.GetValueOrDefault(id) ?? new HashSet<TagId>()],
                    new(StringComparer.OrdinalIgnoreCase));
                byCustomer[id] = tally;
            }

            return tally;
        }

        private static ImportRowError Rejected(CandidateRow row, string suffix, string message) =>
            new(row.RowNumber, "customers.import.row." + suffix, message, TagsField, ToRowData(row.SourceRow));
    }

    /// <summary>Crea las etiquetas nuevas (una por nombre, en tipo oración) y agrega las asignaciones del plan. Devuelve cuántas creó.</summary>
    private int ApplyTags(Guid tenantId, List<TagPlanRow> plan, Dictionary<int, Customer> customersByRow, DateTimeOffset now)
    {
        var createdByName = new Dictionary<string, TagId>(StringComparer.OrdinalIgnoreCase);
        // La misma asignación dos veces en un SaveChanges revienta por clave (PK_customer_tags): el plan ya la evita, esto lo garantiza.
        var assigned = new HashSet<(CustomerId, TagId)>();
        void Assign(Customer customer, TagId tagId)
        {
            if (assigned.Add((customer.Id, tagId)))
            {
                tags.AddAssignment(CustomerTagAssignment.Create(customer.Id, tagId, tenantId, executionContext.SubjectId, now));
            }
        }

        foreach (var entry in plan)
        {
            var customer = customersByRow[entry.RowNumber];
            foreach (var tagId in entry.ToAssign)
            {
                Assign(customer, tagId);
            }

            foreach (var name in entry.ToCreate)
            {
                if (!createdByName.TryGetValue(name, out var tagId))
                {
                    var tag = Tag.Create(TagId.New(), tenantId, TagNameFormat.SentenceCase(name), TagColor.Gray, now);
                    tags.Add(tag);
                    auditPublisher.Publish(
                        tenantId, executionContext.SubjectId, CustomerAuditActions.TagCreated, tag.Id.ToString(), "success", now);
                    tagId = tag.Id;
                    createdByName[name] = tagId;
                }

                Assign(customer, tagId);
            }
        }

        return createdByName.Count;
    }

    /// <summary>Lo que una fila suma: etiquetas existentes que el cliente aún no tiene y nombres de etiquetas por crear.</summary>
    private sealed record TagPlanRow(int RowNumber, IReadOnlyList<TagId> ToAssign, IReadOnlyList<string> ToCreate);

    /// <summary>
    /// Los vínculos, después de que todos los clientes del archivo existen (los nuevos ya están en el contexto y los que se
    /// actualizan ya llevan sus cambios). Todo lo que podía fallar lo decidió <see cref="PlanCompanyLinks"/> con los
    /// bloqueos puestos, así que aquí <see cref="Customer.LinkToCompany"/> no debería lanzar; si lo hiciera, la excepción
    /// sube, no se confirma la transacción y no queda nada escrito.
    /// </summary>
    /// <returns>Cuántos vínculos cambiaron, para el evento de la importación.</returns>
    private static int ApplyCompanyLinks(
        List<CompanyLink> links, Dictionary<int, Customer> customersByRow, DateTimeOffset now)
    {
        var changed = 0;
        foreach (var link in links)
        {
            var contact = customersByRow[link.Contact.RowNumber];
            var company = link.CompanyEntity ?? customersByRow[link.CompanyRow!.RowNumber];
            // Un cliente con contactos ya se rechazó en la planificación (has_contacts): aquí nunca los tiene.
            if (contact.LinkToCompany(company, false, now))
            {
                changed++;
            }
        }

        return changed;
    }

    // Lo que una fila escribe sobre un cliente que ya existe. Una celda vacía de documento, dirección y ciudad es «no se envía» en
    // toda fila; en una reconocida por teléfono (tarjeta 846) también lo son Email, Razon Social, Excedente Iva y Retefuente.
    private static bool KeepsStored(CandidateRow row, string? cell) => row.PhoneMatch is not null && string.IsNullOrWhiteSpace(cell);

    private static string? MergedBusinessName(CandidateRow row, Customer customer) =>
        KeepsStored(row, row.SourceRow.BusinessName) ? customer.BusinessName : row.BusinessName;

    // Documento vacio en la fila = no enviado: conserva el vigente (ni lo borra ni lo exige). Lo vigente es lo planeado al
    // decidir, y lo que el cliente tiene al escribir.
    private static CustomerIdentification? MergedIdentification(CandidateRow row, CustomerIdentification? current) =>
        ToIdentification(row) ?? current;

    private static CustomerIdentification? StoredIdentification(Customer customer) =>
        customer is { IdentificationType: { } type, IdentificationNumber: { } number }
            ? new CustomerIdentification { Type = type, Number = number }
            : null;

    private static bool IsAnotherDocument(CandidateRow row, CustomerIdentification? current) =>
        current is not null
        && ToIdentification(row) is { } document
        && !ExcelCustomerPhoneMatcher.SameDocument(
            (document.Type.ToWireValue(), document.Number), (current.Type.ToWireValue(), current.Number));

    private static CustomerContactInfo MergedContact(CandidateRow row, Customer customer) =>
        // La importacion masiva es **solo colombiana**: sus columnas son Departamento y Ciudad, resueltas contra DIVIPOLA por
        // FindCityByNameAsync, y la plantilla valida la ciudad con una lista cerrada que depende del departamento elegido. Un
        // cliente de afuera se da de alta por el formulario, no por Excel.
        new()
        {
            // Update recalcula phone_e164 con el país del cliente: un número colombiano escrito sin indicativo dejaría sin
            // teléfono normalizado a un extranjero reconocido por él, así que ahí se escribe el E.164 con que coincidió.
            Phone = row.PhoneMatch is { } match && MergedCountry(row, customer.Country) != Customer.ColombiaCountryCode
                ? match.PhoneE164
                : row.Phone,
            Email = KeepsStored(row, row.Email) ? customer.Email : row.Email,
            // La celda vacía es «no se envía», como el documento y la ciudad: desde que Direccion es opcional en el Excel,
            // un archivo de Cuc + nombre + celular (para etiquetar, por ejemplo) no puede borrar domicilios.
            Address = row.Address ?? customer.Address,
            // Sin departamento ni ciudad en la fila se conserva el carril de ciudad guardado (pais, CityId, CityName).
            Country = MergedCountry(row, customer.Country),
            CityId = row.City is null ? customer.CityId : row.City.CityId,
            CityName = row.City is null ? customer.CityName : null,
            // La region va con el CityName: si la fila no trae ciudad se conserva el carril entero, y con ciudad (siempre
            // colombiana aqui) la region se descarta.
            RegionId = row.City is null ? customer.RegionId : null,
            RegionName = row.City is null ? customer.RegionName : null
        };

    private static string MergedCountry(CandidateRow row, string? current) =>
        row.City is null ? current ?? Customer.ColombiaCountryCode : Customer.ColombiaCountryCode;

    // «Excedente Iva» vacío y «No» llegan igual en VatSurplus: se mira la celda original.
    private static CustomerCommercialInfo MergedCommercialInfo(
        CandidateRow row, Customer customer, ClientClassification? classification) =>
        new()
        {
            ClassificationId = classification?.Id,
            VatSurplus = KeepsStored(row, row.SourceRow.VatSurplus) ? customer.VatSurplus : row.VatSurplus
        };

    // Celda vacia = sin tasa de ese tipo. Una columna que el archivo no trae (armado antes de que existiera, o con solo una de
    // las dos) conserva las tasas de ese tipo que el cliente ya tiene. En una fila por teléfono la celda vacía no toca ninguna.
    private async Task ApplyWithholdingsAsync(
        Guid tenantId,
        Customer customer,
        CandidateRow row,
        IReadOnlyCollection<string> withholdingColumns,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (KeepsStored(row, row.SourceRow.Retefuente))
        {
            return;
        }

        customer.SetWithholdingTaxRates(
            [
                .. row.WithholdingTaxRateIds,
                .. await KeptWithholdingsAsync(tenantId, customer, withholdingColumns, cancellationToken)
            ],
            now);
    }

    private static CustomerIdentification? ToIdentification(CandidateRow candidate) =>
        candidate.Type is { } type && candidate.Number is { } number
            ? new CustomerIdentification { Type = type, Number = number }
            : null;

    // "Si" es si; cualquier otra cosa —incluida la celda vacia— es no. Lo mismo para las dos
    // columnas booleanas: el validador ya rechazo todo lo que no sea Si/No/vacio, asi que aca no
    // queda ningun valor ambiguo por interpretar.
    private static bool ParseSiNo(string? raw) =>
        !string.IsNullOrWhiteSpace(raw)
        && string.Equals(raw.Trim(), "Si", StringComparison.OrdinalIgnoreCase);

    private static List<ImportRowError> ToRowErrors(ValidationResult validation, ExcelCustomerRow row) =>
    [
        .. validation.Errors.Select(failure => new ImportRowError(
            row.RowNumber, failure.ErrorCode, failure.ErrorMessage, failure.PropertyName, ToRowData(row)))
    ];

    /// <summary>
    /// Los campos crudos de la fila, texto tal cual vino del Excel — nulo se vuelve cadena vacia
    /// solo en las columnas que <see cref="CustomerImportRowData"/> declara no-nulas, para poder
    /// adjuntarla a un error de campo obligatorio (donde esa misma columna es justamente la que
    /// esta vacia). El resto de las columnas viaja tal cual, nulo incluido.
    /// </summary>
    private static CustomerImportRowData ToRowData(ExcelCustomerRow row) => new(
        row.Cuc,
        row.Name ?? string.Empty,
        row.BusinessName,
        row.IdentificationType ?? string.Empty,
        row.IdentificationNumber ?? string.Empty,
        row.Phone,
        row.Email,
        row.Address,
        row.Department ?? string.Empty,
        row.City ?? string.Empty,
        row.Classification ?? string.Empty,
        row.Retefuente,
        // P9: el campo heredado se queda en el contrato para no romper al frontend que reenvía la fila, siempre null.
        ReteIca: null,
        row.VatSurplus,
        row.CompanyIdentificationNumber,
        row.Tags);

    private static string EnsureAcceptableFile(string fileName, long sizeInBytes)
    {
        var trimmed = fileName?.Trim();

        if (string.IsNullOrEmpty(trimmed))
        {
            throw new CustomersDomainException(
                "customers.import.file_required",
                "An Excel file is required.");
        }

        if (!AcceptedExtensions.Any(extension =>
                trimmed.EndsWith(extension, StringComparison.OrdinalIgnoreCase)))
        {
            throw new CustomersDomainException(
                "customers.import.file_type_invalid",
                "Only .xlsx and .xls files are accepted.");
        }

        if (sizeInBytes <= 0)
        {
            throw new CustomersDomainException(
                "customers.import.file_empty",
                "The uploaded file is empty.");
        }

        return sizeInBytes > MaxSizeInBytes
            ? throw new CustomersDomainException(
                "customers.import.file_too_large",
                "The uploaded file cannot exceed 10 MB.")
            : trimmed;
    }

    /// <summary>
    /// Una fila ya resuelta: campos validos, ciudad y clasificacion encontradas, sin duplicado
    /// dentro del archivo. Todavia le falta el chequeo de duplicado contra la base y el CUC — por
    /// eso no es todavia un <see cref="Customer"/>.
    /// </summary>
    // `SourceRow`: la fila cruda de origen, guardada solo para poder adjuntar
    // `CustomerImportRowData` a un `identification_taken` — el unico error que se detecta
    // despues de que la fila ya paso a candidata.
    // `Cuc`: el valor crudo de la columna Cuc, recortado — null si la fila no lo trae. `TargetId` lo llenan
    // `ResolveCucTargetsAsync` (por CUC) o `ResolvePhoneTargets` (por el `PhoneMatch`); hasta entonces viaja null, y en una fila
    // que crea se queda así.
    private sealed record CandidateRow(
        int RowNumber,
        string? Cuc,
        string Name,
        string? BusinessName,
        IdentificationType? Type,
        string? Number,
        string? Phone,
        string? Email,
        string? Address,
        CustomerCityRef? City,
        ClientClassification? Classification,
        bool VatSurplus,
        IReadOnlyList<Guid> WithholdingTaxRateIds,
        CustomerId? TargetId,
        ExcelCustomerRow SourceRow,
        IReadOnlyList<ImportRowError> CreationErrors,
        ExcelRowPhoneMatch? PhoneMatch = null,
        bool TagsOnly = false)
    {
        public CandidateRow WithTargetId(CustomerId targetId) => this with { TargetId = targetId };

        /// <summary>La fila trae lo que exige un alta.</summary>
        public bool MeetsCreationRules => CreationErrors.Count == 0;

        /// <summary>La fila que al final no era del cliente de su teléfono: sigue como cualquier alta.</summary>
        public CandidateRow AsNewCustomer() => this with { TargetId = null, PhoneMatch = null };

        /// <summary>La fila que sólo suma etiquetas no escribe su documento (el plan de empresas no puede tomarlo como el que
        /// ese cliente va a tener) ni vincula su «Empresa».</summary>
        public CandidateRow AsTagsOnly() => this with { TagsOnly = true, Type = null, Number = null };

        /// <summary>El número de la columna «Empresa», recortado; null si la celda venía vacía o el archivo no trae la columna.</summary>
        public string? CompanyNumber =>
            TagsOnly || string.IsNullOrWhiteSpace(SourceRow.CompanyIdentificationNumber)
                ? null
                : SourceRow.CompanyIdentificationNumber.Trim();

        /// <summary>Los nombres de la celda «Etiquetas», con la misma lectura que el validador de la fila. Se leen una sola vez,
        /// al construir la candidata (<c>with</c> los copia): el plan los mira en cada pasada.</summary>
        public IReadOnlyList<string> TagNames { get; } = ExcelTagCell.Parse(SourceRow.Tags);
    }
}

/// <summary>
/// Detecta duplicados de identificacion **dentro del archivo**: entre dos o mas filas con el mismo
/// tipo y numero de identificacion (normalizado: recortado, como hace
/// <see cref="CustomerIdentification"/>), solo la primera que aparece en el archivo es candidata
/// valida — las siguientes son el duplicado.
///
/// Pura, sin infraestructura ni acceso a la base: es la pieza reutilizable y testeable sin
/// levantar el modulo entero, mismo criterio que <see cref="CucFormatter"/>. Opera solo sobre
/// filas que **ya pasaron** <see cref="ExcelCustomerRowRules"/> — con <c>IdentificationType</c> e
/// <c>IdentificationNumber</c> garantizados no vacios, puede parsear el tipo sin volver a validar.
/// </summary>
public static class ExcelCustomerRowDeduplicator
{
    public static (
        IReadOnlyList<ExcelCustomerRow> FirstOccurrences, IReadOnlyList<ExcelCustomerRow> Duplicates)
        Partition(IReadOnlyList<ExcelCustomerRow> fieldValidRows)
    {
        var seen = new HashSet<(IdentificationType Type, string Number)>();
        var firstOccurrences = new List<ExcelCustomerRow>();
        var duplicates = new List<ExcelCustomerRow>();

        foreach (var row in fieldValidRows)
        {
            // Sin documento no hay nada que duplicar: dos filas sin documento conviven.
            if (string.IsNullOrWhiteSpace(row.IdentificationType)
                || string.IsNullOrWhiteSpace(row.IdentificationNumber))
            {
                firstOccurrences.Add(row);
                continue;
            }

            var type = IdentificationTypeParser.Parse(row.IdentificationType);
            var number = row.IdentificationNumber.Trim();

            if (seen.Add((type, number)))
            {
                firstOccurrences.Add(row);
            }
            else
            {
                duplicates.Add(row);
            }
        }

        return (firstOccurrences, duplicates);
    }
}
