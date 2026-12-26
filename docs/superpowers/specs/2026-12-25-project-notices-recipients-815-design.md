# 815 - Deuda: avisos de proyecto a un líder sin permiso o con el módulo apagado

- Tarjeta: <https://trello.com/c/ZfUF66LO>. Viene de <https://trello.com/c/nf3MT5jN> (812).
- Rama: `fix/project-notices-recipients-815`, desde `develop` `22dc7ed42`.
- Spec de origen: `docs/superpowers/specs/2026-12-25-project-hours-debt-812-design.md` (§2.3 y §2.7).

En las rutas, `N` es `src/Modules/Notifications/Modules.Notifications` y `NI` es
`tests/Modules/Notifications/Modules.Notifications.IntegrationTests` (`N.Application/X.cs` es
`src/Modules/Notifications/Modules.Notifications.Application/X.cs`).

## 1. Qué y por qué

Pedido, literal de la tarjeta:

> 815 - [backend] Deuda: avisos de proyecto a un líder sin permiso o con el módulo apagado.
>
> Viene de: sesión de chat (2026-12-25). Se vio leyendo el código al cerrar https://trello.com/c/nf3MT5jN; los dos casos ya existían antes de esa rama y ninguno se reprodujo.
>
> Pendientes:
>
> - El aviso «Pasar a precio» (`ProjectQuotationScopeSubmitted`) y el de respuesta del cliente (`ProjectQuotationClientResponded`) le llegan al líder de la cotización sin comprobar que su membresía siga activa ni que pueda leer la cotización — `src/Modules/Notifications/Modules.Notifications.Infrastructure/InApp/ProjectsInAppConsumer.cs` (`BuildAsync` y `BuildClientResponded`). Código a imitar: `BuildHoursThresholdAsync` con `IProjectHoursNoticeRecipients`. No se hizo porque la 812 sólo trataba el aviso de horas.
> - Los avisos de horas y de cobros preguntan el permiso con `AnyGrantsAsync`, que lee los roles sin mirar si el módulo Proyectos está encendido: con el módulo apagado, un evento pendiente todavía avisa — `src/Bootstrapper/ProjectHoursNoticeRecipients.cs` y `ProjectBillingNoticeRecipients.cs`, por `ActiveMembersWithPermission`. `IRolePermissionChecker.EffectivePermissionsAsync` sí aplica la máscara de módulos. No se hizo porque `ActiveMembersWithPermission` es compartido y hay que revisar a quién más afecta.
>
> Criterios de aceptación:
>
> - Un líder sin membresía activa, o sin el permiso con el que se lee una cotización de proyecto, no recibe ninguno de los dos avisos; uno que sí lo tiene, los recibe como hoy. Si el permiso no se puede leer, el mensaje se reintenta.
> - Con el módulo Proyectos apagado, un evento pendiente de horas o de cobros no crea entradas; el mensaje queda procesado.
> - Los demás usos de `ActiveMembersWithPermission` conservan su comportamiento, o el spec dice por qué cambian.
>
> Decisiones pendientes del owner: ninguna.

Prototipo: ninguno
Necesidad: ninguna
Evidencia: ninguna

Criterios, numerados para citarlos:

- (CA-1) Líder sin membresía activa o sin el permiso de lectura: ninguno de los dos avisos. Con él: como hoy. Si no se puede leer: se reintenta.
- (CA-2) Con Proyectos apagado, un evento pendiente de horas o de cobros no crea entradas y queda procesado.
- (CA-3) Los demás usos de `ActiveMembersWithPermission` no cambian.

La tarjeta no trae `Términos` ni `Escenarios`. Atajos aprobados por el owner: ninguno.

## 2. Diseño

Términos del glosario, sin nuevos: **Líder** (`Lead`), **Cobro** (`ProjectCharge`) y **Responsable del proyecto** (`ResponsibleMemberId`).

### 2.1 Lo verificado en el código

- **`EffectivePermissionsAsync` no arregla CA-2: la tarjeta se equivoca ahí.** Los cuatro permisos `projects.*` son de núcleo
  (`RequiredModules: []` en `ProjectsRegistration.AddProjectsModulePermissions`), y `ModuleEntitlementMask.Allows` deja pasar un permiso sin módulos
  requeridos. Con Proyectos apagado, `projects.read` y `projects.billing.manage` siguen saliendo como efectivos. Es a propósito: así el 403 lleva
  `tenancy.module_not_enabled`. El módulo lo revisa aparte cada handler, con `TenantModuleGuard`.
