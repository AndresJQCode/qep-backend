# Proveedores: el tipo de documento se valida por país

Fecha: 2026-11-28. Tarjeta: https://trello.com/c/Apypxcix. Rama `fix/suppliers-document-type-by-country`.

## Pedido (copia literal de la tarjeta)

> Hoy un proveedor acepta cualquiera de los diez códigos con cualquier país: `SupplierWriteRules.cs:69-73` sólo revisa
> que el código exista […]. Con eso, por la API se puede guardar un proveedor de Colombia con `CED_JUR` o uno de Costa
> Rica con `NIT`.
>
> Regla: `DocumentTypesByCountry.IsAllowed(identificationType, country)`. Si falla, 422
> `suppliers.supplier.document_type_not_allowed`, con la clave `IdentificationType` en `errors`.
>
> Lo que no cambia: un proveedor vinculado no entra en la regla […]; un proveedor ya guardado que no cumple la regla se
> sigue pudiendo guardar si no cambian ni el tipo ni el país […]; la regla numérica (`DocumentNumberFormat`) y el índice
> de unicidad.

## Lo verificado en el código

- `SupplierWriteRules` (validador) sólo comprueba que el código exista. `Supplier.Apply` tampoco mira el país.
- En clientes la regla vive **en dos sitios**: el validador (`CustomerWriteRules.cs:102`) responde
  `422 validation.failed` con `errors.IdentificationType`, y el dominio (`Customer.EnsureDocumentAllowedForCountry`)
  lanza `customers.customer.document_type_not_allowed` con el mismo mapa. Por HTTP gana el validador, así que **el
  formulario de clientes recibe `validation.failed`, no el código de dominio**.
- Clientes **no** tiene la excepción «ya guardado y sin cambios»: rechaza siempre. Su excepción de «registro
  incompleto» es la de un cliente sin documento, que no aplica a proveedores (el documento es obligatorio).
- El validador no conoce el proveedor guardado, así que no puede aplicar la excepción «sin cambios». Sólo el dominio
  (`Supplier.Apply`) tiene a la vez el par guardado y el nuevo.
- `SuppliersDomainException` no implementa `IHasFieldErrors`; sin eso el 422 de dominio sale sin mapa `errors`
  (`ApiExceptionHandler.cs:78`).

## Diseño

1. La regla va **sólo en el dominio**, en `Supplier.Apply`, después de normalizar tipo y país:
   - proveedor vinculado (`LinkedTenantId is not null`): no se evalúa;
   - en una actualización, si el tipo y el país son los mismos que los guardados: no se evalúa;
   - en cualquier otro caso, si `DocumentTypesByCountry.IsAllowed(tipo, país)` es falso, lanza
     `SuppliersDomainException("suppliers.supplier.document_type_not_allowed", …)` con
     `errors["IdentificationType"]`.
2. `SuppliersDomainException` implementa `IHasFieldErrors` (mismo patrón que `CustomersDomainException`), con el mapa
   opcional. Los demás códigos de proveedores no cambian.
3. El validador **no** gana una regla de país: con ella el 422 sería `validation.failed` y la excepción «sin cambios»
   no se podría aplicar.
4. Se corrigen los comentarios de `IdentificationType.cs` y de `SupplierWriteRules.cs` («NIT, CC y CE»).

## Contrato

- Rutas y permisos: sin cambios (`POST` y `PUT` de proveedores).
- Nuevo 422: `code = suppliers.supplier.document_type_not_allowed`, `errors.IdentificationType = ["The identification
  type is not allowed for the country."]`.

## Pruebas

- Unitarias del dominio: rechaza un par inválido al crear; lo acepta válido; un vinculado no se evalúa; una
  actualización sin cambio de tipo ni país con par inválido guarda; cambiar sólo el país a uno que no acepta el tipo
  se rechaza; el mapa `errors` trae `IdentificationType`.
- Integración filtrada: `POST` con `CO` + `CED_JUR` responde 422 con el código y el mapa.

## Decisión pendiente del owner

- **Dónde va la regla, y por tanto qué código recibe el formulario.** Recomendación: sólo en el dominio, con el código
  propio (`suppliers.supplier.document_type_not_allowed`). Así se cumplen el contrato de la tarjeta y la excepción «sin
  cambios». La alternativa, copiar a clientes al pie de la letra (validador más dominio), daría `validation.failed`.
  Esa alternativa obliga a quitar la excepción «sin cambios», y editar el teléfono de un proveedor viejo fallaría.
