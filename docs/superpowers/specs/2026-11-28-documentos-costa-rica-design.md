# Tipos de documento de Costa Rica

Fecha: 2026-11-28. Estado: **aprobado por el owner en conversación (2026-11-28), con las cuatro propuestas.** Tarjeta: <https://trello.com/c/I2t3vqCz>.

## Por qué

Hay clientes y partes de cotización en Costa Rica. Hoy cualquier país que no sea CO ni ES cae en la lista genérica
`TAX_ID` y `PASAPORTE`. El owner pidió los documentos reales de Costa Rica: cédula de identidad, DIMEX y pasaporte.

## Lo verificado en el código (develop `42f29f599`)

- **La tabla compartida:** `BuildingBlocks.Domain/Identification/DocumentTypesByCountry` tiene siete códigos (`NIT`, `CC`,
  `CE`, `PASAPORTE`, `NIF`, `NIE`, `TAX_ID`) y `AllowedFor` distingue `CO`, `ES` y el resto. Un test de paridad la ata a
  `CompanyDocumentTypes` de Companies.
- **Las copias en enum:** `Customers.Domain.IdentificationType`, `Quotations.Domain.PartyIdentificationType` y
  `Suppliers.Domain.IdentificationType`. Se guardan como texto (`ToWire`), así que agregar valores no exige migración de
  datos.
- **Restricciones de la base:**
  - `CK_companies_document_type` (Companies) lista los códigos permitidos. Si Companies entra, necesita migración.
  - `pos.sales.customer_identification_type` es `varchar(10)`: **ningún código nuevo puede pasar de 10 caracteres**, o el
    POS falla al guardar.
  - Clientes, mayoristas y perfiles de facturación usan `varchar(16)`.
- **Numéricos:** `DocumentNumberFormat` exige sólo dígitos en `NIT`, `CC` y `CE`.
- **Fuera de este repo:** hay copias en `qep-frontend` (`company-document-types.ts`), en el storefront y en los
  importadores.

## Diseño propuesto

### Códigos

| Código | Documento | Para quién | Sólo dígitos |
|---|---|---|---|
| `CED_FIS` | Cédula física | ciudadanos costarricenses | sí (9) |
| `DIMEX` | DIMEX | residentes extranjeros | sí (11 o 12) |
| `CED_JUR` | Cédula jurídica | personas jurídicas | sí (10) |
| `PASAPORTE` | Pasaporte | ya existe | no |

- **Los códigos son cortos a propósito:** el POS guarda hasta 10 caracteres. «Física» y «jurídica» son los nombres que
  usa Hacienda de Costa Rica, y evitan confundir esta cédula con la `CC` de Colombia.
- **`AllowedFor("CR")` = [`CED_FIS`, `DIMEX`, `CED_JUR`, `PASAPORTE`],** en ese orden, que es el de pantalla.
- **Los tres códigos nuevos sólo admiten dígitos**, como `NIT`, `CC` y `CE`. El largo exacto no se valida, igual que en
  los otros tipos.
- **Regla de persona:** en Costa Rica una persona jurídica se identifica con `CED_JUR`, igual que la regla del NIT en
  Colombia, que también mira el país de la parte. Una persona natural no puede usar `CED_JUR`.

### Dónde aplica

Clientes, perfiles de facturación, partes de cotización y pedido, proveedores, empresas facturadoras, POS, tienda,
compradores, soporte y mayoristas: todos los que hoy leen `DocumentTypesByCountry` o una copia de la tabla. Sin eso, un
cliente de Costa Rica tendría un documento que su proveedor o su empresa no aceptan.

### Siigo

Siigo no tiene códigos de Costa Rica. Se proponen estos `id_type`, por confirmar con contabilidad, igual que la tarjeta de
Siigo exterior:
- `CED_FIS`, `DIMEX` y `CED_JUR` como documento de extranjero, `50` (Tax ID);
- `PASAPORTE` como hoy.

## Decisiones pendientes del owner

1. **¿Se agrega la cédula jurídica?** No estaba en tu lista. Propongo que sí, y que una jurídica de Costa Rica quede
   obligada a usarla.
2. **Los nombres de los códigos:** `CED_FIS`, `DIMEX` y `CED_JUR`, de 10 caracteres o menos por el POS.
3. **El alcance:** todos los módulos que usan la tabla, incluidos proveedores y empresas facturadoras.
4. **Siigo:** mandar los tres como `50` hasta que contabilidad confirme otro valor.

## Fuera de alcance

- Validar el largo exacto o el dígito de control.
- Otros países de Centroamérica.

## Pruebas (TDD)

- **Unitarias:**
  - `DocumentTypesByCountry.AllowedFor("CR")` y la paridad con `CompanyDocumentTypes`;
  - cada enum acepta los tres códigos;
  - los tres códigos sólo admiten dígitos;
  - la regla jurídica → `CED_JUR` en Costa Rica, en clientes y en la parte de facturación;
  - el mapeo de Siigo.
- **Integración, filtrada por nombre:** crear un cliente de Costa Rica con `CED_FIS`, una empresa con `CED_JUR` (pasa por
  la migración de `CK_companies_document_type`) y una venta POS con `DIMEX`.

## Entrega

La parte del frontend, el storefront y los importadores va en tarjetas propias, con estos códigos y sus etiquetas.
