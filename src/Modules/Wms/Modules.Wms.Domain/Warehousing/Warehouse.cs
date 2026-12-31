using System.Globalization;

namespace Modules.Wms.Domain.Warehousing;

/// <summary>
/// Una bodega y su árbol de ubicaciones (spec WMS §5.2, §8). Nace con las cuatro virtuales, la zona de recepción con su
/// muelle y <c>HANDLING</c> (T6); el agregado carga la bodega entera porque las tablas son chicas (§11.2) y las reglas del árbol necesitan verlo todo.
/// </summary>
public sealed class Warehouse
{
    public const int CodeMaxLength = 32;
    public const int NameMaxLength = 120;
    public const short DefaultCrossDockMaxWaitHours = 24;
    public const int MinCrossDockWaitHours = 1;
    public const int MaxCrossDockWaitHours = 168;

    /// <summary>El país por defecto de una bodega: el de las que existían antes de guardar país (D-7) y el de un cliente que no lo
    /// manda.</summary>
    public const string ColombiaCountryCode = "CO";
    public const int CountryLength = 2;
    public const int CityNameMaxLength = 120;

    private readonly List<Location> _locations = [];

    private Warehouse()
    {
    }

    public WarehouseId Id { get; private set; }

    public Guid TenantId { get; private set; }

    public string Code { get; private set; } = string.Empty;

    public string Name { get; private set; } = string.Empty;

    /// <summary>País ISO de 2 letras, en mayúsculas (spec 2026-12-05). Decide el carril de la ciudad: con <c>CO</c>,
    /// <see cref="CityId"/> (DIVIPOLA); fuera de <c>CO</c>, <see cref="CityName"/> escrito y <see cref="RegionId"/>.</summary>
    public string Country { get; private set; } = ColombiaCountryCode;

    /// <summary>Ciudad DIVIPOLA. Sólo con <c>CO</c>; nula fuera de Colombia.</summary>
    public Guid? CityId { get; private set; }

    /// <summary>Ciudad escrita a mano. Sólo fuera de <c>CO</c>: recortada, y vacía se guarda nula.</summary>
    public string? CityName { get; private set; }

    /// <summary>Región (provincia) de Geography. Sólo fuera de <c>CO</c>. Referencia blanda, sin FK, como <see cref="CityId"/>.</summary>
    public Guid? RegionId { get; private set; }

    public bool IsActive { get; private set; }

    /// <summary>Inventario básico (§5.3): la bodega donde las compras suman y las ventas descuentan. Una por tenant; la base lo
    /// exige con un índice único parcial.</summary>
    public bool IsPrincipal { get; private set; }

    /// <summary>La ubicación donde cae el stock del inventario básico. Se guarda por id y no por código: el código se puede cambiar.
    /// Referencia blanda (sin FK): <see cref="EnsureGeneralLocation"/> la recrea si ya no está.</summary>
    public LocationId? GeneralLocationId { get; private set; }

    /// <summary>La zona de recepción que nace con la bodega. Se guarda por id y no por código: el código se puede cambiar y la
    /// protección contra el borrado (G-11) no puede depender de un texto editable. Referencia blanda, sin FK; es nula en las
    /// bodegas creadas antes de que existiera.</summary>
    public LocationId? ReceivingZoneId { get; private set; }

    /// <summary>El muelle de recepción (<c>REC-01</c> al nacer). Se guarda por id por la misma razón que
    /// <see cref="ReceivingZoneId"/>; la recepción lo busca por aquí y no por su código.</summary>
    public LocationId? ReceivingDockId { get; private set; }

    /// <summary>La ubicación <c>HANDLING</c> (T6): la mano o el carro del operario en una tarea de dos pasos. Se guarda por id
    /// por la misma razón que <see cref="ReceivingZoneId"/> (G-11). Referencia blanda, sin FK; nula sólo en una bodega que un pod
    /// viejo creó después de la migración: <see cref="EnsureHandlingLocation"/> la crea entonces.</summary>
    public LocationId? HandlingLocationId { get; private set; }

