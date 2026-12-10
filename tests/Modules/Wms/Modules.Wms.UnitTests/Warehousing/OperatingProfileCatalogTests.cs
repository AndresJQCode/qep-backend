using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Warehousing;

public sealed class OperatingProfileCatalogTests
{
    private static void AssertUnique(IReadOnlyCollection<string> keys) =>
        Assert.Equal(keys.Count, keys.Distinct(StringComparer.Ordinal).Count());

    [Fact]
    public void ThereAreExactlySevenGoalsWithUniqueKeys()
    {
        Assert.Equal(7, OperatingProfileCatalog.Goals.Count);
        AssertUnique(OperatingProfileCatalog.Goals);
        Assert.Equal("MeetCutoffs", OperatingProfileCatalog.Goals[0]);
    }

    [Fact]
    public void EveryRuleBelongsToAKnownGroup()
    {
        AssertUnique(OperatingProfileCatalog.RuleGroups);
        AssertUnique([.. OperatingProfileCatalog.Rules.Select(rule => rule.Key)]);
        Assert.Equal(16, OperatingProfileCatalog.Rules.Count);
        Assert.Equal(6, OperatingProfileCatalog.RuleGroups.Count);
        Assert.All(OperatingProfileCatalog.Rules, rule => Assert.Contains(rule.Group, OperatingProfileCatalog.RuleGroups));
        Assert.All(OperatingProfileCatalog.RuleGroups, group => Assert.Contains(OperatingProfileCatalog.Rules, rule => rule.Group == group));
    }

    [Fact]
    public void EveryCatalogKeyHasAText()
    {
        var catalogs = new (IReadOnlyCollection<string> Keys, IReadOnlyDictionary<string, string> Texts)[]
        {
            (OperatingProfileCatalog.Goals, OperatingProfileCatalogTexts.Goals),
            ([.. OperatingProfileCatalog.Rules.Select(rule => rule.Key)], OperatingProfileCatalogTexts.Rules),
            (OperatingProfileCatalog.RuleGroups, OperatingProfileCatalogTexts.RuleGroups),
            (OperatingProfileCatalog.PickingModes, OperatingProfileCatalogTexts.PickingModes),
            (OperatingProfileCatalog.IdMethods, OperatingProfileCatalogTexts.IdMethods),
            (OperatingProfileCatalog.Checks, OperatingProfileCatalogTexts.Checks),
            (OperatingProfileCatalog.SplitPolicies, OperatingProfileCatalogTexts.SplitPolicies),
            (OperatingProfileCatalog.Allocations, OperatingProfileCatalogTexts.Allocations),
            (OperatingProfileCatalog.FactSources, OperatingProfileCatalogTexts.FactSources),
            (OperatingProfileCatalog.SimulationModes, OperatingProfileCatalogTexts.SimulationModes),
            (OperatingProfileCatalog.SimulationGroupings, OperatingProfileCatalogTexts.SimulationGroupings),
            (OperatingProfileCatalog.SimulationRoutes, OperatingProfileCatalogTexts.SimulationRoutes),
            (OperatingProfileCatalog.SimulationAssignments, OperatingProfileCatalogTexts.SimulationAssignments),
            (OperatingProfileCatalog.SimulationDatasets, OperatingProfileCatalogTexts.SimulationDatasets),
            (OperatingProfileCatalog.DiagnosisGroups, OperatingProfileCatalogTexts.DiagnosisGroups),
        };

        foreach (var (keys, texts) in catalogs)
        {
            AssertUnique(keys);
            Assert.Equal(keys.Order(StringComparer.Ordinal), texts.Keys.Order(StringComparer.Ordinal));
            Assert.All(keys, key => Assert.False(string.IsNullOrWhiteSpace(texts[key])));
        }

        Assert.All(OperatingProfileCatalogTexts.RuleGroupNotes, note =>
        {
            Assert.Contains(note.Key, OperatingProfileCatalog.RuleGroups);
            Assert.False(string.IsNullOrWhiteSpace(note.Value));
        });
        Assert.All(OperatingProfileCatalogTexts.RuleSummaries, summary =>
        {
            Assert.Contains(OperatingProfileCatalog.Rules, rule => rule.Key == summary.Key);
            Assert.False(string.IsNullOrWhiteSpace(summary.Value));
        });
    }

