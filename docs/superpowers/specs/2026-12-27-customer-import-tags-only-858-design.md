# 858 - Clientes: la importación dice qué fila sólo sumó etiquetas

- Tarjeta: 858 `[backend]`, <https://trello.com/c/4bLb4iW9>.
- Rama: `feature/customer-import-tags-only-858`, desde `develop`.

En las rutas, `A` es `src/Modules/Customers/Modules.Customers.Application` y `T` es `tests/Modules/Customers/Modules.Customers`
(`T.UnitTests/X.cs` es `tests/Modules/Customers/Modules.Customers.UnitTests/X.cs`).

## 1. Qué y por qué

La pantalla avisa que una fila «sólo sumó etiquetas» mirando `imported[].cuc === null`. Falla cuando, en el mismo archivo, una
fila completa a un cliente incompleto y otra posterior, con el mismo teléfono y sin los datos obligatorios, sólo suma etiquetas:
responde con el CUC recién creado y se ve como «Actualizado».

Contrato: cada elemento de `imported` suma `tagsOnly: boolean`, nunca nulo. Ruta, permiso, errores, `cuc`, `action` y lo que se
guarda no cambian.

Criterios de aceptación, literales de la tarjeta:

- CA-1: «Con dos filas como las de arriba, la segunda llega con `tagsOnly: true`, con prueba.»
- CA-2: «Una fila que completa o actualiza la ficha llega con `tagsOnly: false`.»

Escenarios: ninguno. Decisiones pendientes del owner: ninguna. Atajos aprobados: ninguno.

Prototipo: la tarjeta no trae línea.
Necesidad: https://trello.com/c/aQjCnPdB
Evidencia: ninguna

## 2. Diseño

**DTO (Application).** `ImportedCustomerRow`, en `A/CustomersDtos.cs`, suma `bool TagsOnly` como último parámetro. El JSON sale en
camelCase, como los demás campos.

**Handler (Application).** La decisión ya existe: `CandidateRow.TagsOnly`, que `SweepRows` pone con `AsTagsOnly()`.
`CreateOrUpdateCustomersAsync` sólo la copia; no se calcula nada nuevo. Son los tres únicos sitios de `src` que construyen el record:

| Camino | `cuc` | `tagsOnly` |
| --- | --- | --- |
| Rama `candidate.TagsOnly`: el cliente estaba incompleto antes del archivo y la fila no trae lo que exige un alta | `null`, o el CUC si una fila anterior lo completó | `true` |
| Actualizar o completar, por `Cuc` o por teléfono | con valor | `false` |
| Alta | con valor | `false` |

- **Cliente ya completo antes del archivo:** una fila con sólo nombre, teléfono y etiquetas no pasa por `AsTagsOnly()` (exige
  `!customer.IsComplete`), sino por `Update`, que escribe el nombre. `false` es correcto: actualizó la ficha.
- **Fila de sólo etiquetas con la celda «Etiquetas» vacía:** también es `true`. El campo dice que la ficha no se tocó, no que
  hubiera etiquetas para sumar. Hoy esa fila ya responde igual que las demás de su camino.

**Comentario XML del DTO.** Dice qué es el campo y qué pantalla lo obliga: el resumen de la importación de clientes avisa en cada
fila si sólo sumó etiquetas, y `Cuc` en `null` no alcanza, porque una fila anterior del mismo archivo pudo completar a ese
cliente. El record tiene hoy dos `<summary>` seguidos: el texto va en el segundo, junto al de `Cuc`.

Decisión tomada: `TagsOnly` es obligatorio, sin valor por defecto; alternativa: `bool TagsOnly = false`; se deshace con: poner el valor por defecto en el record.
El valor por defecto dejaría compilar un camino nuevo que olvide decirlo, y respondería `false` sin aviso. Los `= null` de los
otros DTOs son para cuerpos de petición de un frontend viejo; éste es de respuesta y lo arma sólo el handler.

Descartadas:

- Un tercer valor de `action` (`"tagged"`): la tarjeta pide que `action` no cambie, y rompería a quien compara con `"updated"`.
- Devolver `cuc: null` en esa fila: el cliente sí tiene CUC, y la tarjeta pide que `cuc` no cambie.
- Deducirlo al final comparando filas del mismo cliente: repite una decisión que el plan ya tomó.

Cambio de contrato: aditivo. `qep-frontend` puede leerlo cuando quiera; mientras, sigue funcionando con `cuc`.

## 3. Código a imitar

- Campo de respuesta con su motivo en el comentario: `Cuc` en `ImportedCustomerRow` y `MergedIntoCuc` en `ImportRowError`
  (`A/CustomersDtos.cs`).
- Prueba unitaria: `ARowWithoutTheCreationDataOnlyAddsItsTags` y `CompletingReservesOneCucPerCustomer`
  (`T.UnitTests/ImportCustomersPhoneMatchTests.cs`), con `FromWhatsApp()`, `CompleteRow(...)` y `Row(...)`.