    /// <summary>Spec T8 §5.8 (O-4, D-6): si la confirmación de una recepción aparta lo recibido para pedidos de salida cortos de esta bodega.
    /// Apagado por defecto (también en la base, para la fila que inserte un pod viejo).</summary>
    public bool CrossDockEnabled { get; private set; }

    /// <summary>Spec T8 §5.7: cuántas horas puede esperar lo cruzado en empaque antes de salir en la alerta del tablero (1..168, 24 por
    /// defecto).</summary>
    public short CrossDockMaxWaitHours { get; private set; } = DefaultCrossDockMaxWaitHours;

    public long Version { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public IReadOnlyList<Location> Locations => _locations;

    /// <summary>Atajo del carril colombiano: la bodega nace en <c>CO</c> con la ciudad DIVIPOLA, si hay.</summary>
    public static Warehouse Create(WarehouseId id, Guid tenantId, string code, string name, Guid? cityId, DateTimeOffset now) =>
        Create(id, tenantId, code, name, WarehouseLocality.Colombian(cityId), now);

    public static Warehouse Create(WarehouseId id, Guid tenantId, string code, string name, WarehouseLocality locality, DateTimeOffset now)
    {
        var warehouse = new Warehouse
        {
            Id = id,
            TenantId = tenantId,
            Code = LocationCodes.Normalize(code, WmsErrorCodes.WarehouseCodeInvalid),
            Name = NormalizeName(name),
            IsActive = true,
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now,
        };
        warehouse.ApplyLocality(locality);

        warehouse.AddVirtual(LocationCodes.Supplier, LocationRole.Supplier, now);
        warehouse.AddVirtual(LocationCodes.Customer, LocationRole.Customer, now);
        warehouse.AddVirtual(LocationCodes.Adjustment, LocationRole.Adjustment, now);
        warehouse.AddVirtual(LocationCodes.Transit, LocationRole.Transit, now);

        var receiving = warehouse.Insert(
            LocationId.New(), null, LocationCodes.ReceivingZone, LocationKind.Zone, LocationRole.Receiving,
            isVirtual: false, allowsStorage: false, allowsPicking: false, LocationCapacity.None, 0, [], now);
        var dock = warehouse.Insert(
            LocationId.New(), receiving.Id, LocationCodes.ReceivingDock, LocationKind.Dock, LocationRole.Receiving,
            isVirtual: false, allowsStorage: true, allowsPicking: false, LocationCapacity.None, 0, [], now);
        warehouse.ReceivingZoneId = receiving.Id;
        warehouse.ReceivingDockId = dock.Id;
        warehouse.HandlingLocationId = warehouse.InsertHandling(now).Id;

        return warehouse;
    }

    /// <summary>Atajo del carril colombiano: deja la bodega en <c>CO</c> con la ciudad DIVIPOLA, si hay.</summary>
    public void Update(string name, Guid? cityId, bool isActive, DateTimeOffset now) =>
        Update(name, WarehouseLocality.Colombian(cityId), isActive, now);

    public void Update(string name, WarehouseLocality locality, bool isActive, DateTimeOffset now)
    {
        // Sin principal activa el inventario básico no tendría dónde asentar: primero se elige otra.
        if (IsPrincipal && !isActive)
        {
            throw new WmsDomainException(
                WmsErrorCodes.WarehousePrincipalCannotBeDeactivated, "The principal warehouse cannot be deactivated; choose another one first.");
        }

        // Las dos validaciones antes de tocar nada: si una salta, la bodega queda como estaba.
        var normalizedName = NormalizeName(name);
        var valid = EnsureValidLocality(locality);
        Name = normalizedName;
        ApplyLocality(valid);
        IsActive = isActive;
        Version++;
        UpdatedAt = now;
    }

    /// <summary>Marca esta bodega como la principal. El llamador quita antes la marca de la anterior y guarda: el índice único no es
    /// diferible.</summary>
    public void MarkPrincipal(DateTimeOffset now)
    {
        // Decisión del owner, 2026-11-27: una bodega inactiva no puede ser la principal (el inventario básico asienta ahí).
        if (!IsActive)
        {
            throw new WmsDomainException(
                WmsErrorCodes.WarehouseInactiveCannotBePrincipal, "Una bodega inactiva no puede ser la principal: actívala primero.");
        }

        IsPrincipal = true;
        Version++;
        UpdatedAt = now;
    }

    /// <summary>Spec T8 §5.8: enciende o apaga el cruce y fija el umbral de espera. Sube la versión sólo si algo cambió (devuelve si cambió).
    /// Apagar no toca lo que ya está en curso y encender no reprocesa nada (DA-23). Unas horas fuera de 1..168 son un defecto del llamador: el
    /// validador de la ruta ya las rechaza con su campo.</summary>
    public bool SetCrossDock(bool enabled, int maxWaitHours, DateTimeOffset now)
    {
        if (maxWaitHours is < MinCrossDockWaitHours or > MaxCrossDockWaitHours)
        {
            throw new ArgumentOutOfRangeException(nameof(maxWaitHours), maxWaitHours, "The cross-dock wait is between 1 and 168 hours.");
        }

        if (CrossDockEnabled == enabled && CrossDockMaxWaitHours == maxWaitHours)
        {
            return false;
        }

        CrossDockEnabled = enabled;
        CrossDockMaxWaitHours = (short)maxWaitHours;
        Version++;
        UpdatedAt = now;
        return true;
    }

    public void ClearPrincipal(DateTimeOffset now)
    {
        IsPrincipal = false;
        Version++;
        UpdatedAt = now;
    }

    /// <summary>La ubicación general del inventario básico: un <c>Bin</c> en la raíz, rol <c>Storage</c>, con almacenamiento y picking
    /// permitidos (sin picking, <c>pickable</c> sería 0 y la salida no podría asignar de ahí). Idempotente: si ya existe, la devuelve.
    /// Toma el primer código libre entre <c>GENERAL</c>, <c>GENERAL-1</c>, <c>GENERAL-2</c>…; <c>REC-01</c> no sirve porque la
    /// recepción la usa como muelle de llegada.</summary>
    public Location EnsureGeneralLocation(DateTimeOffset now)
    {
        if (GeneralLocationId is { } existingId && FindLocation(existingId) is { } existing)
        {
            return existing;
        }

        var code = LocationCodes.General;
        for (var suffix = 1; _locations.Exists(location => string.Equals(location.Code, code, StringComparison.Ordinal)); suffix++)
        {
            code = $"{LocationCodes.General}-{suffix}";
        }

        // Insert y no AddLocation: un Bin en la raíz no pasa la validación del árbol (sólo una Zone o un Dock cuelgan de la raíz).
        var general = Insert(
            LocationId.New(), null, code, LocationKind.Bin, LocationRole.Storage,
            isVirtual: false, allowsStorage: true, allowsPicking: true, LocationCapacity.None, 0, [], now);
        GeneralLocationId = general.Id;
        Version++;
        UpdatedAt = now;
        return general;
    }

    /// <summary>La ubicación <c>HANDLING</c> de la bodega (T6, V-20). Idempotente: si ya existe, la devuelve sin subir la versión.
    /// Una bodega que un pod viejo creó después de la migración no la tiene; si conserva una ubicación de rol <c>Handling</c> sin
    /// el id (el backfill a medias), la adopta, porque <c>IX_locations_handling</c> no admite una segunda.</summary>
    public Location EnsureHandlingLocation(DateTimeOffset now)
    {
        if (HandlingLocationId is { } existingId && FindLocation(existingId) is { } existing)
        {
            return existing;
        }

        var handling = _locations.FirstOrDefault(location => location.Role == LocationRole.Handling) ?? InsertHandling(now);
        HandlingLocationId = handling.Id;
        Version++;
        UpdatedAt = now;
        return handling;
    }

    /// <summary>El primer código libre <c>MESA-01</c>, <c>MESA-02</c>… para la ubicación de una mesa de trabajo. No crea nada: como
    /// <see cref="AddLocation"/> agrega a la bodega en el acto, llamarlo antes de cada alta ya cuenta las mesas creadas antes.</summary>
    public string NextStationLocationCode()
    {
        for (var number = 1; ; number++)
        {
            var code = string.Create(CultureInfo.InvariantCulture, $"{LocationCodes.StationPrefix}-{number:00}");
            if (!_locations.Exists(location => string.Equals(location.Code, code, StringComparison.Ordinal)))
            {
                return code;
            }
        }
    }

    public Location AddLocation(
        LocationId id,
        LocationId? parentId,
        string code,
        LocationKind kind,
        LocationRole role,
        bool allowsStorage,
        bool allowsPicking,
        LocationCapacity capacity,
        int putawayPriority,
        IReadOnlyList<string> storageClasses,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(storageClasses);

        var normalized = ValidateLocation(null, parentId, code, kind, role, allowsStorage, allowsPicking, capacity, putawayPriority);
        return Insert(id, parentId, normalized, kind, role, false, allowsStorage, allowsPicking, capacity, putawayPriority, storageClasses, now);
    }

    public void UpdateLocation(
        LocationId id,
        LocationId? parentId,
        string code,
        LocationKind kind,
        LocationRole role,
        bool allowsStorage,
        bool allowsPicking,
        LocationCapacity capacity,
        int putawayPriority,
        IReadOnlyList<string> storageClasses,
        LocationStatus status,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(storageClasses);

        var location = FindLocation(id) ?? throw new InvalidOperationException($"Location {id.Value} does not belong to warehouse {Id.Value}.");

        // S22: antes de comparar nada. Un PUT con el cuerpo idéntico también se rechaza; si no, el cliente no sabría si
        // "no cambió nada" es un éxito o un descuido.
        if (location.IsVirtual)
        {
            throw new WmsDomainException(WmsErrorCodes.LocationVirtualImmutable, "A virtual location cannot be edited.");
        }

        // T6 (V-14): HANDLING tampoco se edita, por identidad y no por código. Más estricto que la zona y el muelle de recepción
        // (que sí se editan): cambiarle las banderas o el rol dejaría la mercancía en la mano como candidata de asignación.
        if (location.Id == HandlingLocationId)
        {
            throw new WmsDomainException(WmsErrorCodes.LocationVirtualImmutable, "The handling location cannot be edited.");
        }

        var normalized = ValidateLocation(location, parentId, code, kind, role, allowsStorage, allowsPicking, capacity, putawayPriority);
        var repath = location.ParentId != parentId || !string.Equals(location.Code, normalized, StringComparison.Ordinal);

        location.Apply(parentId, normalized, kind, role, allowsStorage, allowsPicking, capacity, putawayPriority, storageClasses, status, now);

        if (repath)
        {
            RebuildPaths(location);
        }
    }

    public void RemoveLocation(LocationId id)
    {
        var location = FindLocation(id) ?? throw new InvalidOperationException($"Location {id.Value} does not belong to warehouse {Id.Value}.");

        if (location.IsVirtual)
        {
            throw new WmsDomainException(WmsErrorCodes.LocationVirtualImmutable, "A virtual location cannot be removed.");
        }

        // RF-003: la zona de recepción y su muelle nacen con la bodega y se tratan como las virtuales; si se pudieran borrar, la
        // recepción quedaría sin dónde descargar. G-11: se protegen por identidad y no por código, porque el código se puede
        // editar y una ubicación nueva llamada REC-01 no debe quedar protegida por accidente.
        if (location.Id == ReceivingZoneId || location.Id == ReceivingDockId)
        {
            throw new WmsDomainException(WmsErrorCodes.LocationVirtualImmutable, "The receiving zone and its dock cannot be removed.");
        }

        if (location.Id == HandlingLocationId)
        {
            throw new WmsDomainException(WmsErrorCodes.LocationVirtualImmutable, "The handling location cannot be removed.");
        }

        if (_locations.Any(l => l.ParentId == id))
        {
            throw new WmsDomainException(WmsErrorCodes.LocationHasChildren, "The location has children and cannot be removed.");
        }

        _locations.Remove(location);
    }

    public Location VirtualLocation(LocationRole role) =>
        _locations.FirstOrDefault(l => l.IsVirtual && l.Role == role)
        ?? throw new InvalidOperationException($"Role {role} has no virtual location.");

    public Location? FindLocation(LocationId id) => _locations.FirstOrDefault(l => l.Id == id);

    /// <summary>La ubicación <paramref name="root"/> y todo lo que cuelga de ella, en cualquier estado y sin virtuales: lo que
    /// físicamente está en una estantería. Vacía si <paramref name="root"/> no es de esta bodega.</summary>
    public IReadOnlyList<Location> PhysicalSubtreeOf(LocationId root)
    {
        if (FindLocation(root) is not { } start)
        {
            return [];
        }

        var children = _locations.ToLookup(location => location.ParentId);
        var found = new List<Location>();
        var queue = new Queue<Location>([start]);
        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            if (!node.IsVirtual)
            {
                found.Add(node);
            }

            foreach (var child in children[node.Id])
            {
                queue.Enqueue(child);
            }
        }

        return found;
    }

