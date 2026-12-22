# El aviso de tickets sin asignar respeta el módulo Soporte apagado (tarjeta 599) — diseño

Tarjeta: 599 - [backend] Bug: el aviso de tickets sin asignar corre con el módulo Soporte apagado.
Rama: `fix/support-unassigned-alert-module-599`.

## 1. Qué y por qué

El worker del aviso de «ticket sin asignar» sigue trabajando para una empresa que tiene el módulo Soporte apagado: le manda avisos a la
campanita y le cambia marcas de sus tickets.

Criterios de aceptación (copiados de la tarjeta):

- **CA-1.** Con el módulo Soporte apagado, el worker no envía avisos ni cambia marcas de esa empresa, con prueba.
- **CA-2.** Con el módulo prendido se comporta igual que hoy.

Prototipo: ninguno
Necesidad: ninguna
Evidencia: ninguna (no cambia pantalla ni contrato HTTP; es un worker)

Decisiones pendientes del owner: ninguna.

## 2. Diseño

**Causa.** `SupportUnassignedAlertWorker.RunTenantAsync` (`SupportUnassignedAlertWorker.cs:118-124`) sólo guarda por
`ITenantDeletionState`; luego llama `HealAsync`, reclama y publica. Nunca consulta los módulos del tenant.
`SupportUnassignedAlertStore.ListEnabledAsync` filtra sólo por `UnassignedAlertEnabled`, un ajuste que sigue prendido al apagar el módulo.

**Prueba roja, ya en la rama** (`cc86f9a13`), en `UnassignedAlertWorkerTests`: `ATenantWithSupportOffGetsNoAlertUntilItIsTurnedOn` y
`ATenantWithSupportOffKeepsItsUnassignedMarksAsTheyAre`.

**Arreglo.** Capa Infrastructure del módulo Support, un solo archivo de producción. En `RunTenantAsync`, después de la guarda de
eliminación y **antes** de `HealAsync`, en el mismo scope:

- se lee el conjunto con `ITenantModules.FindAsync(tenantId, cancellationToken)`;
- si no es null y `!IsEnabled(TenantModuleKeys.Support)`, devuelve 0: ni curación, ni reclamo en `support.unassigned_alerts`, ni evento;
- un conjunto null (el tenant no existe en `tenancy.tenants`, sólo con el stub de desarrollo) no bloquea, igual que hoy.

`ITenantModules` guarda en memoria por instancia y es scoped: el scope nuevo de cada pasada lee el estado vigente. `Modules.Tenancy.Domain`
ya llega por `Modules.Support.Application`: no hay referencias de proyecto nuevas, migraciones, permisos ni cambios de contrato.

**Al prender el módulo**, el aviso pendiente sale en la pasada siguiente, porque no quedó reclamo. El tiempo con el módulo apagado cuenta
para el umbral: no se mueve `unassigned_since` ni `unassigned_alert_enabled_at`. Es lo mismo que hace el worker de Proyectos.

Glosario (`docs/glosario.md`): la empresa es el **Espacio de trabajo** (`Tenant`). «Módulo» y «ticket» no tienen entrada y no se agregan.

Alternativas descartadas:

- Filtrar en `ListEnabledAsync`: obliga al store de Support a leer `tenancy.tenant_modules` por SQL y se salta el puerto `ITenantModules`.
- Apagar `UnassignedAlertEnabled` al apagar el módulo: pierde el ajuste que eligió la empresa y mueve el arranque del reloj al prenderlo.

## 3. Código a imitar

`src/Modules/Projects/Modules.Projects.Infrastructure/ProjectsTimerRunningLongWorker.cs`, método `RunTenantAsync`: la misma guarda, en el
mismo lugar (commit `d53187c2a`). Su prueba: `TimerRunningLongWorkerTests.ATenantWithProjectsOffGetsNoAlertUntilItIsTurnedOn`.

## 4. Reglas del repo que aplican

