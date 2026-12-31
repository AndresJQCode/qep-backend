using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;
using Qep.Testing;
using QepApiFactory = Modules.Tenancy.IntegrationTests.TenancyApiFactory;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>
/// Cubre la superficie de autorización que la SPA lee para decidir qué renderizar.
///
/// El endpoint del catálogo ya existía; <c>/authorization/me</c> lo agrega AUTH-04
/// porque nada exponía los permisos *efectivos* del llamador: el catálogo devuelve las
/// definiciones de rol y permiso, y la respuesta de sesión lleva sólo usuario, email y
/// tenants. Sin eso un cliente sólo puede descubrir qué le está permitido intentándolo y
/// leyendo el 403 — que no puede ocultar una acción antes de que se intente. Ver SDD-OD-10.
/// </summary>
public sealed class AuthorizationCatalogApiTests(SharedTenancyHost host) : IClassFixture<SharedTenancyHost>
{
    // Uno por prueba (xUnit crea una instancia por prueba): las pruebas de la clase comparten el host.
    private readonly string TenantId = Guid.CreateVersion7().ToString();
    private const string SubjectId = "01900000-0000-7000-8000-000000000002";
    // Uno por prueba (xUnit crea una instancia por prueba): las pruebas de la clase comparten el host.
    private readonly string OtherTenantId = Guid.CreateVersion7().ToString();
    private const string OtherSubjectId = "01900000-0000-7000-8000-0000000000fe";

    private static readonly string[] ReadOnlyPermissions =
        ["advisorship.read", "tenancy.settings.read"];

    private static readonly string[] UnknownPermissionOnly = ["none.at.all"];

    private static readonly string[] SettingsUpdateOnly = ["tenancy.settings.update"];

    private sealed record CatalogGrantablePayload(
        IReadOnlyCollection<CatalogGrantableRolePayload> Roles,
        IReadOnlyCollection<CatalogGrantablePermissionPayload> Permissions);

    private sealed record CatalogGrantableRolePayload(string Role, bool Grantable);

    private sealed record CatalogGrantablePermissionPayload(string Permission, bool Grantable);

    private sealed record EffectivePermissionsResponse(
        Guid TenantId,
        Guid UserId,
        IReadOnlyCollection<string> Permissions);

    private sealed record CatalogPayload(
        string CatalogVersion,
        IReadOnlyCollection<CatalogRolePayload> Roles,
        IReadOnlyCollection<CatalogPermissionPayload> Permissions);

    private sealed record CatalogRolePayload(string Role, IReadOnlyCollection<string> Permissions);

    private sealed record CatalogPermissionPayload(
        string Permission, string DisplayName, string Description, string Category, string RiskLevel);

    // Spec 2026-11-16: lo que la matriz de roles lee del catálogo. Records aparte de CatalogPayload y
    // CatalogPermissionPayload porque las pruebas viejas comparan esos por igualdad con listas escritas a
    // mano: sumarles los campos de la matriz las ataría a la entidad y la acción de cada permiso.
    private sealed record CatalogMatrixPayload(
        IReadOnlyCollection<CatalogActionPayload> Actions,
        IReadOnlyCollection<CatalogMatrixPermissionPayload> Permissions);

    private sealed record CatalogActionPayload(string Key, string Label);

    private sealed record CatalogMatrixPermissionPayload(
        string Permission,
        string CategoryLabel,
        string Entity,
        string EntityLabel,
        string Action,
        string ActionLabel);

