# Clientes: región/provincia en texto libre cuando el país no tiene catálogo

Tarjeta: <https://trello.com/c/dLTMJz9m> (`[backend]`). Rama `feature/customers-region-name`. Contrato propuesto por el owner
(«tómalo sin consultar»); no cambia el contrato de rutas existentes, sólo añade un campo opcional.

## Pedido (copia literal de la tarjeta)

> Clientes: región/provincia en texto libre cuando el país no tiene catálogo de regiones
>
> Campo opcional `regionName` (string?, máx. 120, recortado, vacío = null) junto a `regionId`, en las mismas cuatro formas
> que hoy llevan `RegionId`: alta, detalle, dirección y perfil de facturación. `regionId` y `regionName` son excluyentes.
> `regionName` sólo se acepta si el país NO tiene catálogo de regiones (`regionKind` nulo en `GET /countries`); si el país
> sí tiene catálogo, o es Colombia, 422 en la clave `RegionName`. El detalle devuelve `regionName` (null si no hay).
> Ausente = no cambia donde hoy `RegionId` ausente no cambia. Columna nueva nullable `region_name` (varchar 120) con
> migración. Fuera de alcance: proveedores y cotizaciones (`QuotePartyFields`, `SupplierForm`).

## Contrato final

Campo nuevo `regionName` (`string?`) en:

| Forma | Tipo / ruta |
| --- | --- |
| Alta de cliente | `CreateCustomerRequest` (`POST /tenants/{tenantId}/customers`), también dentro de `billingProfiles[]` |
| Edición de cliente | `UpdateCustomerRequest` (`PUT …/customers/{id}`) |
| Dirección | `CustomerAddressRequest` (`POST` y `PUT …/addresses`) y `CustomerAddressDto` |
| Perfil de facturación | `CustomerBillingProfileRequest` (`POST` y `PUT …/billing-profiles`) y `CustomerBillingProfileDto` |
| Detalle | `CustomerDto.regionName`, `CustomerAddressDto.regionName`, `CustomerBillingProfileDto.regionName` (null si no hay) |

Reglas (todas por campo con el mapa `errors`, clave `RegionName`; en un perfil del alta, `BillingProfiles[i].RegionName`):

- Se recorta; vacío o espacios es `null`; máximo 120 caracteres (`validation.failed` y, en el dominio,
  `customers.customer.region_name_too_long` / `customers.address.region_name_too_long` /
  `customers.billing_profile.region_name_too_long`).
- Con país `CO` (o en blanco, que cuenta como `CO`): 422 `validation.failed` en `RegionName` (el departamento sale de la
  ciudad). Red del dominio: `…region_name_lane_invalid`, igual que `…region_lane_invalid`.
- Con `regionId` y `regionName` a la vez: 422 `customers.region.ambiguous`, mapa `errors` con la clave `RegionName`.
- Con un país que tiene catálogo de regiones (hoy `CO` y `ES`, `Geography.CountryCatalogs`): 422
  `customers.customer.region_name_not_allowed` / `customers.address.region_name_not_allowed` /
  `customers.billing_profile.region_name_not_allowed`, clave `RegionName`. Un país sin catálogo (por ejemplo `FR`, `MX`)
  lo acepta.
- Ausente: el POST de una dirección o perfil lo deja en blanco; el PUT reemplaza (omitir lo borra), la misma regla que
  `regionId`. No hay ningún camino «no tocar»: ningún endpoint de clientes tiene hoy semántica de parche para `regionId`.

## Decisiones de implementación

1. **Excluyentes = 422, no se ignora `regionName`.** Ningún otro campo del módulo se ignora en silencio (la ciudad escrita
   con `CityId` en CO es 422), así que se mantiene: `customers.region.ambiguous`, lanzado antes de consultar Geography.
2. **El módulo no conoce el catálogo de países.** `Customers.Application` no puede referenciar Geography
   (`CustomersLayerTests`), así que se añade `ICustomerGeographyLookup.HasRegionCatalog(string country)`; el adaptador
   `CustomerGeographyLookup` (Bootstrapper) responde con `CountryCatalogs.Find(country) is not null`. No hay referencia
   nueva entre módulos ni cambio en `ArchitectureTests`.
3. **Validador y handler.** El validador (FluentValidation, sin E/S) cubre longitud y Colombia; el handler, en
   `CustomerRegionRules.ResolveRegionAsync`, cubre ambigüedad y país con catálogo. El dominio repite longitud, carril CO y
   ambigüedad como red.
4. **Persistencia (expand).** Columna `region_name varchar(120)` nullable en `customers.customers`,
   `customers.customer_addresses` y `customers.customer_billing_profiles`, sin backfill. El `CHECK` de carril de ciudad
   (`CK_customer_addresses_city_lane` y análogos) no se toca: la regla vive en el dominio y evita reescribir una restricción
   en tablas en uso. Sólo hay migración del módulo Customers.
5. **Conservación.** Toda ruta que conserva `RegionId` conserva `RegionName`: importación por Excel (fila sin ciudad) y
   completar un cliente incompleto desde Shopify/Messaging (`CustomerProvisioning`), con la misma condición (carril de
   afuera y mismo país). La fusión de clientes no copia región hoy (`CustomerMergeStore`), y no se cambia.
6. **Detalle.** `CustomerDto.RegionName`, `CustomerAddressDto.RegionName` y `CustomerBillingProfileDto.RegionName` se llenan
   desde el agregado; no hay consulta a Geography.

## Decisiones pendientes del owner (fuera de alcance, no implementadas)

- **Cotizaciones:** `QuotationCustomerLookup` / `QuotationCustomerBillingProfileRef` siguen leyendo sólo `region_id`
  (resuelto contra Geography). Un perfil con `regionName` se copia a la cotización sin región. Copiar `regionName` obliga a
  añadir el campo a `QuotePartyFields` (contrato de Quotations y su PDF).
- **Proveedores:** `SupplierForm` y su módulo tienen su propia región; no se tocan.
- **Restricción de base:** si se quiere que la base también rechace `region_name` en CO, hace falta recrear los `CHECK`
  de carril en una migración aparte.
