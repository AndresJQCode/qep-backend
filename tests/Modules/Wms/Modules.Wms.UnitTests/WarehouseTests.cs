using System.Diagnostics;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests;

public sealed class WarehouseTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Tenant = Guid.CreateVersion7();

    internal static Warehouse NewWarehouse(string code = "BOG") =>
        Warehouse.Create(WarehouseId.New(), Tenant, code, "Bogotá", null, Now);

    // Spec T8 §5.8 (D-6): el cruce nace apagado con 24 h de umbral, y cambiarlo sube la versión de la bodega sólo si algo cambió.
    [Fact]
    public void SetCrossDockBumpsTheVersionOnlyOnChange()
    {
        var warehouse = NewWarehouse();
        Assert.Equal((false, (short)24), (warehouse.CrossDockEnabled, warehouse.CrossDockMaxWaitHours));
        var version = warehouse.Version;
        var later = Now.AddHours(1);

        Assert.False(warehouse.SetCrossDock(false, 24, later));
        Assert.Equal((version, Now), (warehouse.Version, warehouse.UpdatedAt));

        Assert.True(warehouse.SetCrossDock(true, 24, later));
        Assert.Equal((true, version + 1, later), (warehouse.CrossDockEnabled, warehouse.Version, warehouse.UpdatedAt));

        Assert.True(warehouse.SetCrossDock(true, 48, later));
        Assert.Equal(((short)48, version + 2), (warehouse.CrossDockMaxWaitHours, warehouse.Version));

        Assert.False(warehouse.SetCrossDock(true, 48, later));
        Assert.Equal(version + 2, warehouse.Version);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(169)]
    public void SetCrossDockRejectsHoursOutsideTheRange(int hours) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => NewWarehouse().SetCrossDock(true, hours, Now));

    [Fact]
    public void CreatingAWarehouseCreatesTheFourVirtualsAndTheReceivingDock()
    {
        var warehouse = NewWarehouse();

        // Las cuatro virtuales, la zona de recepción, su muelle y la mano del operario (T6). Códigos en español (spec
        // 2026-12-04, semilla inicial, D-3): se escriben literales para que un cambio de LocationCodes no pase en silencio.
        Assert.Equal(7, warehouse.Locations.Count);
        foreach (var (code, role) in new[]
        {
            ("PROVEEDOR", LocationRole.Supplier), ("CLIENTE", LocationRole.Customer),
            ("AJUSTE", LocationRole.Adjustment), ("TRANSITO", LocationRole.Transit),
        })
        {
            var virtualLocation = warehouse.VirtualLocation(role);
            Assert.Equal(code, virtualLocation.Code);
            Assert.True(virtualLocation.IsVirtual);
            Assert.Equal(LocationKind.Virtual, virtualLocation.Kind);
            Assert.False(virtualLocation.AllowsStorage);
            Assert.False(virtualLocation.AllowsPicking);
            Assert.Null(virtualLocation.ParentId);
            Assert.Equal($"BOG/{code}", virtualLocation.Path);
        }

        var zone = Assert.Single(warehouse.Locations, l => l.Code == "RECEPCION");
        Assert.Equal(LocationKind.Zone, zone.Kind);
        Assert.Equal(LocationRole.Receiving, zone.Role);
        Assert.False(zone.IsVirtual);
        Assert.Equal("BOG/RECEPCION", zone.Path);

        var dock = Assert.Single(warehouse.Locations, l => l.Code == "REC-01");
        Assert.Equal(LocationKind.Dock, dock.Kind);
        Assert.Equal(LocationRole.Receiving, dock.Role);
        Assert.Equal(zone.Id, dock.ParentId);
        Assert.Equal("BOG/RECEPCION/REC-01", dock.Path);
        Assert.True(dock.AllowsStorage);
    }

    // AddLocation busca el código y el padre recorriendo la lista, así que el alta de un bloque crece con el cuadrado de
    // las ubicaciones. Con el tope de un bloque tarda hoy unos 0,1 s: el límite avisa si ese recorrido se vuelve mucho más caro.
    [Fact]
    public void AddingTheCapOfLocationsStaysUnderTenSeconds()
    {
        var warehouse = NewWarehouse();
        var zone = AddZone(warehouse);
        var aisle = AddNode(warehouse, zone, "P1", LocationKind.Aisle);
        var rack = AddNode(warehouse, aisle, "E1", LocationKind.Rack);
        var level = AddNode(warehouse, rack, "N1", LocationKind.Level);
        var codes = Enumerable.Range(1, RackBlockPlan.MaxLocations).Select(number => $"B{number}").ToArray();
        var before = warehouse.Locations.Count;

        var stopwatch = Stopwatch.StartNew();
        foreach (var code in codes)
        {
            AddNode(warehouse, level, code, LocationKind.Bin);
        }

        stopwatch.Stop();

        Assert.Equal(before + RackBlockPlan.MaxLocations, warehouse.Locations.Count);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"Tardó {stopwatch.Elapsed.TotalSeconds:0.000} s.");
    }

    [Fact]
    public void TheCodeIsNormalizedToUpperCaseAndValidated()
    {
        Assert.Equal("BOG", NewWarehouse(" bog ").Code);

        var error = Assert.Throws<WmsDomainException>(() => NewWarehouse("bo g"));
        Assert.Equal(WmsErrorCodes.WarehouseCodeInvalid, error.Code);
    }

    [Fact]
    public void RemovingAVirtualLocationIsRejected()
    {
        var warehouse = NewWarehouse();

        var error = Assert.Throws<WmsDomainException>(() => warehouse.RemoveLocation(warehouse.VirtualLocation(LocationRole.Transit).Id));

        Assert.Equal(WmsErrorCodes.LocationVirtualImmutable, error.Code);
    }

    [Theory]
    [InlineData(LocationCodes.ReceivingZone)]
    [InlineData(LocationCodes.ReceivingDock)]
    public void RemovingTheReceivingZoneOrItsDockIsRejectedAsImmutable(string code)
    {
        var warehouse = NewWarehouse();
        var location = warehouse.Locations.Single(l => l.Code == code);

        var error = Assert.Throws<WmsDomainException>(() => warehouse.RemoveLocation(location.Id));

        // RF-003: la zona y el muelle de recepción nacen con la bodega y no se borran, igual que las virtuales.
        Assert.Equal(WmsErrorCodes.LocationVirtualImmutable, error.Code);
        Assert.NotNull(warehouse.FindLocation(location.Id));
    }

    [Fact]
    public void CreatingAWarehouseRecordsTheReceivingZoneAndDockIds()
    {
        var warehouse = NewWarehouse();

        var zone = warehouse.Locations.Single(l => l.Code == LocationCodes.ReceivingZone);
        var dock = warehouse.Locations.Single(l => l.Code == "REC-01");

        Assert.Equal(zone.Id, warehouse.ReceivingZoneId);
        Assert.Equal(dock.Id, warehouse.ReceivingDockId);
    }

    [Fact]
    public void TheReceivingDockIsNeverAPackingStationEvenWithThePackingRole()
    {
        var warehouse = NewWarehouse();
        var dock = warehouse.Locations.Single(l => l.Code == "REC-01");

        warehouse.UpdateLocation(
            dock.Id, dock.ParentId, dock.Code, dock.Kind, LocationRole.Packing, false, false,
            dock.Capacity, dock.PutawayPriority, [], dock.Status, Now);

        // Riesgo T8 #5: la recepción sigue descargando en el muelle aunque le editen el rol; si contara como estación, el
        // picking entregaría ahí y la mercancía surtida se mezclaría con la recibida que espera cross-docking.
        Assert.False(warehouse.IsPackingStation(dock.Id));
        Assert.False(warehouse.HasActivePackingStation);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheReceivingZoneAndDockStayProtectedAfterBeingRenamed(bool renameTheDock)
    {
        var warehouse = NewWarehouse();
        var zone = warehouse.Locations.Single(l => l.Code == LocationCodes.ReceivingZone);
        var dock = warehouse.Locations.Single(l => l.Code == "REC-01");
        var target = renameTheDock ? dock : zone;

        warehouse.UpdateLocation(
            target.Id, target.ParentId, "RENAMED", target.Kind, target.Role, target.AllowsStorage, target.AllowsPicking,
            target.Capacity, target.PutawayPriority, [], target.Status, Now);

        // G-11: la protección va por identidad; cambiarle el código no la quita.
        var error = Assert.Throws<WmsDomainException>(() => warehouse.RemoveLocation(target.Id));
        Assert.Equal(WmsErrorCodes.LocationVirtualImmutable, error.Code);
        Assert.NotNull(warehouse.FindLocation(target.Id));
    }

    [Fact]
    public void ANewLocationCalledLikeTheOriginalDockIsNotProtected()
    {
        var warehouse = NewWarehouse();
        var zone = warehouse.Locations.Single(l => l.Code == LocationCodes.ReceivingZone);
        var dock = warehouse.Locations.Single(l => l.Code == "REC-01");
        warehouse.UpdateLocation(
            dock.Id, dock.ParentId, "MUELLE-1", dock.Kind, dock.Role, dock.AllowsStorage, dock.AllowsPicking,
            dock.Capacity, dock.PutawayPriority, [], dock.Status, Now);

        var impostor = warehouse.AddLocation(
            LocationId.New(), zone.Id, "REC-01", LocationKind.Dock, LocationRole.Storage, true, false, LocationCapacity.None, 0, [], Now);
        warehouse.RemoveLocation(impostor.Id);

        Assert.Null(warehouse.FindLocation(impostor.Id));
        Assert.NotNull(warehouse.FindLocation(dock.Id));
    }

    [Fact]
    public void RemovingAnEmptyBinWorks()
    {
        var warehouse = NewWarehouse();
        var zone = warehouse.AddLocation(LocationId.New(), null, "A", LocationKind.Zone, LocationRole.Storage, false, false, LocationCapacity.None, 0, [], Now);
        var bin = warehouse.AddLocation(LocationId.New(), zone.Id, "B1", LocationKind.Bin, LocationRole.Storage, true, true, LocationCapacity.None, 0, [], Now);

        warehouse.RemoveLocation(bin.Id);

        Assert.Null(warehouse.FindLocation(bin.Id));
        Assert.NotNull(warehouse.FindLocation(zone.Id));
    }

    [Fact]
    public void UpdateBumpsTheVersion()
    {
        var warehouse = NewWarehouse();
        var before = warehouse.Version;
        var cityId = Guid.CreateVersion7();

        warehouse.Update("Bogotá norte", cityId, false, Now.AddHours(1));

        Assert.Equal(before + 1, warehouse.Version);
        Assert.Equal("Bogotá norte", warehouse.Name);
        Assert.Equal(cityId, warehouse.CityId);
        Assert.False(warehouse.IsActive);
        Assert.Equal(Now.AddHours(1), warehouse.UpdatedAt);
    }

    [Fact]
    public void MarkingPrincipalSetsTheFlag()
    {
        var warehouse = NewWarehouse();
        Assert.False(warehouse.IsPrincipal);
        var before = warehouse.Version;

        warehouse.MarkPrincipal(Now.AddHours(1));

        Assert.True(warehouse.IsPrincipal);
        Assert.Equal(before + 1, warehouse.Version);
        Assert.Equal(Now.AddHours(1), warehouse.UpdatedAt);

        warehouse.ClearPrincipal(Now.AddHours(2));

        Assert.False(warehouse.IsPrincipal);
        Assert.Equal(before + 2, warehouse.Version);
    }

    [Fact]
    public void AnInactiveWarehouseCannotBecomePrincipal()
    {
        var warehouse = NewWarehouse();
        warehouse.Update("Bogotá", null, false, Now);
        var version = warehouse.Version;

        var error = Assert.Throws<WmsDomainException>(() => warehouse.MarkPrincipal(Now));

        Assert.Equal("wms.warehouse.inactive_cannot_be_principal", error.Code);
        Assert.Equal(WmsErrorCodes.WarehouseInactiveCannotBePrincipal, error.Code);
        Assert.False(warehouse.IsPrincipal);
        Assert.Equal(version, warehouse.Version);
    }

    [Fact]
    public void DeactivatingThePrincipalIsRejected()
    {
        var warehouse = NewWarehouse();
        warehouse.MarkPrincipal(Now);

        var error = Assert.Throws<WmsDomainException>(() => warehouse.Update("Bogotá", null, false, Now));

        Assert.Equal("wms.warehouse.principal_cannot_be_deactivated", error.Code);
        Assert.Equal(WmsErrorCodes.WarehousePrincipalCannotBeDeactivated, error.Code);
        Assert.True(warehouse.IsActive);
        // Seguir activa sí se puede: sólo desactivarla se rechaza.
        warehouse.Update("Bogotá norte", null, true, Now);
        Assert.Equal("Bogotá norte", warehouse.Name);
    }

    [Fact]
    public void EnsureGeneralLocationCreatesARootStorageBinThatAllowsPicking()
    {
        var warehouse = NewWarehouse();
        Assert.Null(warehouse.GeneralLocationId);

        var general = warehouse.EnsureGeneralLocation(Now);

        Assert.Equal("GENERAL", general.Code);
        Assert.Equal(LocationKind.Bin, general.Kind);
        Assert.Equal(LocationRole.Storage, general.Role);
        Assert.Null(general.ParentId);
        Assert.False(general.IsVirtual);
        Assert.True(general.AllowsStorage);
        Assert.True(general.AllowsPicking);
        Assert.Equal("BOG/GENERAL", general.Path);
        Assert.Equal(general.Id, warehouse.GeneralLocationId);
        Assert.Same(general, warehouse.FindLocation(general.Id));
    }

    [Fact]
    public void EnsureGeneralLocationTakesTheNextFreeCode()
    {
        var warehouse = NewWarehouse();
        warehouse.AddLocation(LocationId.New(), null, "GENERAL", LocationKind.Zone, LocationRole.Storage, false, false, LocationCapacity.None, 0, [], Now);

        Assert.Equal("GENERAL-1", warehouse.EnsureGeneralLocation(Now).Code);

        var other = NewWarehouse("MED");
        other.AddLocation(LocationId.New(), null, "GENERAL", LocationKind.Zone, LocationRole.Storage, false, false, LocationCapacity.None, 0, [], Now);
        other.AddLocation(LocationId.New(), null, "GENERAL-1", LocationKind.Zone, LocationRole.Storage, false, false, LocationCapacity.None, 0, [], Now);
        Assert.Equal("GENERAL-2", other.EnsureGeneralLocation(Now).Code);
    }

    [Fact]
    public void EnsureGeneralLocationIsIdempotent()
    {
        var warehouse = NewWarehouse();

        var first = warehouse.EnsureGeneralLocation(Now);
        var count = warehouse.Locations.Count;
        var second = warehouse.EnsureGeneralLocation(Now.AddMinutes(1));

        Assert.Same(first, second);
        Assert.Equal(count, warehouse.Locations.Count);
    }

    [Fact]
    public void CreateAddsOneHandlingLocation()
    {
        var warehouse = NewWarehouse();

        var handling = Assert.Single(warehouse.Locations, l => l.Role == LocationRole.Handling);
        Assert.Equal("EN-MANO", handling.Code);
        Assert.Equal(LocationKind.Bin, handling.Kind);
        Assert.False(handling.IsVirtual);
        Assert.False(handling.AllowsStorage);
        Assert.False(handling.AllowsPicking);
        Assert.False(handling.AllowsNegative);
        Assert.Null(handling.ParentId);
        Assert.Equal("BOG/EN-MANO", handling.Path);
        Assert.Equal(handling.Id, warehouse.HandlingLocationId);
    }

    [Fact]
    public void HandlingTakesTheFirstFreeCode()
    {
        // Una bodega de un pod viejo (V-20): sin la mano del operario, y el usuario ya usó EN-MANO.
        var warehouse = WithoutHandling(NewWarehouse());
        warehouse.AddLocation(LocationId.New(), null, "EN-MANO", LocationKind.Zone, LocationRole.Storage, false, false, LocationCapacity.None, 0, [], Now);

        Assert.Equal("EN-MANO-1", warehouse.EnsureHandlingLocation(Now).Code);

        // Y si también usó EN-MANO-1, la siguiente libre.
        var other = WithoutHandling(NewWarehouse("MED"));
        other.AddLocation(LocationId.New(), null, "EN-MANO", LocationKind.Zone, LocationRole.Storage, false, false, LocationCapacity.None, 0, [], Now);
        other.AddLocation(LocationId.New(), null, "EN-MANO-1", LocationKind.Zone, LocationRole.Storage, false, false, LocationCapacity.None, 0, [], Now);

        var handling = other.EnsureHandlingLocation(Now);

        Assert.Equal("EN-MANO-2", handling.Code);
        Assert.Equal(LocationRole.Handling, handling.Role);
        Assert.Equal(handling.Id, other.HandlingLocationId);
    }

    [Fact]
    public void EnsureHandlingLocationIsIdempotent()
    {
        var warehouse = WithoutHandling(NewWarehouse());
        var version = warehouse.Version;

        var first = warehouse.EnsureHandlingLocation(Now.AddMinutes(1));
        var count = warehouse.Locations.Count;
        var second = warehouse.EnsureHandlingLocation(Now.AddMinutes(2));

        Assert.Same(first, second);
        Assert.Equal(count, warehouse.Locations.Count);
        Assert.Single(warehouse.Locations, l => l.Role == LocationRole.Handling);
        Assert.Equal(version + 1, warehouse.Version);
        Assert.Equal(Now.AddMinutes(1), warehouse.UpdatedAt);

        // La de una bodega nueva ya existe: no sube la versión.
        var fresh = NewWarehouse();
        var freshVersion = fresh.Version;
        Assert.Equal(fresh.HandlingLocationId, fresh.EnsureHandlingLocation(Now.AddMinutes(1)).Id);
        Assert.Equal(freshVersion, fresh.Version);
    }

    [Fact]
    public void HandlingCannotBeEditedOrRemoved()
    {
        var warehouse = NewWarehouse();
        var handling = warehouse.FindLocation(warehouse.HandlingLocationId!.Value)!;

        var update = Assert.Throws<WmsDomainException>(() => warehouse.UpdateLocation(
            handling.Id, handling.ParentId, handling.Code, handling.Kind, LocationRole.Storage, false, false,
            handling.Capacity, handling.PutawayPriority, [], handling.Status, Now));
        Assert.Equal(WmsErrorCodes.LocationVirtualImmutable, update.Code);

        var remove = Assert.Throws<WmsDomainException>(() => warehouse.RemoveLocation(handling.Id));
        Assert.Equal(WmsErrorCodes.LocationVirtualImmutable, remove.Code);
        Assert.NotNull(warehouse.FindLocation(handling.Id));

        // Se protege por identidad, no por código: una ubicación del usuario llamada HANDLING se edita y se borra.
        var old = WithoutHandling(NewWarehouse("MED"));
        var impostor = old.AddLocation(
            LocationId.New(), null, LocationCodes.Handling, LocationKind.Zone, LocationRole.Storage, false, false, LocationCapacity.None, 0, [], Now);
        old.EnsureHandlingLocation(Now);
        old.UpdateLocation(
            impostor.Id, null, LocationCodes.Handling, LocationKind.Zone, LocationRole.Picking, false, false, LocationCapacity.None, 1, [],
            LocationStatus.Active, Now);
        old.RemoveLocation(impostor.Id);
        Assert.Null(old.FindLocation(impostor.Id));
    }

    // Spec 2026-12-07 (mesa de trabajo) criterio 2: la ubicación de una mesa nueva sin código toma el primer MESA-NN libre.
    private static Location AddZone(Warehouse warehouse) =>
        warehouse.AddLocation(LocationId.New(), null, "A", LocationKind.Zone, LocationRole.Storage, false, false, LocationCapacity.None, 0, [], Now);

    private static Location AddNode(Warehouse warehouse, Location parent, string code, LocationKind kind) =>
        warehouse.AddLocation(LocationId.New(), parent.Id, code, kind, LocationRole.Storage, false, false, LocationCapacity.None, 0, [], Now);

    private static void AddPackingBin(Warehouse warehouse, Location zone, string code) =>
        warehouse.AddLocation(LocationId.New(), zone.Id, code, LocationKind.Bin, LocationRole.Packing, false, false, LocationCapacity.None, 0, [], Now);

    [Fact]
    public void StationLocationCodeStartsAtMesa01() => Assert.Equal("MESA-01", NewWarehouse().NextStationLocationCode());

    [Fact]
    public void StationLocationCodeTakesTheFirstFreeNumber()
    {
        var warehouse = NewWarehouse();
        var zone = AddZone(warehouse);
        AddPackingBin(warehouse, zone, "MESA-01");
        AddPackingBin(warehouse, zone, "MESA-03");

        Assert.Equal("MESA-02", warehouse.NextStationLocationCode());

        AddPackingBin(warehouse, zone, "MESA-02");
        Assert.Equal("MESA-04", warehouse.NextStationLocationCode());
    }

    [Fact]
    public void StationLocationCodeSeesALowercaseCodeAsTaken()
    {
        var warehouse = NewWarehouse();
        AddPackingBin(warehouse, AddZone(warehouse), "mesa-01");

        Assert.Equal("MESA-02", warehouse.NextStationLocationCode());
    }

    [Fact]
    public void StationLocationCodePassesNinetyNine()
    {
        var warehouse = NewWarehouse();
        var zone = AddZone(warehouse);
        for (var number = 1; number <= 99; number++)
        {
            AddPackingBin(warehouse, zone, $"MESA-{number:00}");
        }

        Assert.Equal("MESA-100", warehouse.NextStationLocationCode());
    }

    [Fact]
    public void StationLocationCodeDoesNotCreateAnything()
    {
        var warehouse = NewWarehouse();
        var count = warehouse.Locations.Count;

        var first = warehouse.NextStationLocationCode();
        var second = warehouse.NextStationLocationCode();

        Assert.Equal(first, second);
        Assert.Equal(count, warehouse.Locations.Count);
    }

    [Fact]
    public void HandlingRoleCannotBeSetThroughTheApi()
    {
        var warehouse = NewWarehouse();
        var zone = warehouse.AddLocation(LocationId.New(), null, "A", LocationKind.Zone, LocationRole.Storage, false, false, LocationCapacity.None, 0, [], Now);

        var add = Assert.Throws<WmsDomainException>(() => warehouse.AddLocation(
            LocationId.New(), zone.Id, "B1", LocationKind.Bin, LocationRole.Handling, false, false, LocationCapacity.None, 0, [], Now));
        Assert.Equal(WmsErrorCodes.LocationRoleNotAllowed, add.Code);

        var update = Assert.Throws<WmsDomainException>(() => warehouse.UpdateLocation(
            zone.Id, null, "A", LocationKind.Zone, LocationRole.Handling, false, false, LocationCapacity.None, 0, [],
            LocationStatus.Active, Now));
        Assert.Equal(WmsErrorCodes.LocationRoleNotAllowed, update.Code);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void PackingNeverAllowsStorageOrPicking(bool allowsStorage, bool allowsPicking)
    {
        var warehouse = NewWarehouse();
        var zone = warehouse.AddLocation(LocationId.New(), null, "A", LocationKind.Zone, LocationRole.Storage, false, false, LocationCapacity.None, 0, [], Now);

        var add = Assert.Throws<WmsDomainException>(() => warehouse.AddLocation(
            LocationId.New(), zone.Id, "PACK-1", LocationKind.Bin, LocationRole.Packing, allowsStorage, allowsPicking,
            LocationCapacity.None, 0, [], Now));
        Assert.Equal(WmsErrorCodes.LocationRoleNotAllowed, add.Code);

        var pack = warehouse.AddLocation(
            LocationId.New(), zone.Id, "PACK-1", LocationKind.Bin, LocationRole.Packing, false, false, LocationCapacity.None, 0, [], Now);
        Assert.Equal(LocationRole.Packing, pack.Role);

        var update = Assert.Throws<WmsDomainException>(() => warehouse.UpdateLocation(
            pack.Id, zone.Id, "PACK-1", LocationKind.Bin, LocationRole.Packing, allowsStorage, allowsPicking,
            LocationCapacity.None, 0, [], LocationStatus.Active, Now));
        Assert.Equal(WmsErrorCodes.LocationRoleNotAllowed, update.Code);
    }

    // Spec 2026-12-05 (país de la bodega) §4.1: la firma con Guid? cityId es el atajo del carril colombiano.
    [Fact]
    public void CreateWithoutLocalityIsColombian()
    {
        var cityId = Guid.CreateVersion7();

        var warehouse = Warehouse.Create(WarehouseId.New(), Tenant, "BOG", "Bogotá", cityId, Now);

        Assert.Equal("CO", warehouse.Country);
        Assert.Equal(Warehouse.ColombiaCountryCode, warehouse.Country);
        Assert.Equal(cityId, warehouse.CityId);
        Assert.Null(warehouse.CityName);
        Assert.Null(warehouse.RegionId);
    }

    [Fact]
    public void ACountryIsStoredUppercase()
    {
        var warehouse = Warehouse.Create(
            WarehouseId.New(), Tenant, "MAD", "Madrid", new WarehouseLocality(" es ", null, null, null), Now);

        Assert.Equal("ES", warehouse.Country);
    }

    [Fact]
    public void AForeignCityNameIsTrimmedAndBlankIsNull()
    {
        var regionId = Guid.CreateVersion7();

        var named = Warehouse.Create(
            WarehouseId.New(), Tenant, "MAD", "Madrid", new WarehouseLocality("ES", null, "  Madrid  ", regionId), Now);
        var blank = Warehouse.Create(
            WarehouseId.New(), Tenant, "SEV", "Sevilla", new WarehouseLocality("ES", null, "   ", null), Now);

        Assert.Equal(("Madrid", regionId), (named.CityName, named.RegionId));
        Assert.Null(named.CityId);
        Assert.Null(blank.CityName);
        Assert.Null(blank.RegionId);
    }

    // Red del dominio: el validador cubre cada caso con su campo, así que acá basta una ArgumentException (no un código nuevo).
    [Fact]
    public void AColombianLocalityRejectsCityNameAndRegion()
    {
        Assert.ThrowsAny<ArgumentException>(() => Warehouse.Create(
            WarehouseId.New(), Tenant, "BOG", "Bogotá", new WarehouseLocality("CO", null, "Bogotá", null), Now));
        Assert.ThrowsAny<ArgumentException>(() => Warehouse.Create(
            WarehouseId.New(), Tenant, "BOG", "Bogotá", new WarehouseLocality("CO", null, null, Guid.CreateVersion7()), Now));
        Assert.ThrowsAny<ArgumentException>(() => Warehouse.Create(
            WarehouseId.New(), Tenant, "BOG", "Bogotá", new WarehouseLocality("CO", null, null, Guid.Empty), Now));
    }

    [Fact]
    public void AForeignLocalityRejectsACityId()
    {
        Assert.ThrowsAny<ArgumentException>(() => Warehouse.Create(
            WarehouseId.New(), Tenant, "MAD", "Madrid", new WarehouseLocality("ES", Guid.CreateVersion7(), null, null), Now));
        Assert.ThrowsAny<ArgumentException>(() => Warehouse.Create(
            WarehouseId.New(), Tenant, "MAD", "Madrid", new WarehouseLocality("ES", null, null, Guid.Empty), Now));
        Assert.ThrowsAny<ArgumentException>(() => Warehouse.Create(
            WarehouseId.New(), Tenant, "MAD", "Madrid", new WarehouseLocality("ES", null, new string('a', 121), null), Now));
        Assert.ThrowsAny<ArgumentException>(() => Warehouse.Create(
            WarehouseId.New(), Tenant, "MAD", "Madrid", new WarehouseLocality("E1", null, null, null), Now));
        Assert.ThrowsAny<ArgumentException>(() => Warehouse.Create(
            WarehouseId.New(), Tenant, "MAD", "Madrid", new WarehouseLocality("ESP", null, null, null), Now));
    }

    [Fact]
    public void UpdateMovesAWarehouseFromSpainToColombiaAndClearsCityNameAndRegion()
    {
        var warehouse = Warehouse.Create(
            WarehouseId.New(), Tenant, "MAD", "Madrid", new WarehouseLocality("ES", null, "Madrid", Guid.CreateVersion7()), Now);
        var before = warehouse.Version;
        var cityId = Guid.CreateVersion7();

        warehouse.Update("Bogotá", WarehouseLocality.Colombian(cityId), true, Now.AddHours(1));

        Assert.Equal(("CO", cityId), (warehouse.Country, warehouse.CityId));
        Assert.Null(warehouse.CityName);
        Assert.Null(warehouse.RegionId);
        Assert.Equal(before + 1, warehouse.Version);
    }

    // Tarjeta 974: lo esperado de un conteo por RFID suma todo lo que cuelga de la estantería, también lo bloqueado.
    [Fact]
    public void TheSubtreeOfARackIsItselfItsLevelsAndItsBins()
    {
        var warehouse = NewWarehouse();
        var zone = Add(warehouse, null, "Z-A", LocationKind.Zone);
        var rack = Add(warehouse, zone.Id, "RK-1", LocationKind.Rack);
        var first = Add(warehouse, rack.Id, "RK-1-1", LocationKind.Level);
        var second = Add(warehouse, rack.Id, "RK-1-2", LocationKind.Level);
        var bin = Add(warehouse, first.Id, "A-01", LocationKind.Bin);
        var blocked = Add(warehouse, first.Id, "A-02", LocationKind.Bin);
        var upper = Add(warehouse, second.Id, "B-01", LocationKind.Bin);
        warehouse.UpdateLocation(
            blocked.Id, first.Id, blocked.Code, blocked.Kind, blocked.Role, true, true, blocked.Capacity, 0, [], LocationStatus.Blocked, Now);
        var neighbour = Add(warehouse, zone.Id, "RK-2", LocationKind.Rack);
        var neighbourLevel = Add(warehouse, neighbour.Id, "RK-2-1", LocationKind.Level);
        Add(warehouse, neighbourLevel.Id, "C-01", LocationKind.Bin);

        var subtree = warehouse.PhysicalSubtreeOf(rack.Id);

        Assert.Equal(
            new[] { rack.Code, first.Code, second.Code, bin.Code, blocked.Code, upper.Code }.Order(),
            subtree.Select(location => location.Code).Order());
        Assert.Empty(warehouse.PhysicalSubtreeOf(LocationId.New()));
    }

    private static Location Add(Warehouse warehouse, LocationId? parent, string code, LocationKind kind) =>
        warehouse.AddLocation(
            LocationId.New(), parent, code, kind, LocationRole.Storage, true, true, LocationCapacity.None, 0, [], Now);

    /// <summary>Simula una bodega que guardó un pod viejo después de la migración (V-20): sin la ubicación HANDLING ni su id.</summary>
    private static Warehouse WithoutHandling(Warehouse warehouse)
    {
        var locations = (List<Location>)typeof(Warehouse)
            .GetField("_locations", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(warehouse)!;
        locations.RemoveAll(l => l.Role == LocationRole.Handling);
        typeof(Warehouse).GetProperty(nameof(Warehouse.HandlingLocationId))!.SetValue(warehouse, null);
        return warehouse;
    }
}
