# Plan: clientes con región en texto libre

Spec: `docs/superpowers/specs/2026-11-29-clientes-region-texto-libre-design.md`. Un solo bloque, un implementador.

## Copia literal del pedido

Ver el spec (sección «Pedido»): campo `regionName` opcional (máx. 120) en alta, detalle, dirección y perfil de facturación;
excluyente con `regionId`; sólo para países sin catálogo; columna `region_name` nullable; proveedores y cotizaciones fuera.

## Tareas

1. **Dominio** (`Modules.Customers.Domain`): `RegionName` en `CustomerContactInfo`, `CustomerAddressDetails`,
   `CustomerBillingProfileDetails` y en `Customer`, `CustomerAddress`, `CustomerBillingProfile`; normalización (recorte,
   vacío = null, 120), carril CO y ambigüedad. Pruebas unitarias primero (RED = fallo de compilación).
2. **Aplicación** (`Modules.Customers.Application`): `RegionName` en DTOs, requests, comandos e interfaces de escritura;
   reglas del validador (longitud, CO); `ICustomerGeographyLookup.HasRegionCatalog`; `CustomerRegionRules` (ambiguo,
   país con catálogo); mapeo al detalle; conservación en Excel y `CustomerProvisioning`.
3. **Infraestructura y API:** mapeo EF (`region_name`), migración `AddCustomerRegionName`, endpoints, adaptador
   `CustomerGeographyLookup.HasRegionCatalog`.
4. **Pruebas:** unitarias de Customers completas; integración filtrada por el nombre de las pruebas nuevas; simulacro
   `.\scripts\test-feature.ps1 -DryRun`.

## No hacer

Proveedores, cotizaciones (`QuotePartyFields`), `docs/estado.md`, el gate, push, merge.
