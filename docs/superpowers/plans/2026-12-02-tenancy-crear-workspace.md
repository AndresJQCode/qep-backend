# Crear un workspace desde una sesión activa — plan (backend)

Spec: [2026-12-02-tenancy-crear-workspace-design.md](../specs/2026-12-02-tenancy-crear-workspace-design.md). Tarjeta:
<https://trello.com/c/ilM5iNZr>. Un commit por tarea; RED (build o prueba) antes de cada GREEN.

## Bloque 1: crear el workspace

1. **Columna.** `Tenant.AllowMemberWorkspaceCreation`, mapeo con `HasDefaultValue(false)` y migración `AddMemberWorkspaceCreation`.
   Unitarias: nace en `false`, mapeo.
2. **`/auth/me`.** `TenantRegionalSettings.AllowMemberWorkspaceCreation` y `ActiveTenantResponse.canCreateWorkspaces`.
3. **Alta.** Puerto `ITenantWorkspaceCreation` (interruptor y creaciones recientes), `RegisterMemberWorkspaceAsync` con candado,
   relectura, idempotencia, cupo, auditoría, `BumpAsync` y aprovisionamiento que no sube fallos. El log del fallo sale por un
   puerto (`INewTenantProvisioningLog`): Application no referencia logging y sumarlo movería los lock files de medio repo.
4. **Comando y endpoint.** `CreateMemberWorkspaceCommand`, validador, `POST …/workspaces` y la integración de § 10.

## Bloque 2: el interruptor en la consola (aprobado por el owner el 2026-12-02)

5. **Dominio e historial.** `TenantChangeKind.WorkspaceCreation`, reglas del cambio y migración `AddWorkspaceCreationChangeKind`,
   que sólo amplía el `CHECK` (el `kind` es `workspaces`, que cabe en la columna de 16).
6. **Comando, detalle y endpoint** `…/workspace-creation/changes`, con la integración de la consola y la de la carrera con `/settings`.

## Bloque 3: cierre

7. README (contrato y «Consola de operador»), regla del módulo, unitarias de los módulos tocados, `Bootstrapper.UnitTests`,
   `ArchitectureTests` y mis clases de integración completas, una vez.

**No hace:** el gate, aplicar migraciones a una base existente, `docs/estado*`, Trello, push ni merge.