    /// <summary>
    /// Lo que la pantalla de roles muestra de los permisos de pedidos (spec 2026-09-14): códigos
    /// nuevos, textos en masculino y con tilde, y los mismos permisos efectivos en los tres roles
    /// de fábrica que antes tenían los de pedidos. Anular (spec 2026-09-16) es permiso propio y
    /// sólo de admin; aprobar también es propio, de admin y facturación.
    /// Facturar (spec 2026-10-05) es propio, de admin y facturación.
    /// </summary>
    [Fact]
    public async Task TheCatalogNamesTheOrderPermissions()
    {
        var factory = host.Factory();
        await SeedRolesAsync(factory);
        using var client = CreateClient(factory, SubjectId, TenantId);
        client.DefaultRequestHeaders.Add("X-Permissions", "advisorship.read");

        var catalog = await client.GetFromJsonAsync<CatalogPayload>(
            $"/api/v1/tenants/{TenantId}/authorization/catalog", TestContext.Current.CancellationToken);

        Assert.NotNull(catalog);
        CatalogPermissionPayload[] expected =
        [
            new("quotations.order.approve", "Marcar pedidos como pagados",
                "Permite marcar un pedido como pagado, deshacerlo y quitar comprobantes de un pedido pagado.",
                "Quotations", "medium"),
            new("quotations.order.cancel", "Anular pedidos",
                "Permite anular un pedido abierto que no esté preparado ni facturado, con un motivo obligatorio.",
                "Quotations", "high"),
            new("quotations.order.invoice", "Facturar pedidos",
                "Permite marcar un pedido como facturado y revertir esa marca. Si antes debe estar pagado lo decide el ajuste del pedido de cada tenant.",
                "Quotations", "medium"),
            new("quotations.order.manage", "Gestionar pedidos",
                "Permite convertir una cotización enviada en pedido, con sus comprobantes de pago.", "Quotations", "medium"),
            new("quotations.order.read", "Leer pedidos",
                "Permite consultar el pedido convertido de una cotización.", "Quotations", "low"),
            new("reporting.orders.read", "Reporte de pedidos",
                "Permite consultar y exportar el reporte de ventas del tenant: pedidos convertidos, ventas del punto de venta y cobros de proyecto.",
                "Reporting", "low"),
        ];
        Assert.Equal(
            expected,
            catalog.Permissions
                // Los pedidos de venta; las órdenes de compra (`purchases.order.*` y `wms.purchase_order.*`) son de otros módulos.
                .Where(permission => permission.Permission.Contains("order", StringComparison.Ordinal)
                    && !permission.Permission.StartsWith("purchases.", StringComparison.Ordinal)
                    && !permission.Permission.StartsWith("wms.", StringComparison.Ordinal))
                .OrderBy(permission => permission.Permission, StringComparer.Ordinal));
        // Los únicos permisos de venta son los del punto de venta (spec 2026-10-07): la regla
        // sigue cuidando que ningún permiso de pedidos se llame "sale".
        Assert.DoesNotContain(
            catalog.Permissions,
            permission => permission.Permission.Contains("sale", StringComparison.Ordinal)
                && !permission.Permission.StartsWith("pos.", StringComparison.Ordinal)
                // «wholesale» contiene «sale» y es el módulo Mayorista, no un permiso de pedidos.
                && !permission.Permission.StartsWith("wholesale.", StringComparison.Ordinal));
        // Spec 2026-09-16, decisión 5: anular es sólo de admin. Aprobar es de admin y facturación,
        // nunca del asesor: quien registra el pedido no es quien lo revisa. Facturar (spec
        // 2026-10-05, decisión 5) es de admin y facturación, y cubre también revertir.
        Assert.Equal(
            [
                "quotations.order.approve", "quotations.order.cancel", "quotations.order.invoice",
                "quotations.order.manage", "quotations.order.read", "reporting.orders.read",
            ],
            OrderPermissionsOf(catalog, "admin"));
        Assert.Equal(
            ["quotations.order.manage", "quotations.order.read", "reporting.orders.read"],
            OrderPermissionsOf(catalog, "advisor"));
        Assert.Equal(
            ["quotations.order.approve", "quotations.order.invoice", "quotations.order.read"],
            OrderPermissionsOf(catalog, "billing"));
        // Facturación abre los comprobantes de pago desde el detalle del pedido, y ese enlace sale
        // de POST /files/{id}/download-url, que exige storage.file.read. Sólo lectura: subir,
        // borrar y publicar archivos siguen fuera del rol.
        Assert.Equal(["storage.file.read"], PermissionsOf(catalog, "billing", "storage."));
        // Facturación no ve cotizaciones (decisión del owner, 2026-10-01): ve clientes y pedidos, y
        // aprueba y factura pedidos. Ningún permiso de quotations.quotation.*, ni siquiera el de lectura.
        Assert.Empty(PermissionsOf(catalog, "billing", "quotations.quotation."));
    }