- **Leer una cotización de proyecto** pide `projects.read` en la ruta (`QuotationsPermissions.ProjectRead`) y otra vez en el handler, más el módulo
  encendido (`ProjectQuotationAccess.EnsureReaderAsync`). No hay filtro por persona. El literal es el mismo de `ProjectsPermissions.Read`: lo amarra
  `ProjectsPermissionsParityTests`.
- **Un líder puede no tenerlo.** Ser elegible pide `projects.work` o `projects.manage`, y al editar no se revalida a quien ya estaba.
- **`ITenantWorkGuard.IsModuleEnabledAsync`** (BuildingBlocks, implementado en Tenancy) ya responde «¿está el módulo efectivo?». Lee `ITenantModules`,
  lanza si la base falla y no bloquea a un tenant sin fila (el del stub), igual que `TenantModuleGuard`.
- **No hay caché que estorbe.** `TenantModules` y `TenantRoleCatalog` recuerdan sólo dentro de su scope, y el consumidor abre uno por mensaje.
- **Una lista vacía** de `BuildAsync` deja el mensaje procesado sin entrada. **Una excepción** lo deja vivo y se reintenta al vencer su plazo.
- **`ActiveMembersWithPermission`** lo usan `PushRecipientGate`, `WmsMemberDirectory`, `ProjectsMemberDirectory` y los dos adaptadores de avisos.
- **Ninguna empresa nace con `projects`** (`TenantModuleKeys.DefaultForNewTenants`). Las pruebas de la campana de Proyectos nunca lo prenden: con el
  cambio, las que esperan un aviso quedan en rojo y las que esperan ninguno pasarían sin probar nada.

### 2.2 El módulo apagado (CA-2, CA-3)

**Bootstrapper**, en `ProjectNoticeRecipients` (antes `ProjectHoursNoticeRecipients`) y `ProjectBillingNoticeRecipients` (adaptadores). Cada uno recibe además `ITenantWorkGuard` y
pregunta primero `IsModuleEnabledAsync(tenantId, TenantModuleKeys.Projects.Value, …)`. Apagado: `false` o `[]`. Encendido: lo de hoy. Sin `catch`.

```csharp
internal sealed class ProjectNoticeRecipients(
    TenancyDbContext tenancy, IRolePermissionChecker permissions, ITenantWorkGuard workGuard) : IProjectNoticeRecipients
```

`ActiveMembersWithPermission` no se toca: por eso sus otros tres usos quedan igual. Los puertos conservan la firma; el de horas pasa a `IProjectNoticeRecipients` (§2.4).

### 2.3 Los avisos al líder (CA-1)

**Infrastructure de Notifications**, `ProjectsInAppConsumer`. La pregunta que hoy está dentro de `BuildHoursThresholdAsync` (scope propio más
`CanReceiveAsync`) sale a un método privado, y la usan los tres avisos dirigidos a una persona:

```csharp
private async Task<bool> CanReceiveAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken)
```

- **«Pasar a precio»:** si el líder es quien pasó, `[]` como hoy, sin preguntar. Después pregunta por el líder; si no puede, `[]`.
- **Respuesta del cliente:** `BuildClientResponded` pasa a `BuildClientRespondedAsync` y pregunta antes de armar la entrada.
- Si puede, la entrada es la de hoy: mismo tipo, recurso, `data` y `dedupeKey`.

No se busca reemplazo ni se guarda el aviso para después: si el líder recupera el permiso o se prende el módulo, le llega el siguiente. Las entradas
ya creadas se quedan. Con el módulo apagado tampoco salen los avisos al líder: no podría abrir la cotización.

**La rama 796** (`feat/project-quotation-followup-796`) va a usar el mismo puerto en dos avisos nuevos al líder. La firma no cambia, pero el nombre
sí (§2.4): si usa el anterior no compila hasta cambiarlo, y la sesión que coordina le avisa. Hereda la guarda del módulo. El choque de merge queda en
las ramas de `BuildAsync` y en el `<summary>` del puerto. **Quien entre segundo** hace que sus avisos llamen a `CanReceiveAsync` y que sus pruebas
registren la empresa con Proyectos encendido (paso 1).