- Prueba del JSON: `ImportingCompletesOrOnlyTagsAnIncompleteCustomer` (`T.IntegrationTests/CustomerImportPhoneMatchApiTests.cs`).

## 4. Reglas del repo que aplican

- `CLAUDE.md`, «Convenciones del backend»: APIs como backend for frontend, y el motivo se escribe en el DTO.
- `CLAUDE.md`, «Specs, planes y contratos no piden aprobación»: el cambio de contrato se registra en el comentario de cierre.
- `CLAUDE.md`, «Reglas duras» (TDD, commits con `Session:`) y «Verificación» (integración filtrada por nombre; sin gate).
- `CLAUDE.md`, «Gotchas generales»: los `.cs` se editan con la herramienta de edición, no con `Set-Content`.
- `.claude/rules/customers.md`: la importación decide todo en memoria antes de escribir (tarjeta 854); un incompleto reconocido
  por teléfono se completa o sólo se etiqueta (tarjeta 846).

## 5. Archivos

- `A/CustomersDtos.cs`: `ImportedCustomerRow.TagsOnly` y su comentario.
- `A/ImportCustomers.cs`: las tres construcciones del record en `CreateOrUpdateCustomersAsync`.
- `T.UnitTests/ImportCustomersPhoneMatchTests.cs`: una prueba nueva, y el quinto argumento en las tres que construyen el record.
- `T.IntegrationTests/CustomerImportPhoneMatchApiTests.cs`: `tagsOnly` en el JSON de los dos casos.
- `README.md`, «Clientes: importación por Excel y etiquetas», viñeta «Cliente incompleto»: nombra `imported[].cuc` en `null`;
  suma `imported[].tagsOnly` y que `cuc` trae valor si otra fila del archivo lo completó.

Verificado: no hay otra construcción del record ni otro consumidor en el repo. Ningún snapshot ni archivo OpenAPI versionado fija
la respuesta; el endpoint la declara con `.Produces<ImportCustomersResponse>` y no cambia. `CustomerStatusAndImportApiTests`
deserializa el tipo y no necesita cambios. `.claude/rules/customers.md` y `docs/glosario.md` no nombran el campo. Sin migración.

## 6. Pasos

1. **RED (CA-1, CA-2).** En `ImportCustomersPhoneMatchTests`:
   - Nueva, `ATagsOnlyRowAfterTheOneThatCompletesSaysItOnlyAddedTags`: cliente `FromWhatsApp()`; fila 2 `CompleteRow(2)` y fila 3
     `Row(3, "Otro Nombre", tags: "Feria")`, con el mismo teléfono. Afirma que no hay errores; que las dos filas llegan con el CUC
     `"08000100"` y `action` `"updated"`; que la 2 trae `TagsOnly` en `false` y la 3 en `true`; y que el nombre del cliente
     sigue siendo `"Laura Pérez"`.
   - `ARowWithNamePhoneAndTagUpdatesTheCustomerWithThatPhone` (cliente completo antes del archivo) y
     `ACompleteRowCompletesTheIncompleteCustomer` esperan `false`; `ARowWithoutTheCreationDataOnlyAddsItsTags` espera `true` en su
     fila 2 y `false` en la 3, que crea.

   Evidencia: la salida del build, que falla porque el record no tiene `TagsOnly`.

   **GREEN.** El parámetro con su comentario; `true` en la rama `candidate.TagsOnly` y `false` en las otras dos. Corre
   `ImportCustomersPhoneMatchTests` completa.
2. **JSON (CA-1, CA-2).** `ImportingCompletesOrOnlyTagsAnIncompleteCustomer` afirma `!rowHasTheCreationData` contra
   `imported.GetProperty("tagsOnly").GetBoolean()`: el nombre en camelCase y el valor por HTTP. Escríbela antes del GREEN del paso 1
   y córrela después, filtrada por su nombre; no hace falta levantar contenedores para el RED.
3. **README.** La viñeta de §5, en el mismo commit que el contrato.

## 7. Atajos prohibidos

- Poner `TagsOnly = false` por defecto para no tocar las pruebas que construyen el record.
- Calcular el campo con `customer.Cuc is null` o `!customer.IsComplete` al escribir: es el mismo error de la tarjeta.
- Cambiar `cuc` o `action` para que la pantalla acierte sin el campo.
- Probar sólo el caso de `cuc` en `null`, que hoy ya se distingue, y no el de las dos filas.
- Tocar `SweepRows`, `AsTagsOnly()` o lo que se guarda.

## 8. Lo que queda al criterio del implementador

- La redacción final del comentario XML y de la viñeta del README, mientras digan lo de §2 y §5.
- Pasar `false` literal o `candidate.TagsOnly` en las dos ramas que no son de sólo etiquetas, y usar o no argumento con nombre.
- Si los pasos van en uno o dos commits.

Risk: bajo. Campo aditivo que copia una decisión existente; no toca datos guardados.
