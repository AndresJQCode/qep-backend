using BuildingBlocks.Domain.Catalog;
using FluentValidation;
using FluentValidation.Results;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

/// <summary>
/// Los pasos que guardar el precio y su vista previa comparten, en el orden en que tienen que correr (spec 2026-12-15 de precio):
/// los dos cálculos son uno solo y por eso dan lo mismo (CA-4). Va acá y no copiado en los dos handlers, como
/// <see cref="QuotationEditsApplication"/>. Lo que **no** está acá es lo que sólo hace el guardado: la versión esperada, la
/// auditoría y <c>SaveChangesAsync</c>.
/// </summary>
internal static class ProjectPricingApplication
{
    private static readonly string[] ServiceTypeUnavailable =
        ["Ese tipo de servicio no existe, está archivado o su servicio ya no está disponible."];

    public static async Task ApplyAsync(
        Quotation quotation,
        SaveProjectPricingRequest request,
        Guid tenantId,
        IQuotationCompanyLookup companyLookup,
        IQuotationProductPricingLookup pricingLookup,
        IProjectServiceTypeDirectory serviceTypeDirectory,
        IProjectRoleDirectory roleDirectory,
        IQuotationWithholdingLookup withholdingLookup,
        IQuotationGeographyLookup geographyLookup,
        ITenantClock tenantClock,
        MemberId updatedBy,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        // 1. La etapa, antes de leer nada caro (el agregado la repite al aplicar).
        quotation.EnsureProjectPricingStage();
        var plan = quotation.ProjectPlan!;

        // 2. La cuenta y la moneda: precios en otra moneda no se convierten ni se aceptan en silencio (CA-5).
        var billingAccount = await QuotationBillingAccountResolver.ResolveAsync(
            companyLookup, tenantId, request.BillingAccount, quotation.Currency, cancellationToken);
        var currency = quotation.CurrencyFor(billingAccount);
        if (!string.Equals(request.PricesCurrency?.Trim(), currency, StringComparison.OrdinalIgnoreCase))
        {
            throw Failure(
                "PricesCurrency",
                $"Los precios están en otra moneda: el documento queda en {currency} y no se convierte nada.");
        }

        // 3. La forma del cuerpo contra el alcance.
        var edit = ToEdit(request, quotation.ProjectPricing);
        ShapeAgainstScope(plan.Scope, edit);

        // 4. Los tipos de servicio y 5. las tarifas.
        var snapshots = await ResolveServiceTypesAsync(
            quotation, edit, tenantId, serviceTypeDirectory, pricingLookup, cancellationToken);
        var rates = await ResolveRatesAsync(quotation, plan, request, currency, tenantId, roleDirectory, cancellationToken);
        edit = edit with { Rates = rates };

        // 6. El plan de pagos sobre el alcance ya repartido.
        var tentative = new ProjectPricing(
            edit.Mode, edit.GlobalPrice, edit.DefaultServiceTypeId, edit.BillingMode, rates, snapshots, edit.Support,
            edit.Milestones, ProjectClientViewSettings.Default);
        var priced = plan with { Scope = ProjectPlanPricer.Price(plan.Scope, edit) };
        var problems = ProjectMilestoneAllocation.Validate(priced, tentative);
        if (problems.Count > 0)
        {
            throw new ValidationException(
                [.. problems.Select(problem => new ValidationFailure(problem.Field, problem.Message))]);
        }

        // La vigencia anterior a hoy en la zona del tenant no sirve (D-13); ausente se guarda y la frena «lista».
        if (request.ValidUntil is { } validUntil
            && validUntil < DocumentDates.LocalDate(await tenantClock.GetAsync(tenantId, cancellationToken), now))
        {
            throw Failure("ValidUntil", "La vigencia no puede ser anterior a hoy.");
        }

        // 7. El municipio, como el alta de noviembre: el de la empresa.
        var withholdings = QuotationWithholdingContext.For(withholdingLookup, geographyLookup, tenantClock, tenantId, quotation);
        var municipal = await MunicipalContexts.ResolveAsync(
            withholdingLookup,
            geographyLookup,
            tenantId,
            quotation.ClientId,
            billingAccount,
            quotation.OperationCityFor(billingAccount, OperationCityChoice.Company),
            explicitCity: false,
            await withholdings.DateForAsync(billingAccount, cancellationToken),
            "quotation",
            cancellationToken);

        // 8. El agregado.
        quotation.ApplyProjectPricing(edit, billingAccount, request.ValidUntil, municipal, snapshots, updatedBy, now);

        // Spec retenciones por UVT §5.4: la UVT de las filas con base mínima, como en toda edición.
        await TaxUnitRefresh.RefreshAsync(quotation, withholdingLookup, withholdings.DocumentDate, cancellationToken);

        // Este camino no pasa por el recálculo compartido (tarjeta 753): con el resultado completo, el mismo 422 en la vista previa
        // y en el guardado.
        quotation.EnsureAmountsFit();
    }