### 2.4 Decisiones tomadas

Decisión tomada: el módulo se pregunta con `ITenantWorkGuard` en los dos adaptadores; alternativa: `EffectivePermissionsAsync`, que propone la tarjeta y no apaga los permisos `projects.*`; se deshace con: quitar la guarda de los dos adaptadores.

Decisión tomada: el puerto se renombra a `IProjectNoticeRecipients`, porque ya responde también por el líder; alternativa: conservar el nombre, que dice sólo horas; se deshace con: devolver el nombre.

Decisión tomada: con Proyectos apagado tampoco salen los dos avisos al líder, aunque el criterio sólo nombra horas y cobros; alternativa: que el puerto distinga quién pregunta; se deshace con: pasar la guarda al llamador.

Decisión tomada: el aviso del cronómetro (`ProjectTimerRunningLong`) sigue igual, también con el módulo apagado, porque la tarjeta no lo nombra; alternativa: una guarda para todo el consumidor; se deshace con: preguntar el módulo al empezar `BuildAsync`.

### 2.5 Descartadas

- **El camino corto:** cambiar `AnyGrantsAsync` por `EffectivePermissionsAsync`. Compila, parece correcto y no cambia nada.
- Poner `RequiredModules: [Projects]` en los permisos: cambia el código del 403 en todo Proyectos, que es contrato.
- Poner la guarda en `ActiveMembersWithPermission`: es compartido, y Mensajería y WMS dependen de otros módulos.
- Repetir `modules is null || modules.IsEnabled(…)` con `ITenantModules`: esa regla ya vive en `TenantWorkGuard`.
- Preguntar en Quotations antes de publicar: el permiso se revisa al entregar, y el evento es un hecho aunque nadie lo lea.

### 2.6 Lo que no cambia

Rutas, permisos, JSON, códigos de error, eventos, claves de la campana y registros de DI. Sin migración, sin configuración, sin referencias nuevas
entre módulos y sin tocar `tests/ArchitectureTests`.

### 2.7 Ampliación de la revisión

Sin cambio de comportamiento.

1. El puerto y su adaptador pasan a `IProjectNoticeRecipients` y `ProjectNoticeRecipients` (§2.4). `CanReceiveAsync` no cambia.
2. El comentario del registro y el `<summary>` del adaptador nombran también al líder y el módulo encendido.
3. El `<summary>` de `CanReceiveAsync` nombra la excepción: el aviso del cronómetro no pregunta.
4. `.claude/rules/projects.md` nombra esa excepción y sus pruebas, y en la regla de la 790 añade el módulo encendido.
5. `README.md`: el job del cronómetro sí consulta el módulo; un evento que ya estaba en el outbox sí crea el aviso.

## 3. Código a imitar

