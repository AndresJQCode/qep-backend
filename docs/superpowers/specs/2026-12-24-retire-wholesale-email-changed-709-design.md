# 709 - Retirar los correos «cambió el correo del distribuidor» que ya nadie publica

Plan cerrado para implementar. Las líneas citadas son de `develop` en `b1ef350d7`.

## 1. Qué y por qué

Desde la 598 (<https://trello.com/c/e3QEWqgx>, merge `28b30424f`) nadie escribe `wholesale.distributor-email-changed.v1`. Sus
dos workers de correo se dejaron a propósito para drenar lo que quedara en el outbox (D-6 de
`2026-12-22-wholesale-invitation-email-598-design.md`). La precondición ya se cumple: la 598 está en «Desplegado» y el owner
comentó «Outbox en 0» el 2026-12-24. Tarjeta: <https://trello.com/c/B7uptcCU>.

Criterios de aceptación:

- **CA1.** `WholesaleEmailChanged` y `distributor-email-changed` no aparecen en `src` ni en `tests`; el build y las unitarias de Notifications quedan en verde.
- **CA2.** Sin migraciones y sin borrar filas del outbox.

Prototipo: ninguno

Necesidad: ninguna

Evidencia: ninguna

Pedido, copiado literal («Deuda: retirar los correos "cambió el correo del distribuidor" que ya nadie publica»):

> - Retirar los workers de `WholesaleEmailChanged` y su plantilla: src/Modules/Notifications/Modules.Notifications.Infrastructure/Messaging/WholesaleEmailChangedDeliveryWorker.cs, src/Modules/Notifications/Modules.Notifications.Application/WholesaleEmailChangedEmailTemplate.cs, su registro en NotificationsInfrastructureExtensions.cs (líneas 78-79) y sus pruebas (tests/Modules/Notifications/Modules.Notifications.UnitTests/WholesaleEmailChangedDeliveryWorkerTests.cs). Desde la 598 nadie escribe `wholesale.distributor-email-changed.v1`.
> - Quitar de .claude/rules/mayorista-compras.md (~línea 59-61) la mención a esos workers.

### Lo verificado en el código

- **Nadie publica el evento.** `WholesaleEventPublisher` sólo conserva `distributor-invited`, `distributor-invitation-notice` y
  `distributor-invitation-link`; en `src`, el nombre del evento sólo está en el worker que se retira.
- **La tarjeta no lo dice: dos pruebas cuentan los workers registrados y esperan 20**, una unitaria
  (`NotificationsDeliveryWorkerTests.cs:111`) y una de integración (`DeliveryWorkersHarnessTests.cs:33`). Quedan en 18.
- **Otra referencia:** el comentario de `PayrollLeaveRequestSubmittedDeliveryWorker.cs:14` cita la clase como precedente.
- **`wholesale-email-changed`** sólo está en los `Consumer` del worker que se retira; no hay lista de plantillas ni de
  consumidores que limpiar.
- Las razones `recipient_email_unavailable` y `tenant_name_unavailable` las declara cada worker para sí; ninguno usa las del que
  se retira. No queda helper, recurso ni paquete sin uso.
- `README.md` y `docs/` (fuera de `docs/superpowers/`) no nombran estos workers, su plantilla ni el evento.

## 2. Diseño

- **Application (Notifications):** se borra la plantilla `WholesaleEmailChangedEmailTemplate`.
- **Infrastructure (Notifications):** se borra `WholesaleEmailChangedDeliveryWorker.cs` completo (la clase base y los dos
  consumidores, al correo anterior y al nuevo) y sus dos registros con su comentario.
- **Domain, Wholesale, Api, Bootstrapper y base de datos:** nada. El contrato HTTP no cambia.
- **Datos:** las filas ya escritas en `platform.outbox_messages`, en el inbox de Notifications y en
  `notifications.notifications` se quedan. Sin el worker, un evento que apareciera no se entregaría, y por eso la precondición
  era el outbox en 0.

Decisión tomada: el comentario de Payroll cita `WholesaleInvitationDeliveryWorker`, que sigue vivo, escribe el nombre del evento
literal y no referencia a su productor, que es justo lo que ese comentario explica; alternativa: `SupplierExportDeliveryWorker`,
el precedente original; se deshace con: editar ese comentario.

Decisión tomada: corregir también la evidencia `NotificationsInfrastructureExtensions.cs:134-137` de `MultiReplicaInventory.cs:385`,
porque este cambio corre esas líneas; alternativa: dejarla vieja, ya que ninguna prueba compara el número; se deshace con: editar
esa cadena.

Decisión tomada: la regla conserva que se retiraron `ReplaceEmail` y el evento, y sólo pierde la frase de los workers;
alternativa: quitar toda la nota, pero explica por qué el correo ya no se reemplaza; se deshace con: editar la regla.

Alternativas descartadas:

- Quitar sólo el registro y dejar las clases: queda código muerto y no cumple CA1.
- Una migración que limpie outbox, inbox o notificaciones viejas: CA2 la prohíbe y borra historial.
- Una prueba nueva que compruebe que las clases no existen: es tautológica; eso ya lo muestran el grep y el conteo.

## 3. Código a imitar

- El commit `0e032500a` (`refactor(wholesale): retire the email replacement on accept`): la otra mitad de este retiro.
- El commit `a0a01ca47` (`test(notifications): count the two leave request email workers in the consumer inventory`): cómo se
  ajusta el conteo cuando cambia el número de workers.
- `WholesaleInvitationDeliveryWorker.cs:12-17`: cómo se cita un precedente en el comentario de cabecera.

## 4. Reglas del repo que aplican

- `CLAUDE.md`:
  - El `Up` de una migración nunca borra datos; aquí no hay migración.
  - TDD con evidencia literal de RED y GREEN; el implementador no corre el gate.
  - Los `.cs` se editan con la herramienta de edición, no con `Get-Content`/`Set-Content`.
  - Si un documento contradice al código, se corrige el documento; las ramas no tocan `docs/estado.md`.
  - Conventional commits que terminan con `Session:`, sin `Co-Authored-By`.
- `.claude/rules/mayorista-compras.md`: la viñeta «La invitación sólo la acepta la cuenta del correo invitado» se edita; su
  regla no cambia.
- `.claude/rules/pruebas-y-entorno-local.md` (`tests/**`): `DOCKER_HOST` se escribe `npipe://./pipe/kiri` para Testcontainers.
- `.claude/rules/build-y-despliegue.md` (`tests/ArchitectureTests/**`): la evidencia de `MultiReplicaInventory` que se corre se
  actualiza en el mismo commit. No hay hosted service nuevo ni retirado: el único sigue siendo `NotificationsDeliveryWorker`.
- `.claude/rules/tenancy-y-servicios.md` (outbox): los workers de Notifications leen el outbox por `EventName` con su propio
  inbox; retirar uno no exige tocar el dispatcher.

## 5. Archivos

Borrar:

- `src/Modules/Notifications/Modules.Notifications.Infrastructure/Messaging/WholesaleEmailChangedDeliveryWorker.cs`: la base y
  los dos consumidores.
- `src/Modules/Notifications/Modules.Notifications.Application/WholesaleEmailChangedEmailTemplate.cs`: la plantilla.
- `tests/Modules/Notifications/Modules.Notifications.UnitTests/WholesaleEmailChangedDeliveryWorkerTests.cs`: sólo prueba lo
  retirado.

Modificar:

- `src/Modules/Notifications/Modules.Notifications.Infrastructure/NotificationsInfrastructureExtensions.cs`: quitar las líneas
  77-79 (el comentario y los dos registros).
- `src/Modules/Notifications/Modules.Notifications.Infrastructure/Messaging/PayrollLeaveRequestSubmittedDeliveryWorker.cs`: el
  precedente del comentario (línea 14).
- `tests/Modules/Notifications/Modules.Notifications.UnitTests/NotificationsDeliveryWorkerTests.cs`: conteo de 20 a 18 y su
  comentario (líneas 108-111).
- `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/DeliveryWorkersHarnessTests.cs`: conteo de 20 a 18 y su
  comentario (líneas 31-33).
- `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs`: la evidencia de la línea 385.
- `.claude/rules/mayorista-compras.md`: la frase de las líneas 59-61.

## 6. Pasos

No hay comportamiento nuevo, así que no hay prueba nueva. El RED es el conteo que ya existe, y la evidencia del retiro es el
grep con resultados antes y cero después, el build y las unitarias de Notifications.

1. **Grep antes (CA1).** Guarda la salida, que debe traer resultados:
   `git grep -inE "wholesale-?email-?changed|distributor-?email-?changed" -- src tests`
2. **RED (CA1).** Cambia sólo el 20 por 18 en `NotificationsDeliveryWorkerTests` y corre
   `dotnet test tests/Modules/Notifications/Modules.Notifications.UnitTests --filter "FullyQualifiedName~OnlyOneNotificationsHostedServiceIsRegistered"`.
   Debe fallar con 18 esperado y 20 encontrado.
3. **Retiro (CA1).** Borra los tres archivos, quita las líneas 77-79 del registro y corrige el comentario de Payroll. Repite la
   prueba del paso 2: verde. Ajusta el comentario del conteo para que cuadre con 18 sin nombrar los avisos retirados.
4. **Conteo de integración y evidencia.** Pon 18 en `DeliveryWorkersHarnessTests`, con su comentario al día, y corrige la
   evidencia de `MultiReplicaInventory` a las líneas en que quedó el bloque (tres menos: 131-134). Corre, filtradas:
   - `dotnet test tests/Modules/Notifications/Modules.Notifications.IntegrationTests --filter "FullyQualifiedName~TheSwitchPutsTheDeliveryLoopBackWithAllItsConsumers" -e DOCKER_HOST=npipe://./pipe/kiri`
   - `dotnet test tests/ArchitectureTests/ArchitectureTests --filter "FullyQualifiedName~MultiReplicaInventoryTests|FullyQualifiedName~NotificationsLayerTests"`

   Commit de los pasos 2 a 4: `refactor(notifications): retire the distributor email changed emails`.
5. **Regla.** En `.claude/rules/mayorista-compras.md`, el paréntesis queda «(se retiraron `ReplaceEmail` y el evento
   `wholesale.distributor-email-changed.v1`)». Comprueba que `git grep -n "workers de Notifications que lo entregaban" -- .claude`
   da cero. Commit: `docs(rules): drop the retired distributor email workers`.
6. **Cierre (CA1, CA2).**
   - El grep del paso 1 da cero resultados.
   - `dotnet build Backend.slnx`, sin pipe, termina con código 0.
   - `dotnet test tests/Modules/Notifications/Modules.Notifications.UnitTests` completo, en verde.
   - `git diff --name-only b1ef350d7...HEAD` muestra sólo los archivos de la sección 5 y este spec, sin nada en `Migrations/`.

## 7. Atajos prohibidos

- Dejar la clase, la plantilla o el registro comentados, con `[Obsolete]` o detrás de una opción.
- Renombrar o partir los literales para que el grep dé cero.
- Cambiar los `Assert.Equal(20, …)` por `NotEmpty`, un mínimo o un conteo calculado: se escribe el literal 18.
- Dejar el conteo de integración en 20 porque no se corrió: es la roja que saldría en el gate.
- Agregar una migración o un `DELETE` sobre outbox, inbox o notificaciones.
- Reescribir specs o planes históricos que nombran estos workers, o tocar `docs/estado.md`.
- Aprovechar para refactorizar `WholesaleInvitationDeliveryWorker` u otros workers.

## 8. Lo que queda al criterio del implementador

- La redacción de los dos comentarios de conteo, mientras cuadren con 18.
- El ajuste de los saltos de línea en los comentarios y en la regla que se editan.

Si el grep final encuentra una referencia que no está en este spec, se retira y se anota en el cierre. Si encuentra algo que
todavía publica el evento, se detiene y se reporta.