    // El validador ya garantizó que nada es nulo donde importa; el agregado es la red. Lo que el cuerpo no manda del corte y del
    // anticipo se resuelve con lo guardado (tarjeta 637): ausente conserva, y un valor conservado que ya no aplica a la forma de
    // cobro o al plan de pagos que queda se limpia. Vive aquí y no en el handler para que la vista previa dé lo mismo.
    private static ProjectPricingEdit ToEdit(SaveProjectPricingRequest request, ProjectPricing? saved)
    {
        var billingMode = Enum.Parse<ProjectBillingMode>(request.BillingMode!, ignoreCase: true);
        var edit = ToBodyEdit(request, billingMode);
        // El validador ya garantizó que un cutDay presente se lee; si no se leyera, Read lanza en vez de borrar en silencio el corte guardado.
        var cutDay = ProjectCutDayChoice.Read(request.CutDay);
        return edit with
        {
            CutDay = cutDay.Keeps ? ProjectBillingTerms.KeptCutDay(saved, billingMode) : cutDay.Day,
            AdvanceRequired = request.AdvanceRequired ?? ProjectBillingTerms.KeptAdvanceRequired(saved, edit.Milestones)
        };
    }

    private static ProjectPricingEdit ToBodyEdit(SaveProjectPricingRequest request, ProjectBillingMode billingMode) =>
        new(
            Enum.Parse<ProjectPricingMode>(request.PricingMode!, ignoreCase: true),
            request.GlobalPrice,
            request.DefaultServiceTypeId,
            billingMode,
            [.. request.Rates!.Select(rate => new ProjectRoleRate(rate!.RoleId!.Value, string.Empty, rate.HourlyRate!.Value))],
            [.. request.Phases!.Select(phase => new ProjectPhasePriceEdit(phase!.Id!.Value, phase.Optional!.Value, phase.Price))],
            [.. request.Items!.Select(item => new ProjectItemPriceEdit(item!.Id!.Value, item.ServiceTypeId, item.Value))],
            request.Support is { } support
                ? new ProjectSupport(support.Days ?? 0, support.Price, support.ServiceTypeId)
                : new ProjectSupport(0, null, null),
            [.. request.Milestones!.Select(milestone => new ProjectMilestone(
                milestone!.Id!.Value,
                milestone.Name!.Trim(),
                Enum.Parse<ProjectMilestoneTrigger>(milestone.Trigger!, ignoreCase: true),
                // Sólo la entrega de una fase lleva fase: en otro disparador se descarta, para que no cambie el reparto del IVA.
                string.Equals(milestone.Trigger, nameof(ProjectMilestoneTrigger.PhaseDelivery), StringComparison.OrdinalIgnoreCase)
                    ? milestone.PhaseId
                    : null,
                milestone.Date,
                Enum.Parse<ProjectMilestoneUnit>(milestone.Unit!, ignoreCase: true),
                milestone.Amount!.Value))]);