| Pieza | Archivo que ya lo hace |
| --- | --- |
| Módulo y membresía antes de avisar, en un adaptador | `src/Bootstrapper/PushRecipientGate.cs` |
| Usar `ITenantWorkGuard` fuera de un barrido | `src/Modules/Support/Modules.Support.Application/SupportWorkGuard.cs` |
| Preguntar por una persona en un scope por mensaje | `N.Infrastructure/InApp/ProjectsInAppConsumer.cs`, `BuildHoursThresholdAsync` |
| Pruebas de quién no recibe y del reintento | `NI/InAppProjectHoursTests.cs` |
| Prender un módulo que no nace encendido | `NI/PushDeliveryTests.cs`, el `INSERT` de `wms` |
| Apagarlo | `tests/Shared/TenantModuleTestSupport.cs`, `TurnModuleOffAsync` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`, «Reglas duras»: TDD con RED y GREEN literales; no inventar; ante discrepancia gana el código (§2.1).
- `CLAUDE.md`, «Gotchas generales»: `.cs` con la herramienta de edición; rutas absolutas del worktree.
- `CLAUDE.md`, «Verificación»: la excepción temporal de Proyectos no incluye la 815. Integración filtrada en el TDD y gate de siempre al cerrar.
- `.claude/rules/projects.md`: destinatarios por permiso, en un scope propio, sin `catch`; sus pruebas no usan un doble del puerto.
- `.claude/rules/tenancy-y-servicios.md`: un permiso de núcleo no se pasa a `RequiredModules`.
- `.claude/rules/pruebas-y-entorno-local.md`: integración sólo para lo que toca la base; aquí la regla sale de Tenancy y de los roles reales.
- `.claude/rules/sql-entre-modulos.md` y `build-y-despliegue.md` no aplican: ni SQL entre módulos ni migración.

## 5. Archivos

**Modificar en `src`**

- `src/Bootstrapper/ProjectNoticeRecipients.cs` (antes `ProjectHoursNoticeRecipients.cs`) y `src/Bootstrapper/ProjectBillingNoticeRecipients.cs`: la
  guarda del módulo.
- `src/Bootstrapper/Registration/NotificationsRegistration.cs`: el nombre nuevo y su comentario (§2.7).
- `N.Infrastructure/InApp/ProjectsInAppConsumer.cs`: `CanReceiveAsync`, los dos avisos al líder y su comentario.
- `N.Application/InApp/IProjectNoticeRecipients.cs` (antes `IProjectHoursNoticeRecipients.cs`): el nombre y sus comentarios.
  `IProjectBillingNoticeRecipients.cs`: sólo comentarios (módulo encendido).

**Crear en pruebas**

- `NI/InAppProjectsModuleOffTests.cs`: el módulo apagado.
- `NI/InAppProjectQuotationLeadTests.cs`: el líder. Va aparte de `InAppProjectsTests.cs` para no chocar con la 796.

**Modificar en pruebas**

- `NI/InAppTestSupport.cs`: `RegisterProjectsOwnerAsync`, y `AssertRetriedUntilThePortRecoversAsync` lo usa sin cambiar su firma.
- `NI/InAppProjectHoursTests.cs`, `InAppProjectMilestoneDueTests.cs`, `InAppProjectCutReadyTests.cs` e `InAppProjectsTests.cs`: Proyectos encendido.

**Documentos**

- `README.md`: los dos «Aviso al líder», «La campana» (consumo de horas) y los avisos del hito y del corte.
- `.claude/rules/projects.md`: la regla del paso 4.

`docs/estado.md` y `docs/glosario.md` no se tocan.

## 6. Pasos

Un solo bloque. Cada paso deja su commit, con RED y GREEN literales. Mientras iteras:
`dotnet test <proyecto> --filter "FullyQualifiedName~<Prueba>" -e DOCKER_HOST=npipe://./pipe/kiri`.

1. **Las pruebas de hoy, con el módulo encendido.** Sin comportamiento nuevo: quedan verdes antes y después. Commit `test:`.
   `RegisterProjectsOwnerAsync(factory, connectionString)` llama a `RegisterOwnerAsync`, inserta la fila `projects` en `tenancy.tenant_modules` y
   devuelve lo mismo. Lo usan, en **todas** las empresas que registran:
   - `InAppProjectHoursTests`: `TheResponsibleGetsOneEntryPerNotice` y `AResponsibleWhoCannotReadProjectsGetsNothing`.
   - `InAppProjectMilestoneDueTests`: las siete que registran una empresa.
   - `InAppProjectCutReadyTests`: `EveryActiveMemberWhoManagesBillingGetsOneEntryAndNobodyElse`.
   - `InAppProjectsTests`: `ScopeSubmittedCreatesOneEntryForTheLead`, `ARepublishedMessageDoesNotDuplicateTheEntry`,
     `TheLeadWhoSubmitsHimselfGetsNoEntry`, `ASecondSubmissionAfterAReturnNotifiesAgain` y `AClientResponseCreatesOneEntryForTheLead`. Las tres del
     cronómetro no cambian.
   - `AssertRetriedUntilThePortRecoversAsync`, para las dos pruebas de reintento.

2. **El módulo apagado (CA-2).** `InAppProjectsModuleOffTests.WithProjectsOffAPendingEventLeavesNoEntry`: dos empresas con su dueño `admin`. En cada
   una quedan pendientes un evento de horas (el dueño es el responsable), uno de hito y uno de corte. En la primera se apaga Proyectos con
   `TurnModuleOffAsync` antes de drenar.
   - La primera: cero entradas, cero avisos en vivo y los tres mensajes procesados.
   - La segunda: tres entradas de su dueño, `ProjectHoursAtRisk`, `ProjectMilestoneDue` y `ProjectCutReady`. Es el control.

   RED: la primera también tiene tres entradas. Cambio: los dos adaptadores. Commit `fix:`.