    /// <summary>T8 (D-3 y revisión T8a #3): si la ubicación es el muelle. Por identidad (la recepción usa <see cref="ReceivingDockId"/> aunque le
    /// editen el rol) y por rol (un muelle que ya no es el de la bodega conserva su mercancía).</summary>
    public bool IsReceiving(LocationId id) => id == ReceivingDockId || FindLocation(id)?.Role == LocationRole.Receiving;

    /// <summary>Riesgo T8 #5: estación de empaque activa y física. El muelle de la bodega nunca lo es aunque le editen el rol: la
    /// recepción sigue descargando ahí (<see cref="ReceivingDockId"/>), y lo surtido se mezclaría con lo que espera cross-docking.</summary>
    public bool IsPackingStation(LocationId id) =>
        id != ReceivingDockId
        && FindLocation(id) is { IsVirtual: false, Status: LocationStatus.Active, Role: LocationRole.Packing };

    public bool HasActivePackingStation => _locations.Any(location => IsPackingStation(location.Id));

    private static string NormalizeName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var trimmed = name.Trim();
        ArgumentOutOfRangeException.ThrowIfGreaterThan(trimmed.Length, NameMaxLength);
        return trimmed;
    }

    /// <summary>
    /// Calca <c>Supplier.EnsureValidLocation</c> (spec 2026-12-05 §4.1). Una bodega colombiana se queda sin <c>CityName</c> ni
    /// región, y una de afuera sin <c>CityId</c>: guardar los dos dejaría dos respuestas a «dónde está». Es la red que nunca debería
    /// saltar: el validador cubre cada caso con su campo, así que acá sale una <see cref="ArgumentException"/> y no un código nuevo
    /// (mismo criterio que <see cref="NormalizeName"/>). Que la ciudad o la región existan lo resuelve el handler contra Geography,
    /// que el dominio no puede llamar.
    /// </summary>
    private static WarehouseLocality EnsureValidLocality(WarehouseLocality locality)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(locality.Country, nameof(locality.Country));
        var country = locality.Country.Trim().ToUpperInvariant();
        if (country.Length != CountryLength || !country.All(char.IsAsciiLetterUpper))
        {
            throw new ArgumentException("The country must be two ASCII letters.", nameof(locality));
        }

        if (country == ColombiaCountryCode)
        {
            if (locality.CityName is not null)
            {
                throw new ArgumentException("A Colombian warehouse takes its city from CityId, not from a written name.", nameof(locality));
            }

            if (locality.RegionId is not null)
            {
                throw new ArgumentException("A Colombian warehouse takes its department from the city, not from a region id.", nameof(locality));
            }

            return new WarehouseLocality(country, locality.CityId, null, null);
        }

        if (locality.CityId is not null)
        {
            throw new ArgumentException("A warehouse outside Colombia has no DIVIPOLA city.", nameof(locality));
        }

        if (locality.RegionId == Guid.Empty)
        {
            throw new ArgumentException("The region id cannot be empty.", nameof(locality));
        }

        var cityName = string.IsNullOrWhiteSpace(locality.CityName) ? null : locality.CityName.Trim();
        if (cityName is not null)
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThan(cityName.Length, CityNameMaxLength, nameof(locality.CityName));
        }

        return new WarehouseLocality(country, null, cityName, locality.RegionId);
    }

    private void ApplyLocality(WarehouseLocality locality)
    {
        var valid = EnsureValidLocality(locality);
        Country = valid.Country;
        CityId = valid.CityId;
        CityName = valid.CityName;
        RegionId = valid.RegionId;
    }

    private static int Rank(LocationKind kind) => kind switch
    {
        LocationKind.Zone => 0,
        LocationKind.Aisle => 1,
        LocationKind.Rack => 2,
        LocationKind.Level => 3,
        LocationKind.Bin => 4,
        _ => -1,
    };

    /// <summary>Inserta <c>HANDLING</c> con el primer código libre (<c>HANDLING</c>, <c>HANDLING-1</c>…). Un <c>Bin</c> en la raíz,
    /// físico (cuenta en la existencia), sin almacenamiento ni picking: la mercancía en la mano nunca es candidata de asignación ni
    /// de putaway. Por <see cref="Insert"/> y no por <see cref="AddLocation"/>: un Bin en la raíz no pasa la validación del árbol.</summary>
    private Location InsertHandling(DateTimeOffset now)
    {
        var code = LocationCodes.Handling;
        for (var suffix = 1; _locations.Exists(location => string.Equals(location.Code, code, StringComparison.Ordinal)); suffix++)
        {
            code = $"{LocationCodes.Handling}-{suffix}";
        }

        return Insert(
            LocationId.New(), null, code, LocationKind.Bin, LocationRole.Handling,
            isVirtual: false, allowsStorage: false, allowsPicking: false, LocationCapacity.None, 0, [], now);
    }

    private void AddVirtual(string code, LocationRole role, DateTimeOffset now) =>
        Insert(LocationId.New(), null, code, LocationKind.Virtual, role, true, false, false, LocationCapacity.None, 0, [], now);

    private Location Insert(
        LocationId id,
        LocationId? parentId,
        string code,
        LocationKind kind,
        LocationRole role,
        bool isVirtual,
        bool allowsStorage,
        bool allowsPicking,
        LocationCapacity capacity,
        int putawayPriority,
        IReadOnlyList<string> storageClasses,
        DateTimeOffset now)
    {
        var parent = parentId is { } p ? FindLocation(p) : null;
        var path = parent is null ? $"{Code}/{code}" : $"{parent.Path}/{code}";
        var location = Location.Create(
            id, TenantId, Id, parentId, code, path, kind, role, isVirtual, allowsStorage, allowsPicking, capacity,
            putawayPriority, storageClasses, now);
        _locations.Add(location);
        return location;
    }

    /// <summary>Valida las reglas de alta y edición (P-5) y devuelve el código normalizado. <paramref name="current"/> es el nodo
    /// que se edita, o <c>null</c> en un alta.</summary>
    private string ValidateLocation(
        Location? current,
        LocationId? parentId,
        string code,
        LocationKind kind,
        LocationRole role,
        bool allowsStorage,
        bool allowsPicking,
        LocationCapacity capacity,
        int putawayPriority)
    {
        if (kind == LocationKind.Virtual)
        {
            throw new WmsDomainException(WmsErrorCodes.LocationKindNotAllowed, "The Virtual kind cannot be set through the API.");
        }

        if (LocationCodes.IsSystemRole(role))
        {
            throw new WmsDomainException(WmsErrorCodes.LocationRoleNotAllowed, "The role is reserved for the locations the system creates.");
        }

        // T6 (D-1): lo entregado en empaque no puede ser candidato de asignación ni de putaway, y los lectores filtran por
        // banderas, no por rol.
        if (role == LocationRole.Packing && (allowsStorage || allowsPicking))
        {
            throw new WmsDomainException(WmsErrorCodes.LocationRoleNotAllowed, "A packing station allows neither storage nor picking.");
        }

        var normalized = LocationCodes.Normalize(code, WmsErrorCodes.LocationCodeInvalid);
        if (_locations.Any(l => l != current && string.Equals(l.Code, normalized, StringComparison.Ordinal)))
        {
            throw new WmsDomainException(WmsErrorCodes.LocationCodeTaken, "The location code is already used in this warehouse.");
        }

        if (putawayPriority < 0 || capacity.MaxWeightKg < 0 || capacity.MaxVolumeM3 < 0 || capacity.MaxUnits < 0)
        {
            throw new WmsDomainException(WmsErrorCodes.LocationCapacityInvalid, "Capacity and putaway priority cannot be negative.");
        }

        ValidateParent(current, parentId, kind);
        if (current is not null)
        {
            ValidateChildren(current, kind);
        }

        return normalized;
    }

    /// <summary>Cambiar el <c>kind</c> de un nodo con hijos no puede dejar un Bin o un Dock con hijos, ni un hijo que no rankee
    /// por debajo de su padre; sin esto, un Aisle con Racks se volvería Level por un simple PUT.</summary>
    private void ValidateChildren(Location current, LocationKind kind)
    {
        var children = _locations.Where(l => l.ParentId == current.Id).ToList();
        if (children.Count == 0)
        {
            return;
        }

        if (kind is LocationKind.Bin or LocationKind.Dock)
        {
            throw ParentInvalid("A Bin or Dock cannot have children.");
        }

        // Un Dock hijo solo vive bajo una Zone; los demás deben rankear estrictamente por debajo.
        if (children.Any(c => c.Kind == LocationKind.Dock ? kind != LocationKind.Zone : Rank(c.Kind) <= Rank(kind)))
        {
            throw ParentInvalid("A child must rank below its parent: Zone, Aisle, Rack, Level, Bin.");
        }
    }

    private void ValidateParent(Location? current, LocationId? parentId, LocationKind kind)
    {
        Location? parent = null;
        if (parentId is { } p)
        {
            parent = FindLocation(p);
            if (parent is null || (current is not null && (parent == current || IsDescendantOf(parent, current))))
            {
                throw ParentInvalid("The parent does not exist or would create a cycle.");
            }

            // Un Bin es la hoja del árbol y un muelle o una virtual no cuelgan hijos.
            if (parent.Kind is LocationKind.Bin or LocationKind.Dock or LocationKind.Virtual)
            {
                throw ParentInvalid("A Bin, Dock or virtual location cannot have children.");
            }
        }

        if (kind == LocationKind.Dock)
        {
            // REC-01 nace colgado de la zona de recepción, así que el muelle admite raíz o una Zone (P-5 lo dejaba sólo en la raíz,
            // lo que habría vuelto inmodificable al muelle que la propia bodega crea).
            if (parent is not null && parent.Kind != LocationKind.Zone)
            {
                throw ParentInvalid("A Dock can only be at the root or under a Zone.");
            }

            return;
        }

        if (parent is null)
        {
            if (kind != LocationKind.Zone)
            {
                throw ParentInvalid("Only a Zone or a Dock can be at the root.");
            }

            return;
        }

        if (Rank(parent.Kind) >= Rank(kind))
        {
            throw ParentInvalid("A child must rank below its parent: Zone, Aisle, Rack, Level, Bin.");
        }
    }

    private static WmsDomainException ParentInvalid(string message) => new(WmsErrorCodes.LocationParentInvalid, message);

    private bool IsDescendantOf(Location candidate, Location ancestor)
    {
        var cursor = candidate;
        while (cursor.ParentId is { } parentId)
        {
            if (parentId == ancestor.Id)
            {
                return true;
            }

            cursor = FindLocation(parentId)!;
        }

        return false;
    }

    /// <summary>Recorre desde el nodo cambiado hacia abajo (BFS por <c>ParentId</c>) y reescribe cada <c>Path</c>.</summary>
    private void RebuildPaths(Location root)
    {
        var parent = root.ParentId is { } p ? FindLocation(p) : null;
        root.Repath(parent is null ? $"{Code}/{root.Code}" : $"{parent.Path}/{root.Code}");

        var queue = new Queue<Location>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            foreach (var child in _locations.Where(l => l.ParentId == node.Id))
            {
                child.Repath($"{node.Path}/{child.Code}");
                queue.Enqueue(child);
            }
        }
    }
}