    // D-5 y D-6: el cuerpo nombra exactamente las fases y los ítems del alcance, y los valores cuadran con el precio.
    private static void ShapeAgainstScope(ProjectPlanScope scope, ProjectPricingEdit edit)
    {
        var failures = new List<ValidationFailure>();
        var scopeItems = scope.Phases.SelectMany(phase => phase.Items).Concat(scope.Items).ToList();
        if (!edit.Phases.Select(phase => phase.Id).Order().SequenceEqual(scope.Phases.Select(phase => phase.Id).Order()))
        {
            failures.Add(new ValidationFailure("Phases", "Las fases del precio tienen que ser las del alcance."));
        }

        if (!edit.Items.Select(item => item.Id).Order().SequenceEqual(scopeItems.Select(item => item.Id).Order()))
        {
            failures.Add(new ValidationFailure("Items", "Los ítems del precio tienen que ser los del alcance."));
        }

        if (failures.Count > 0)
        {
            throw new ValidationException(failures);
        }

        var perPhase = edit.Mode == ProjectPricingMode.PerPhase;
        if (perPhase && scope.Items.Count > 0)
        {
            failures.Add(new ValidationFailure(
                "PricingMode", "Con ítems sueltos en el alcance el precio es global: ponlos en una fase o elige un precio global."));
        }

        if (!perPhase)
        {
            for (var index = 0; index < edit.Phases.Count; index++)
            {
                if (edit.Phases[index].Optional)
                {
                    failures.Add(new ValidationFailure(
                        $"Phases[{index}].Optional", "Con un precio global no hay fases opcionales."));
                }
            }
        }

        var values = edit.Items.Select((item, index) => (item.Id, item.Value, Index: index)).ToDictionary(entry => entry.Id);
        if (perPhase)
        {
            for (var index = 0; index < edit.Phases.Count; index++)
            {
                var phase = scope.Phases.Single(candidate => candidate.Id == edit.Phases[index].Id);
                CheckValues(
                    failures, edit.Phases[index].Price, phase.Items.Select(item => values[item.Id]).ToList(),
                    $"Phases[{index}].Price", "Los valores de los ítems de la fase no suman su precio.");
            }
        }
        else
        {
            CheckValues(
                failures, edit.GlobalPrice, [.. scopeItems.Select(item => values[item.Id])], "GlobalPrice",
                "Los valores de los ítems no suman el precio global.");
        }

        // Las tarifas: cada rol con horas trae la suya, y es un rol de la configuración (se comprueba al resolverlas).
        var roles = scope.RoleIds;
        var rated = edit.Rates.Select(rate => rate.RoleId).ToHashSet();
        if (roles.Any(role => !rated.Contains(role)))
        {
            failures.Add(new ValidationFailure("Rates", "Falta la tarifa de algún rol que tiene horas en el alcance."));
        }

        if (failures.Count > 0)
        {
            throw new ValidationException(failures);
        }
    }

    // Con precio: todos sin valor (se reparten) o todos con valor y que sumen; una mezcla se marca en los que no tienen valor.
    private static void CheckValues(
        List<ValidationFailure> failures,
        decimal? price,
        List<(Guid Id, decimal? Value, int Index)> items,
        string priceField,
        string message)
    {
        if (price is null || items.Count == 0)
        {
            return;
        }

        var without = items.Where(item => item.Value is null).ToList();
        if (without.Count == items.Count)
        {
            return;
        }

        if (without.Count > 0)
        {
            failures.AddRange(without.Select(item => new ValidationFailure(
                $"Items[{item.Index}].Value", "Escribe el valor de este ítem o deja todos los de la fase sin valor.")));
        }
        else if (items.Sum(item => item.Value ?? 0m) != price)
        {
            failures.Add(new ValidationFailure(priceField, message));
        }
    }

    // Un tipo ya fotografiado conserva su foto (uno archivado después no bloquea el documento); uno nuevo tiene que existir en el
    // tenant, no estar archivado y apoyarse en una variante activa de tipo servicio. Mismo código para todo: no distingue un tipo de
    // otro tenant de uno que no existe.
    private static async Task<IReadOnlyList<ProjectServiceTypeSnapshot>> ResolveServiceTypesAsync(
        Quotation quotation,
        ProjectPricingEdit edit,
        Guid tenantId,
        IProjectServiceTypeDirectory directory,
        IQuotationProductPricingLookup pricingLookup,
        CancellationToken cancellationToken)
    {
        // El campo de cada referencia, en el orden del cuerpo: el tipo por defecto, los ítems y el soporte.
        var references = new List<(Guid TypeId, string Field)>();
        if (edit.DefaultServiceTypeId is { } defaultType)
        {
            references.Add((defaultType, "DefaultServiceTypeId"));
        }

        for (var index = 0; index < edit.Items.Count; index++)
        {
            if (edit.Items[index].ServiceTypeId is { } itemType)
            {
                references.Add((itemType, $"Items[{index}].ServiceTypeId"));
            }
        }

        if (edit.Support.ServiceTypeId is { } supportType)
        {
            references.Add((supportType, "Support.ServiceTypeId"));
        }

        var photographed = quotation.ProjectPricing?.ServiceTypes.ToDictionary(type => type.Id)
            ?? new Dictionary<Guid, ProjectServiceTypeSnapshot>();
        var fresh = references.Where(reference => !photographed.ContainsKey(reference.TypeId)).ToList();
        var resolved = new Dictionary<Guid, ProjectServiceTypeSnapshot>();
        if (fresh.Count > 0)
        {
            var configured = (await directory.ListAsync(tenantId, cancellationToken)).ToDictionary(type => type.Id);
            var candidates = fresh
                .Select(reference => reference.TypeId)
                .Distinct()
                .Where(id => configured.TryGetValue(id, out var type) && !type.Archived)
                .ToList();
            var variants = candidates.Count == 0
                ? new Dictionary<Guid, QuotationVariantPricingRef>()
                : (await pricingLookup.FindManyAsync(
                    tenantId, [.. candidates.Select(id => configured[id].VariantId)], cancellationToken))
                    .ToDictionary(pair => pair.Key, pair => pair.Value);
            foreach (var id in candidates)
            {
                if (variants.TryGetValue(configured[id].VariantId, out var variant)
                    && variant.TenantId == tenantId
                    && variant.IsActive
                    && variant.Kind == ProductKind.Service)
                {
                    resolved[id] = new ProjectServiceTypeSnapshot(
                        id, configured[id].Name, variant.VariantId, variant.ProductId, variant.TaxPercentage ?? 0,
                        variant.Kind, variant.SalesUnit);
                }
            }
        }

        var errors = fresh
            .Where(reference => !resolved.ContainsKey(reference.TypeId))
            .GroupBy(reference => reference.Field)
            .ToDictionary(
                group => group.Key,
                _ => ServiceTypeUnavailable,
                StringComparer.Ordinal);
        if (errors.Count > 0)
        {
            throw new QuotationsDomainException(
                ProjectErrors.ServiceTypeInvalid,
                "Uno o más tipos de servicio del precio no existen o ya no se pueden usar.",
                errors);
        }

        return
        [
            .. references
                .Select(reference => reference.TypeId)
                .Distinct()
                .Select(id => photographed.TryGetValue(id, out var snapshot) ? snapshot : resolved[id])
        ];
    }

