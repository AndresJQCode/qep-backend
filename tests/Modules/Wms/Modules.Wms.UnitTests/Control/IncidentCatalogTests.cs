using Modules.Wms.Domain.Control;

namespace Modules.Wms.UnitTests.Control;

public sealed class IncidentCatalogTests
{
    [Theory]
    [InlineData(IncidentType.ShortMove)]
    [InlineData(IncidentType.LocationMismatch)]
    [InlineData(IncidentType.UnreadableLabel)]
    public void TheFloorTypesAreResolvedByAccepting(IncidentType type) =>
        Assert.Equal([IncidentResolution.Accept], IncidentCatalog.ResolutionsOf(type));

    // Spec T7 §5.4 pasos 5-6 y §5.5: el faltante y el sobrante del empaque piden un conteo; el cambio del pedido no, y se acepta o (T7c, D-5)
    // se ajusta. El faltante se declara en un Pack; el sobrante, suelto.
    [Fact]
    public void IncidentCatalogHasThePackEntries()
    {
        foreach (var type in new[] { IncidentType.PackShort, IncidentType.PackOver, IncidentType.OrderChanged })
        {
            Assert.False(IncidentCatalog.CanBeRejected(type));
            Assert.False(IncidentCatalog.IsReceiving(type));
        }

        Assert.Equal([IncidentResolution.Accept], IncidentCatalog.ResolutionsOf(IncidentType.PackShort));
        Assert.Equal([IncidentResolution.Accept], IncidentCatalog.ResolutionsOf(IncidentType.PackOver));
        Assert.Equal(
            [IncidentResolution.Accept, IncidentResolution.Adjust], IncidentCatalog.ResolutionsOf(IncidentType.OrderChanged).Order());

        Assert.True(IncidentCatalog.RequestsVerification(IncidentType.PackShort));
        Assert.True(IncidentCatalog.RequestsVerification(IncidentType.PackOver));
        Assert.False(IncidentCatalog.RequestsVerification(IncidentType.OrderChanged));
        Assert.Equal([IncidentType.PackShort], IncidentCatalog.DeclarableOnShort("Pack"));
        Assert.Contains(IncidentType.PackOver, IncidentCatalog.DeclarableStandalone);
        Assert.True(IncidentCatalog.BlocksTheTask(IncidentType.OrderChanged));
        Assert.False(IncidentCatalog.BlocksTheTask(IncidentType.PackShort));
    }

    [Fact]
    public void ASyncConflictIsResolvedByAcceptingItIntoStock() =>
        Assert.Equal([IncidentResolution.AcceptIntoStock], IncidentCatalog.ResolutionsOf(IncidentType.SyncConflict));

    [Fact]
    public void ACountVarianceHasNoResolutionBecauseItsAdjustmentClosesIt() =>
        Assert.Empty(IncidentCatalog.ResolutionsOf(IncidentType.CountVariance));

    [Theory]
    [InlineData(IncidentType.SyncConflict, true)]
    [InlineData(IncidentType.ShortMove, false)]
    [InlineData(IncidentType.LocationMismatch, false)]
    [InlineData(IncidentType.UnreadableLabel, false)]
    [InlineData(IncidentType.CountVariance, false)]
    [InlineData(IncidentType.OverReceipt, false)]
    [InlineData(IncidentType.UnexpectedItem, false)]
    [InlineData(IncidentType.DamagedOnReceipt, false)]
    [InlineData(IncidentType.ShortReceipt, false)]
    [InlineData(IncidentType.LotMissing, true)]
    [InlineData(IncidentType.LateCount, true)]
    public void OnlyTheTypesThatMovedNothingCanBeRejected(IncidentType type, bool expected) =>
        Assert.Equal(expected, IncidentCatalog.CanBeRejected(type));

    [Theory]
    [InlineData(IncidentType.ShortMove, true)]
    [InlineData(IncidentType.LocationMismatch, true)]
    [InlineData(IncidentType.UnreadableLabel, false)]
    [InlineData(IncidentType.CountVariance, false)]
    [InlineData(IncidentType.SyncConflict, false)]
    [InlineData(IncidentType.OverReceipt, false)]
    [InlineData(IncidentType.UnexpectedItem, false)]
    [InlineData(IncidentType.DamagedOnReceipt, false)]
    [InlineData(IncidentType.ShortReceipt, false)]
    [InlineData(IncidentType.LotMissing, false)]
    [InlineData(IncidentType.LateCount, false)]
    public void OnlyAShortAndALocationMismatchRequestAVerification(IncidentType type, bool expected) =>
        Assert.Equal(expected, IncidentCatalog.RequestsVerification(type));