- `CLAUDE.md`: TDD con evidencia literal de RED y GREEN; editar los `.cs` con la herramienta de edición; el implementador corre sólo sus
  pruebas filtradas y nunca el gate; commits convencionales con la línea `Session:`.
- `.claude/rules/soporte-hub-notas-encuestas.md`, «El aviso de "ticket sin asignar"…»: el worker no toca `version`, y reclamo y evento van
  en la misma transacción. No cambia.
- `.claude/rules/soporte-tickets.md`: las pruebas del worker usan host propio con los workers apagados (`OpenOwnHostAsync`), como ya lo hace
  la clase.
- `.claude/rules/pruebas-y-entorno-local.md`: integración con Testcontainers; en la Mac, Docker Desktop.
- `.claude/rules/infra-valkey-sesiones.md`: no aplica; no se tocan sus rutas ni se agrega caché.

## 5. Archivos

- Modificar `src/Modules/Support/Modules.Support.Infrastructure/SupportUnassignedAlertWorker.cs`: la guarda del módulo,
  `using Modules.Tenancy.Domain;` y una frase en el resumen XML de la clase.
- Modificar `tests/Modules/Support/Modules.Support.IntegrationTests/UnassignedAlertWorkerTests.cs`: las dos pruebas rojas ya están; se suma
  la del conjunto null (paso 2).

## 6. Pasos

1. **CA-1.** Prueba: las dos rojas de `cc86f9a13`; no se escribe otra. Córrelas y guarda el RED:
   `dotnet test tests/Modules/Support/Modules.Support.IntegrationTests --filter "FullyQualifiedName~UnassignedAlertWorkerTests"`.
   Cambio: la guarda de la sección 2 y el resumen XML. Al llegar a verde quedan confirmadas las aserciones que hoy no se alcanzan porque la
   prueba corta en la primera falla: cero filas en `unassigned_alerts` de la empresa apagada, el aviso en la pasada siguiente a prender el
   módulo, y la marca vieja de un ticket asignado sin limpiar.
2. **CA-2, conjunto null.** Prueba nueva, `ATenantWithoutAModuleSetIsStillProcessed`: un tenant sin fila en `tenancy.tenants` (id nuevo, sin
   `SeedTenantAsync`), con el aviso prendido por `EnableAlertAsync` y un `Guid` cualquiera de destinatario; un ticket con
   `unassigned_since` en null por SQL queda marcado tras `RunAsync`. Es de caracterización: pasa también sin la guarda. Para demostrar que
   protege, cambia temporalmente la condición para que null bloquee, mira el rojo y restáurala; guarda esa salida.
3. **CA-2, módulo prendido.** Sin prueba nueva: el resto de `UnassignedAlertWorkerTests` siembra todos los módulos y ya cubre aviso único,
   curación en sus dos sentidos, umbral, horario y destinatarios. La clase completa queda en verde con el comando del paso 1, sin tocar
   ninguna de esas pruebas.

## 7. Atajos prohibidos

- Filtrar sólo en `SupportUnassignedAlertStore`, o sólo antes de reclamar o publicar, dejando la curación corriendo.
- Consultar el módulo después de `HealAsync`: calla el aviso pero sigue cambiando marcas.
- Reclamar sin publicar (o con `recipient_count = 0`) para la empresa apagada: el aviso no saldría nunca al prender el módulo.
- Descartar el aviso en el consumidor de Notificaciones: tapa el síntoma y el worker sigue escribiendo.
- Tratar el conjunto null como apagado, o tragarse un error de `FindAsync`: el `catch` por tenant ya lo registra y reintenta.
- Aflojar o borrar aserciones de las pruebas rojas, o simular `ITenantModules` en vez de sembrar `tenancy.tenant_modules`.

## 8. Lo que queda al criterio del implementador

- La redacción del comentario de la guarda y de la frase del resumen XML.
- El nombre de la variable local y el nombre final y lugar, dentro de la clase, de la prueba del paso 2.