    // La tarifa es la del cuerpo y el nombre el del rol de la configuración (o el ya congelado, si el rol ya no sale). Sólo se
    // congelan los roles con horas en el alcance. `currency` es la moneda en que QUEDA el documento (la de la cuenta), no la de ahora.
    private static async Task<IReadOnlyList<ProjectRoleRate>> ResolveRatesAsync(
        Quotation quotation,
        ProjectPlan plan,
        SaveProjectPricingRequest request,
        string currency,
        Guid tenantId,
        IProjectRoleDirectory roleDirectory,
        CancellationToken cancellationToken)
    {
        var catalog = (await roleDirectory.ListAsync(tenantId, cancellationToken)).ToDictionary(role => role.Id);
        var frozen = quotation.ProjectPricing?.Rates.ToDictionary(rate => rate.RoleId) ?? [];
        var roles = plan.Scope.RoleIds;
        // La congelada sólo dice algo sobre la moneda en que se guardó: si la cuenta cambia la moneda, no cuenta.
        var frozenInCurrency = string.Equals(quotation.Currency, currency, StringComparison.OrdinalIgnoreCase);
        var failures = new List<ValidationFailure>();
        var rates = new List<ProjectRoleRate>();
        for (var index = 0; index < request.Rates!.Count; index++)
        {
            var rate = request.Rates[index]!;
            var roleId = rate.RoleId!.Value;
            if (!roles.Contains(roleId))
            {
                continue;
            }

            // Un 0 que nadie puso en esta moneda es el que la pantalla dibuja para una tarifa que falta: no se congela como precio.
            if (catalog.TryGetValue(roleId, out var role)
                && rate.HourlyRate!.Value == 0m
                && role.RateIn(currency) is null
                && !(frozenInCurrency && frozen.ContainsKey(roleId)))
            {
                failures.Add(new ValidationFailure(
                    $"Rates[{index}].HourlyRate",
                    $"Escribe la tarifa de este rol en {currency}: la configuración no tiene una en esa moneda."));
            }
            else if (role is not null)
            {
                rates.Add(new ProjectRoleRate(roleId, role.Name, rate.HourlyRate!.Value));
            }
            else if (frozen.TryGetValue(roleId, out var photo))
            {
                rates.Add(new ProjectRoleRate(roleId, photo.Name, rate.HourlyRate!.Value));
            }
            else
            {
                failures.Add(new ValidationFailure($"Rates[{index}].RoleId", "Ese rol no existe en tu configuración."));
            }
        }

        if (failures.Count > 0)
        {
            throw new ValidationException(failures);
        }

        return rates;
    }

    private static ValidationException Failure(string field, string message) =>
        new([new ValidationFailure(field, message)]);
}