3. **El líder (CA-1).** `InAppProjectQuotationLeadTests`, con el adaptador real. Cada prueba cubre los dos eventos.
   - `ALeadWhoCannotReadTheQuotationGetsNothing`: un mensaje por líder: activo con un rol propio que sólo da `projects.work`; suspendido y retirado con
     un rol que da `projects.read`; un id que no existe; y el dueño de otra empresa. Ninguna entrada ni aviso en vivo en las dos empresas, tampoco
     para el dueño, y todos los mensajes procesados. RED: aparecen entradas.
   - `ALeadWhoseOwnRoleReadsProjectsGetsTheNotice`: activo con un rol propio que sólo da `projects.read`; una entrada suya por evento. Es de
     caracterización: su RED se ve pidiendo un momento `projects.manage` en el adaptador.
   - `IfThePermissionCannotBeReadTheNoticeIsRetried`, teoría con los dos eventos y
     `AssertRetriedUntilThePortRecoversAsync<IProjectNoticeRecipients>`. RED: la entrada sale en el primer intento, porque nadie pregunta.
   - Agrega los dos eventos del líder a `WithProjectsOffAPendingEventLeavesNoEntry`: la primera empresa sigue en cero y la segunda pasa a cinco.

   Cambio: `CanReceiveAsync` y los dos avisos en el consumidor, y los comentarios de los puertos. Commit `fix:`.

4. **Los documentos.** Sin prueba. Commit `docs:`.
   - README, lo de §5: quién recibe cada aviso y que con Proyectos apagado el mensaje queda procesado sin aviso.
   - `projects.md`: todo aviso dirigido a una persona pasa por `CanReceiveAsync`; el módulo se pregunta aparte con `ITenantWorkGuard`, porque
     `EffectivePermissionsAsync` no apaga los permisos `projects.*`; y una prueba de la campana de Proyectos usa `RegisterProjectsOwnerAsync`, o una
     que espera «ningún aviso» pasa sin probar nada.

Al cerrar: las seis clases `InAppProject*` completas, `Modules.Notifications.UnitTests`, `Bootstrapper.UnitTests` y `ArchitectureTests`. Para CA-3,
`git diff develop...HEAD -- src/Bootstrapper/ActiveMembersWithPermission.cs` sale vacío. El gate lo corre la sesión que cierra la rama.

| Criterio | Pasos |
| --- | --- |
| CA-1 | 1, 3 |
| CA-2 | 1, 2 |
| CA-3 | 2 y el cierre |

## 7. Atajos prohibidos

- Dar CA-2 por hecho con `EffectivePermissionsAsync`, o cambiar `RequiredModules` para que funcione.
- Cambiar `ActiveMembersWithPermission`, o cambiar la firma de los dos puertos (el renombre es el de §2.4 y ningún otro).
- Un `catch` alrededor del puerto, o devolver `false` si la lectura falla: pierde el aviso sin rastro.
- Preguntar en el scope del lote, comparar nombres de rol o leer Tenancy desde Notifications.
- Copiar en cada aviso el bloque del scope en vez de usar `CanReceiveAsync`.
- Dejar pruebas de «no recibe nada» con Proyectos apagado, o prender el módulo en `RegisterOwnerAsync` para todas las pruebas de Notifications.
- Probar los destinatarios con un doble del puerto.
- Cambiar de paso el aviso del cronómetro (§2.4).

## 8. Lo que queda al criterio del implementador

- Los nombres de los roles sembrados, de los ayudantes privados de prueba y cómo se arman los cuerpos de los eventos.
- Si `RegisterProjectsOwnerAsync` escribe la fila con `HrBirthdayTestSupport.ExecuteAsync` o con su propio comando.
- La redacción de los comentarios, el README y la regla, mientras digan lo de §2.

Risk: bajo. No hay migración ni cambia el contrato. Un líder sin `projects.read` o sin membresía activa, y toda empresa con Proyectos apagado, dejan de recibir avisos que hoy reciben.