    /// <summary>
    /// Spec 2026-10-07 (módulo POS): siete permisos propios, todos de admin; el rol sembrado
    /// `cashier` vende, abre y cierra su caja y lee sus ventas, sin descontar ni anular
    /// (decisión 4). Asesor y facturación no ven el punto de venta.
    /// </summary>
    [Fact]
    public async Task TheCatalogNamesThePosPermissionsAndTheCashierRole()
    {
        var factory = host.Factory();
        await SeedRolesAsync(factory);
        using var client = CreateClient(factory, SubjectId, TenantId);
        client.DefaultRequestHeaders.Add("X-Permissions", "advisorship.read");

        var catalog = await client.GetFromJsonAsync<CatalogPayload>(
            $"/api/v1/tenants/{TenantId}/authorization/catalog", TestContext.Current.CancellationToken);

        Assert.NotNull(catalog);
        CatalogPermissionPayload[] expected =
        [
            new("pos.register.operate", "Abrir y cerrar su caja",
                "Permite abrir y cerrar la caja propia del punto de venta.", "Pos", "medium"),
            new("pos.register.read", "Ver todas las cajas y ventas",
                "Permite consultar las cajas y las ventas de todos los cajeros del tenant.", "Pos", "medium"),
            new("pos.sale.create", "Vender en caja",
                "Permite registrar ventas en el punto de venta con la caja propia abierta.", "Pos", "medium"),
            new("pos.sale.customer", "Elegir o crear el cliente de una venta",
                "Permite buscar el cliente de una venta del punto de venta o darlo de alta rápida.", "Pos", "medium"),
            new("pos.sale.discount", "Dar descuentos en caja",
                "Permite dar descuentos por línea y cobrar ventas en $0 en el punto de venta.", "Pos", "high"),
            new("pos.sale.read", "Ver ventas y cierres de caja",
                "Permite consultar las ventas del punto de venta y los cierres de caja propios.", "Pos", "low"),
            new("pos.sale.void", "Anular ventas de caja",
                "Permite anular, con un motivo, una venta cuya caja sigue abierta.", "Pos", "high"),
        ];
        Assert.Equal(
            expected,
            catalog.Permissions
                .Where(permission => permission.Permission.StartsWith("pos.", StringComparison.Ordinal))
                .OrderBy(permission => permission.Permission, StringComparer.Ordinal));
        Assert.Equal(
            expected.Select(permission => permission.Permission).ToArray(),
            PermissionsOf(catalog, "admin", "pos."));
        Assert.Equal(
            ["pos.register.operate", "pos.sale.create", "pos.sale.customer", "pos.sale.read"],
            PermissionsOf(catalog, "cashier", "pos."));
        Assert.Empty(PermissionsOf(catalog, "advisor", "pos."));
        Assert.Empty(PermissionsOf(catalog, "billing", "pos."));
    }

    /// <summary>Spec 2026-12-30 (restaurante): los cinco permisos (el quinto, cancelar platos, es de la 907), sólo de admin salvo ver el salón, que también lleva el
    /// Cajero.</summary>
    [Fact]
    public async Task TheCatalogNamesTheRestaurantPermissions()
    {
        var factory = host.Factory();
        await SeedRolesAsync(factory);
        using var client = CreateClient(factory, SubjectId, TenantId);
        client.DefaultRequestHeaders.Add("X-Permissions", "advisorship.read");

        var catalog = await client.GetFromJsonAsync<CatalogPayload>(
            $"/api/v1/tenants/{TenantId}/authorization/catalog", TestContext.Current.CancellationToken);

        Assert.NotNull(catalog);
        CatalogPermissionPayload[] expected =
        [
            new("restaurant.item.cancel", "Cancelar platos",
                "Permite cancelar, con un motivo, un plato ya enviado.", "Pos", "high"),
            new("restaurant.kitchen.operate", "Trabajar en la cocina",
                "Permite trabajar las comandas en la cocina.", "Pos", "medium"),
            new("restaurant.layout.manage", "Armar el salón",
                "Permite cambiar las medidas, zonas, mesas y elementos del salón, qué categorías no pasan por cocina y la propina sugerida.", "Pos", "medium"),
            new("restaurant.table.read", "Ver el salón",
                "Permite ver el salón, sus mesas y las cuentas abiertas.", "Pos", "low"),
            new("restaurant.table.serve", "Atender mesas",
                "Permite abrir, mover y liberar la cuenta de una mesa, pedirla, enviar sus comandas y marcar lo entregado.", "Pos", "medium"),
        ];
        Assert.Equal(
            expected,
            catalog.Permissions
                .Where(permission => permission.Permission.StartsWith("restaurant.", StringComparison.Ordinal))
                .OrderBy(permission => permission.Permission, StringComparer.Ordinal));
        Assert.Equal(
            expected.Select(permission => permission.Permission).ToArray(),
            PermissionsOf(catalog, "admin", "restaurant."));
        Assert.Equal(["restaurant.table.read"], PermissionsOf(catalog, "cashier", "restaurant."));
    }