    private static void AssertCatalog(
        IReadOnlyList<string> keys, IReadOnlyDictionary<string, string> texts, params (string Key, string Text)[] expected)
    {
        Assert.Equal(expected.Select(item => item.Key), keys);
        Assert.Equal(expected.Select(item => item.Text), keys.Select(key => texts[key]));
    }

    [Fact]
    public void GoalsAreTheSevenOfTheMockupInItsOrder() =>
        AssertCatalog(
            OperatingProfileCatalog.Goals,
            OperatingProfileCatalogTexts.Goals,
            ("MeetCutoffs", "Cumplir los horarios de despacho"),
            ("ShortenPickingTime", "Reducir el tiempo total de picking"),
            ("ShortenTravel", "Reducir la distancia recorrida"),
            ("MoreLinesPerHour", "Recoger más líneas por hora"),
            ("BalanceWorkload", "Equilibrar la carga entre operarios"),
            ("ShortenSortingTime", "Reducir el tiempo de clasificación"),
            ("ReduceAisleCongestion", "Reducir la congestión en los pasillos"));

    [Fact]
    public void RuleGroupsAreTheSixOfTheMockupWithTheirNotes()
    {
        AssertCatalog(
            OperatingProfileCatalog.RuleGroups,
            OperatingProfileCatalogTexts.RuleGroups,
            ("Combine", "Pedidos que no se combinan en un mismo grupo"),
            ("Carry", "Productos que no viajan juntos"),
            ("Priority", "Pedidos con prioridad especial"),
            ("Release", "Liberar un grupo incompleto cuando"),
            ("Lot", "Lote, vencimiento y manipulación"),
            ("Replan", "Interrumpir o replanificar una tarea cuando"));

        Assert.Equal(["Carry", "Combine"], OperatingProfileCatalogTexts.RuleGroupNotes.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("Incluye transportadora y destino.", OperatingProfileCatalogTexts.RuleGroupNotes["Combine"]);
        Assert.Equal("Usa las marcas del paso 3.", OperatingProfileCatalogTexts.RuleGroupNotes["Carry"]);
    }

    [Fact]
    public void RulesAreTheSixteenOfTheMockupInOrder()
    {
        var expected = new (string Key, string Group, string Text, string? Summary)[]
        {
            ("NoMixWholesale", "Combine", "Mayorista con otros tipos de pedido", "Mayorista no se mezcla con otros tipos"),
            ("NoMixCarriers", "Combine", "Pedidos de transportadoras distintas", "Un grupo, una transportadora"),
            ("NoMixCutoffs", "Combine", "Pedidos de cortes de despacho distintos", "Un grupo, un corte de despacho"),
            ("NoMixLocalAndOutOfTown", "Combine", "Pedidos de fuera de la ciudad con pedidos locales", "Locales y de fuera de la ciudad van aparte"),
            ("NoFragileWithBulky", "Carry", "Frágiles con voluminosos", "Frágiles y voluminosos nunca juntos"),
            ("SpecialHandlingAlone", "Carry", "Manipulación especial con otros productos", "Manipulación especial viaja aparte"),
            ("UrgentOrdersFirst", "Priority", "Los urgentes van primero", "Urgentes primero"),
            ("WholesaleAppointmentBeforeCutoff", "Priority", "Mayorista con cita de entrega va antes de su corte", "Mayorista con cita antes de su corte"),
            ("ReleaseOnMaxWait", "Release", "Se cumple el tiempo máximo de espera", null),
            ("ReleaseNearCutoff", "Release", "Falta poco para el corte de despacho", null),
            ("ReleaseOnIdleOperator", "Release", "Hay un operario libre y pedidos esperando", null),
            ("StrictFefo", "Lot", "Respetar FEFO aunque alargue el recorrido", "FEFO siempre, aunque alargue el recorrido"),
            ("OneLotPerProductPerOrder", "Lot", "No mezclar lotes de un producto en un mismo pedido", "Un solo lote por producto en cada pedido"),
            ("ReplanOnUrgentOrder", "Replan", "Entra un pedido urgente", null),
            ("ReplanOnShortLocation", "Replan", "Una ubicación no tiene las unidades esperadas", null),
            ("ReplanOnCancelledOrder", "Replan", "Se cancela un pedido del grupo", null),
        };

        Assert.Equal(
            expected.Select(item => new OperatingProfileRule(item.Key, item.Group)),
            OperatingProfileCatalog.Rules);
        Assert.Equal(expected.Select(item => item.Text), expected.Select(item => OperatingProfileCatalogTexts.Rules[item.Key]));
        Assert.Equal(10, OperatingProfileCatalogTexts.RuleSummaries.Count);
        Assert.Equal(
            expected.Select(item => item.Summary),
            expected.Select(item => OperatingProfileCatalogTexts.RuleSummaries.GetValueOrDefault(item.Key)));
    }

    [Fact]
    public void TheCatalogsCarryGroupNotesAndRuleSummaries()
    {
        var catalogs = OperatingProfileComposer.Catalogs();

        Assert.Equal(
            new RuleGroupCatalogItemDto("Combine", "Pedidos que no se combinan en un mismo grupo", "Incluye transportadora y destino."),
            catalogs.RuleGroups[0]);
        Assert.Null(catalogs.RuleGroups[2].Note);
        Assert.Equal("Mayorista no se mezcla con otros tipos", catalogs.Rules[0].Summary);
        Assert.Equal(("ReleaseOnMaxWait", "Release", null), (catalogs.Rules[8].Key, catalogs.Rules[8].Group, catalogs.Rules[8].Summary));
    }

    [Fact]
    public void SplitPoliciesPutTheDefaultFirst() =>
        AssertCatalog(
            OperatingProfileCatalog.SplitPolicies,
            OperatingProfileCatalogTexts.SplitPolicies,
            ("SplitAny", "Se pueden dividir"),
            ("KeepAllWhole", "Ninguno se divide"),
            ("KeepWholesaleWhole", "Sólo mayorista no se divide"));

    [Fact]
    public void IdMethodsPutTheLabelFirst() =>
        AssertCatalog(
            OperatingProfileCatalog.IdMethods,
            OperatingProfileCatalogTexts.IdMethods,
            ("PrintedLabel", "Etiqueta del pedido"),
            ("ContainerBarcode", "Placa del contenedor"),
            ("NumberedPosition", "Posición numerada"));

    [Fact]
    public void ChecksFollowTheMockup() =>
        AssertCatalog(
            OperatingProfileCatalog.Checks,
            OperatingProfileCatalogTexts.Checks,
            ("ScanEachUnit", "Leer cada unidad al clasificar"),
            ("CountUnits", "Confirmar las cantidades de cada pedido"),
            ("CheckLotAndExpiry", "Revisar lote y vencimiento"),
            ("OnlyCompleteOrders", "Pasar a empaque sólo pedidos completos"));

    [Fact]
    public void PickingModeTextsFollowTheMockup() =>
        AssertCatalog(
            OperatingProfileCatalog.PickingModes,
            OperatingProfileCatalogTexts.PickingModes,
            ("SingleOrder", "Pedido por pedido"),
            ("BatchSortAfter", "Agrupado, clasificando después"),
            ("BatchSortOnCart", "Agrupado, clasificando en el equipo"));

    [Fact]
    public void AllocationsOfferFifoFirstThenNoRule() =>
        AssertCatalog(
            OperatingProfileCatalog.Allocations,
            OperatingProfileCatalogTexts.Allocations,
            ("Fifo", "FIFO: primero lo más antiguo"),
            ("NearestLocation", "Sin regla: la ubicación más cercana"));

    [Fact]
    public void FactSourcesKeepTheirKeysWithShortTexts() =>
        AssertCatalog(
            OperatingProfileCatalog.FactSources,
            OperatingProfileCatalogTexts.FactSources,
            ("OutboundOrders", "Historial de pedidos · 90 días"),
            ("PickTasks", "Tareas de picking · 90 días"));

    /// <summary>Una clave retirada no se vuelve a usar con otro significado, en ningún catálogo del perfil: las versiones guardadas la
    /// siguen trayendo.</summary>
    [Fact]
    public void RetiredKeysAreNoLongerOffered()
    {
        string[] retired =
        [
            "UrgentFirst", "PickAccuracy", "CompleteOrders", "UseEquipmentCapacity",
            "Products", "Equipment", "Staff", "Orders",
            "NoFragileUnderHeavy", "SpecialHandlingByQualifiedStaff", "RespectEquipmentCapacity", "RespectEquipmentRestrictions",
            "OperatorsOnlyInTheirZones", "OperatorsOnlyWithTheirEquipment", "UrgentNeverWaitsForGroup", "NoGroupPastCutoff",
            "KeepUrgentWhole",
            "PositionColor", "PutToLight",
            "WeighOrder", "PhotoOfOrder", "SupervisorReview",
            "Fefo",
        ];
        string[] offered =
        [
            .. OperatingProfileCatalog.Goals,
            .. OperatingProfileCatalog.RuleGroups,
            .. OperatingProfileCatalog.Rules.Select(rule => rule.Key),
            .. OperatingProfileCatalog.SplitPolicies,
            .. OperatingProfileCatalog.IdMethods,
            .. OperatingProfileCatalog.Checks,
            .. OperatingProfileCatalog.PickingModes,
            .. OperatingProfileCatalog.Allocations,
            .. OperatingProfileCatalog.FactSources,
        ];

        Assert.Empty(retired.Intersect(offered, StringComparer.Ordinal));
    }

    [Fact]
    public void PickLocationKindsAreEveryLocationKindButVirtual()
    {
        Assert.Equal(
            Enum.GetValues<LocationKind>().Where(kind => kind != LocationKind.Virtual).Select(kind => kind.ToString()),
            OperatingProfileCatalog.PickLocationKinds);
        Assert.DoesNotContain("Virtual", OperatingProfileCatalog.PickLocationKinds);
    }

    [Fact]
    public void PickingModesAreTheSamePickingModesOfEquipment() =>
        Assert.Equal(Enum.GetNames<PickingMode>(), OperatingProfileCatalog.PickingModes);

    [Fact]
    public void SimulationCatalogsFollowTheCard()
    {
        var catalogs = OperatingProfileComposer.Catalogs();

        static (string, string)[] Pairs(IReadOnlyList<CatalogItemDto> items) => [.. items.Select(item => (item.Key, item.Text))];

        Assert.Equal(
            [("BatchSortAfter", "Clasificando después"), ("BatchSortOnCart", "Clasificando en el equipo")],
            Pairs(catalogs.SimulationModes));
        Assert.Equal(
            [("Proximity", "Cercanía de las ubicaciones"), ("Cutoff", "Corte de despacho"), ("SharedProducts", "Productos compartidos")],
            Pairs(catalogs.SimulationGroupings));
        Assert.Equal([("SShape", "En S por los pasillos"), ("Shortest", "Ruta más corta")], Pairs(catalogs.SimulationRoutes));
        Assert.Equal([("ByZone", "Por zona asignada"), ("Balanced", "Carga equilibrada")], Pairs(catalogs.SimulationAssignments));
        Assert.Equal(
            [
                ("MissingInformation", "Información incompleta"),
                ("Inconsistency", "Inconsistencias"),
                ("InsufficientCapacity", "Capacidad insuficiente"),
                ("DataToValidate", "Datos por validar"),
                ("UnusableStrategy", "Estrategias que no se pueden usar"),
            ],
            Pairs(catalogs.DiagnosisGroups));
        AssertCatalog(
            OperatingProfileCatalog.SimulationDatasets,
            OperatingProfileCatalogTexts.SimulationDatasets,
            (nameof(SimulationDataset.Yesterday), "Ayer"),
            (nameof(SimulationDataset.PeakDayOfMonth), "Día pico del mes"),
            (nameof(SimulationDataset.Last7DaysAverage), "Promedio de los últimos 7 días"));
    }
}