    [Theory]
    [InlineData(IncidentType.OverReceipt)]
    [InlineData(IncidentType.UnexpectedItem)]
    public void QuarantinedGoodsAreAcceptedOrReturned(IncidentType type) =>
        Assert.Equal(
            [IncidentResolution.AcceptIntoStock, IncidentResolution.ReturnToSupplier],
            IncidentCatalog.ResolutionsOf(type).Order());

    [Fact]
    public void DamagedGoodsAreReturnedWrittenOffOrAccepted() =>
        Assert.Equal(
            [IncidentResolution.Accept, IncidentResolution.ReturnToSupplier, IncidentResolution.WriteOff],
            IncidentCatalog.ResolutionsOf(IncidentType.DamagedOnReceipt).Order());

    [Fact]
    public void AShortReceiptIsOnlyAccepted() =>
        Assert.Equal([IncidentResolution.Accept], IncidentCatalog.ResolutionsOf(IncidentType.ShortReceipt));

    [Fact]
    public void ALotMissingIsCompletedOrRejected()
    {
        Assert.Equal([IncidentResolution.CompleteLot], IncidentCatalog.ResolutionsOf(IncidentType.LotMissing));
        Assert.True(IncidentCatalog.CanBeRejected(IncidentType.LotMissing));
    }

    [Fact]
    public void ALateCountIsAcceptedIntoStockOrRejected()
    {
        Assert.Equal([IncidentResolution.AcceptIntoStock], IncidentCatalog.ResolutionsOf(IncidentType.LateCount));
        Assert.True(IncidentCatalog.CanBeRejected(IncidentType.LateCount));
    }

    [Fact]
    public void OnlyTheSixReceivingTypesAreReceiving()
    {
        var receiving = Enum.GetValues<IncidentType>().Where(IncidentCatalog.IsReceiving).Order().ToArray();

        Assert.Equal(
            [
                IncidentType.OverReceipt,
                IncidentType.UnexpectedItem,
                IncidentType.DamagedOnReceipt,
                IncidentType.ShortReceipt,
                IncidentType.LotMissing,
                IncidentType.LateCount,
            ],
            receiving);
    }

    [Fact]
    public void AMoveTaskDeclaresAShortOrALocationMismatch() =>
        Assert.Equal(
            [IncidentType.ShortMove, IncidentType.LocationMismatch],
            IncidentCatalog.DeclarableOnShort("Move").Order());

    // T6 §5.5.2: el faltante en el bin de un picking. Como ShortMove: se acepta, no se descarta y pide un Count ciego del bin.
    [Fact]
    public void IncidentCatalogShortPickHasAnEntry()
    {
        Assert.Equal([IncidentResolution.Accept], IncidentCatalog.ResolutionsOf(IncidentType.ShortPick));
        Assert.False(IncidentCatalog.CanBeRejected(IncidentType.ShortPick));
        Assert.True(IncidentCatalog.RequestsVerification(IncidentType.ShortPick));
        Assert.False(IncidentCatalog.IsReceiving(IncidentType.ShortPick));
        Assert.DoesNotContain(IncidentType.ShortPick, IncidentCatalog.DeclarableStandalone);
    }

    [Fact]
    public void ShortPickAndLocationMismatchAreDeclarableOnAPick()
    {
        Assert.Equal(
            [IncidentType.LocationMismatch, IncidentType.ShortPick],
            IncidentCatalog.DeclarableOnShort("Pick").Order());
        // Cada tipo de tarea declara lo suyo: un movimiento no declara el faltante de un picking.
        Assert.DoesNotContain(IncidentType.ShortPick, IncidentCatalog.DeclarableOnShort("Move"));
        Assert.DoesNotContain(IncidentType.ShortMove, IncidentCatalog.DeclarableOnShort("Pick"));
    }

    [Theory]
    [InlineData("Count")]
    [InlineData("")]
    public void AnyOtherTaskTypeDeclaresNothingOnAShort(string taskType) =>
        Assert.Empty(IncidentCatalog.DeclarableOnShort(taskType));

    [Fact]
    public void AnUnreadableLabelALocationMismatchAndAPackOverCanBeReportedAlone() =>
        Assert.Equal(
            [IncidentType.LocationMismatch, IncidentType.UnreadableLabel, IncidentType.PackOver],
            IncidentCatalog.DeclarableStandalone.Order());