    /// <summary>
    /// Spec 2026-11-16: el catálogo dice en qué fila (entidad) y columna (acción) de la matriz de roles va
    /// cada permiso, con los nombres en pantalla, para que el front no los traduzca con un diccionario
    /// propio. Las columnas son las de <c>actions</c>; una acción fuera de ellas va a «Otros».
    /// </summary>
    [Fact]
    public async Task TheCatalogDescribesEntityAndActionOfEachPermission()
    {
        var factory = host.Factory();
        using var client = CreateClient(factory, SubjectId, TenantId);
        client.DefaultRequestHeaders.Add("X-Permissions", "advisorship.read");

        var catalog = await client.GetFromJsonAsync<CatalogMatrixPayload>(
            $"/api/v1/tenants/{TenantId}/authorization/catalog", TestContext.Current.CancellationToken);

        Assert.NotNull(catalog);
        Assert.Equal(["read", "manage", "delete", "import"], catalog!.Actions.Select(a => a.Key));
        Assert.Equal(["Ver", "Gestionar", "Borrar", "Importar"], catalog.Actions.Select(a => a.Label));
        var merge = catalog.Permissions.Single(p => p.Permission == "customers.customer.merge");
        Assert.Equal(("customers.customer", "merge", "Fusionar", "Clientes"), (merge.Entity, merge.Action, merge.ActionLabel, merge.CategoryLabel));
        Assert.Equal("manage", catalog.Permissions.Single(p => p.Permission == "tenancy.settings.update").Action);
        Assert.DoesNotContain(catalog.Permissions.Single(p => p.Permission == "pos.sale.void").Action, catalog.Actions.Select(a => a.Key));
        Assert.All(catalog.Permissions, p => Assert.False(string.IsNullOrWhiteSpace(p.EntityLabel)));
    }