    [Theory]
    [InlineData(IncidentType.LocationFull)]
    [InlineData(IncidentType.QtyMismatch)]
    public void LocationFullAndQtyMismatchOnlyResolveWithAccept(IncidentType type)
    {
        Assert.Equal([IncidentResolution.Accept], IncidentCatalog.ResolutionsOf(type));
        // Sólo se aceptan, no se descartan; y las dos piden un Count ciego que verifique la ubicación.
        Assert.False(IncidentCatalog.CanBeRejected(type));
        Assert.True(IncidentCatalog.RequestsVerification(type));
        Assert.False(IncidentCatalog.IsReceiving(type));
        Assert.DoesNotContain(type, IncidentCatalog.DeclarableStandalone);
    }

    [Fact]
    public void DeclarableOnShortForPutawayIsQtyMismatch()
    {
        Assert.Equal([IncidentType.QtyMismatch], IncidentCatalog.DeclarableOnShort("Putaway"));
        // Y un Move no declara la diferencia de un putaway: cada tipo de tarea declara lo suyo.
        Assert.DoesNotContain(IncidentType.QtyMismatch, IncidentCatalog.DeclarableOnShort("Move"));
        Assert.DoesNotContain(IncidentType.ShortMove, IncidentCatalog.DeclarableOnShort("Putaway"));
        Assert.DoesNotContain(IncidentType.LocationMismatch, IncidentCatalog.DeclarableOnShort("Putaway"));
        // El bin lleno tiene su propia acción: no se declara con short.
        Assert.DoesNotContain(IncidentType.LocationFull, IncidentCatalog.DeclarableOnShort("Putaway"));
    }

    // Spec T7 §5.10 (D-17): el producto equivocado nace del empaque, bloquea la tarea y sólo se acepta (lo cierra su Exchange, o el supervisor
    // a mano); no pide conteo por catálogo (D-18 lo pide sólo cuando el ledger no respalda el origen) ni se declara suelto ni con short.
    [Fact]
    public void IncidentCatalogHasTheWrongItemEntry()
    {
        Assert.Equal([IncidentResolution.Accept], IncidentCatalog.ResolutionsOf(IncidentType.WrongItemPicked));
        Assert.False(IncidentCatalog.CanBeRejected(IncidentType.WrongItemPicked));
        Assert.False(IncidentCatalog.RequestsVerification(IncidentType.WrongItemPicked));
        Assert.False(IncidentCatalog.IsReceiving(IncidentType.WrongItemPicked));
        Assert.True(IncidentCatalog.BlocksTheTask(IncidentType.WrongItemPicked));
        Assert.DoesNotContain(IncidentType.WrongItemPicked, IncidentCatalog.DeclarableStandalone);
        Assert.DoesNotContain(IncidentType.WrongItemPicked, IncidentCatalog.DeclarableOnShort("Pack"));
        // Una Exchange declara como un movimiento.
        Assert.Equal([IncidentType.ShortMove, IncidentType.LocationMismatch], IncidentCatalog.DeclarableOnShort("Exchange").Order());
    }

    // Spec T8 §5.4: un CrossDock lleva una asignación desde el muelle, como un Replenish: declara como un movimiento.
    [Fact]
    public void ACrossDockDeclaresLikeAMove() =>
        Assert.Equal(
            [IncidentType.ShortMove, IncidentType.LocationMismatch],
            IncidentCatalog.DeclarableOnShort(nameof(Modules.Wms.Domain.Tasks.WarehouseTaskType.CrossDock)).Order());

    [Fact]
    public void ThereAreEighteenTypes() => Assert.Equal(18, Enum.GetValues<IncidentType>().Length);

    // Un tipo nuevo sin fila en el catálogo se pone en rojo aquí, no en producción.
    [Fact]
    public void EveryTypeHasAnEntry()
    {
        foreach (var type in Enum.GetValues<IncidentType>())
        {
            var exception = Record.Exception(() =>
            {
                _ = IncidentCatalog.ResolutionsOf(type);
                _ = IncidentCatalog.CanBeRejected(type);
                _ = IncidentCatalog.RequestsVerification(type);
            });

            Assert.True(exception is null, $"{type} has no catalog entry: {exception?.Message}");
        }

        Assert.Empty(IncidentCatalog.DeclarableOnShort("Move").Except(Enum.GetValues<IncidentType>()));
        Assert.Empty(IncidentCatalog.DeclarableOnShort("Putaway").Except(Enum.GetValues<IncidentType>()));
        Assert.Empty(IncidentCatalog.DeclarableOnShort("Pick").Except(Enum.GetValues<IncidentType>()));
        Assert.Empty(IncidentCatalog.DeclarableStandalone.Except(Enum.GetValues<IncidentType>()));
    }
}