    /// <summary>Siembra los roles de fábrica del tenant de la prueba, que no pasa por el alta ni tiene fila en
    /// <c>tenancy.tenants</c>.</summary>
    /// <summary>
    /// Spec 2026-12-11 (techo de privilegios): el catálogo dice con <c>grantable</c> qué puede conceder quien pregunta, con la
    /// misma regla que rechaza con <c>authorization.role.exceeds_own_permissions</c>.
    /// </summary>
    [Fact]
    public async Task TheCatalogMarksWhatTheCallerCanGrant()
    {
        var factory = host.Factory();
        // Con la fila del tenant, para que la máscara por módulos sea la del camino real.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
            dbContext.Tenants.Add(Tenant.Create(
                new Modules.Tenancy.Domain.TenantId(Guid.Parse(TenantId)),
                $"t-{Guid.NewGuid():N}",
                "QCode Demo",
                "es-CO",
                "America/Bogota",
                "yyyy-MM-dd",
                MembershipId.New(),
                DateTimeOffset.UtcNow));
            await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await SeedRolesAsync(factory);
        using var admin = CreateClient(factory, SubjectId, TenantId);
        admin.DefaultRequestHeaders.Add("X-Permissions", string.Join(',', StubPermissions.Admin(factory.Services)));
        var created = await admin.PostAsJsonAsync(
            $"/api/v1/tenants/{TenantId}/authorization/roles",
            new { key = "config", displayName = "Config", description = string.Empty, permissions = SettingsUpdateOnly },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var client = CreateClient(factory, SubjectId, TenantId);
        client.DefaultRequestHeaders.Add("X-Permissions", "advisorship.read,advisorship.invite,tenancy.settings.update");
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/tenants/{TenantId}/authorization/catalog");

        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var catalog = await response.Content.ReadFromJsonAsync<CatalogGrantablePayload>(TestContext.Current.CancellationToken);
        Assert.True(catalog!.Roles.Single(role => role.Role == "config").Grantable);
        Assert.False(catalog.Roles.Single(role => role.Role == "admin").Grantable);
        Assert.True(catalog.Permissions.Single(item => item.Permission == "tenancy.settings.update").Grantable);
        Assert.False(catalog.Permissions.Single(item => item.Permission == "advisorship.manage").Grantable);
        await ApiEvidence.WriteAsync("Techo_catalogo_grantable.json", request, null, response);
    }

    private async Task SeedRolesAsync(QepApiFactory factory)
    {
        await using var seeding = factory.Services.CreateAsyncScope();
        await seeding.ServiceProvider.GetRequiredService<ITenantRoleSeeder>()
            .SeedAsync(Guid.Parse(TenantId), TestContext.Current.CancellationToken);
    }

    private static string[] OrderPermissionsOf(CatalogPayload catalog, string role) =>
    [
        .. catalog.Roles.Single(item => item.Role == role).Permissions
            // Pedidos de venta; las órdenes de compra (`purchases.order.*` y `wms.purchase_order.*`) son de otros módulos.
            .Where(permission => permission.Contains("order", StringComparison.Ordinal)
                && !permission.StartsWith("purchases.", StringComparison.Ordinal)
                && !permission.StartsWith("wms.", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal),
    ];

    private static string[] PermissionsOf(CatalogPayload catalog, string role, string prefix) =>
    [
        .. catalog.Roles.Single(item => item.Role == role).Permissions
            .Where(permission => permission.StartsWith(prefix, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal),
    ];

    [Fact]
    public async Task EffectivePermissionsReturnsWhatTheCallerActuallyHas()
    {
        var factory = host.Factory();
        using var client = CreateClient(factory, SubjectId, TenantId);
        client.DefaultRequestHeaders.Add(
            "X-Permissions",
            "advisorship.read,tenancy.settings.read");

        var response = await client.GetAsync(
            $"/api/v1/tenants/{TenantId}/authorization/me",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<EffectivePermissionsResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(body);
        Assert.Equal(Guid.Parse(TenantId), body!.TenantId);
        Assert.Equal(Guid.Parse(SubjectId), body.UserId);
        Assert.Equal(ReadOnlyPermissions, body.Permissions);
    }

    /// <summary>
    /// Preguntar "qué puedo hacer acá" no tiene que requerir un permiso en sí mismo: exigir uno
    /// vuelve la respuesta inalcanzable justo para los sujetos cuya respuesta es "casi nada",
    /// que es el caso que la UI más necesita renderizar bien.
    /// </summary>
    [Fact]
    public async Task EffectivePermissionsNeedsNoPermissionOfItsOwn()
    {
        var factory = host.Factory();
        using var client = CreateClient(factory, SubjectId, TenantId);
        client.DefaultRequestHeaders.Add("X-Permissions", "none.at.all");

        var response = await client.GetAsync(
            $"/api/v1/tenants/{TenantId}/authorization/me",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<EffectivePermissionsResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(body);
        Assert.Equal(UnknownPermissionOnly, body!.Permissions);
    }

    [Fact]
    public async Task EffectivePermissionsRejectsAnotherTenant()
    {
        var factory = host.Factory();

        // Autenticado para OtherTenant, preguntando por el tenant sembrado.
        using var client = CreateClient(factory, OtherSubjectId, OtherTenantId);

        var response = await client.GetAsync(
            $"/api/v1/tenants/{TenantId}/authorization/me",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task EffectivePermissionsRejectsAnonymous()
    {
        var factory = host.Factory();
        using var client = factory.CreateUntrackedClient();

        var response = await client.GetAsync(
            $"/api/v1/tenants/{TenantId}/authorization/me",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private static HttpClient CreateClient(
        QepApiFactory factory,
        string subjectId,
        string tenantId)
    {
        var client = factory.CreateUntrackedClient();
        client.DefaultRequestHeaders.Add("X-Subject-Id", subjectId);
        client.DefaultRequestHeaders.Add("X-Tenant-Id", tenantId);
        return client;
    }
}
