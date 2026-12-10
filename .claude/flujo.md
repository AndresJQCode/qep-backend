# Perfil del proyecto para `qcode-dev-ai`

Lo leen las skills del plugin `qcode-dev-ai`. Las reglas del repo siguen en `CLAUDE.md` y `.claude/rules/`, y mandan
sobre este perfil si se contradicen.

## Tablero

| Clave                                                            | Valor                                                                                                                                             |
| ---------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------- |
| Tablero de Trello                                                | `https://trello.com/b/hhjA716M/lulo-crm`                                                                                                          |
| Prefijo de este repo                                             | `[backend]` (etiqueta morada)                                                                                                                     |
| Prefijos de los otros repos                                      | `[frontend]` (etiqueta azul) → `qep-frontend`; `[android]` (etiqueta verde) → `qep-android`; `[storefront]` (etiqueta naranja) → `qep-storefront` |
| Columna para tomar                                               | `Por hacer`                                                                                                                                       |
| Columna en curso                                                 | `En progreso`                                                                                                                                     |
| Columna de revisión                                              | `Code Review`                                                                                                                                     |
| Columna de decisiones del owner                                  | `Bloqueadas`                                                                                                                                      |
| Owner que aprueba                                                | Andrés Jaramillo                                                                                                                                  |
| Horas sin comentarios para que una tarjeta en curso sea huérfana | `4`                                                                                                                                               |

## Git

| Clave                                                                                                 | Valor                                                                                                          |
| ----------------------------------------------------------------------------------------------------- | -------------------------------------------------------------------------------------------------------------- |
| Rama de integración (aquí mergea el agente)                                                           | `develop`                                                                                                      |
| Rama protegida (nunca la toca el agente)                                                              | `main`                                                                                                         |
| Carpeta de worktrees                                                                                  | `../qep-backend-worktrees/<nombre>`                                                                            |
| Trailers de commit                                                                                    | `Session: <título de la sesión>` y `Co-Authored-By: Claude <modelo> <noreply@anthropic.com>` (ver `CLAUDE.md`) |
| Push                                                                                                  | `no`                                                                                                           |
| Subir ramas de trabajo (varios PC: el agente empuja su rama, nunca la de integración ni la protegida) | `no`                                                                                                           |

## Pruebas y gate

| Clave                                                                       | Valor                                                                                                                  |
| --------------------------------------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------- |
| Build                                                                       | `dotnet build src/Api/Api.csproj` (falla si `Api.exe` está corriendo)                                                  |
| Pruebas filtradas (TDD del implementador)                                   | `dotnet test <proyecto> --filter "FullyQualifiedName~<Prueba>"`                                                        |
| Gate antes del merge (lo corre la sesión, nunca el implementador)           | `.\scripts\test-feature.ps1`, con `dotnet restore` antes en un worktree nuevo                                          |
| Corridas que no pueden ir en paralelo                                       | integración con Testcontainers (salvo que el owner lo autorice); las unitarias del gate sí corren en paralelo entre sí |
| Avisos del gate que exigen al owner                                         | `Requiere autorización del owner`                                                                                      |
| Corridas que exigen turno (`scripts/turno.ps1`)                             | el gate (`.\scripts\test-feature.ps1`) y la suite completa (`.\scripts\run-all-tests.ps1`)                             |
| Simulacro del gate (lo corre el implementador al terminar; vacío si no hay) | `.\scripts\test-feature.ps1 -DryRun`                                                                                   |

## Tablero de pruebas

La suite completa se corre con `scripts/tablero-pruebas.ps1` del plugin, que refleja su avance en la descripción de una
tarjeta. Esa tarjeta no es trabajo: vive en la lista «Pruebas» y nadie la toma. Sin tarjeta, el script corre el comando igual.

**Dónde corre** (decisión del owner, 2026-12-01; sin horario desde el 2026-12-05): la suite completa corre en el **Mac
del owner, sobre `develop`**, **a mano** cuando el owner la pide, y siempre antes de llevar `develop` a `main`; no va atada
a la noche. **No se lanza en el PC de desarrollo en horas de trabajo.** El resultado se refleja en la tarjeta de estado, en
su lista, comparado con la corrida anterior. El Mac necesita PowerShell 7 (`pwsh`), el SDK de .NET que fija
`global.json`, un motor de contenedores con al menos 12 GB de RAM y el
plugin `qcode-dev-ai` (`turno.ps1`). Por defecto los dos scripts usan Kiri en Windows y Docker Desktop en el Mac;
`-Engine` explícito manda, y si el motor no responde en 20 s fallan con su aviso (decisión del owner, 2026-12-08).
`run-all-tests.ps1` ya no depende de CIM (`Get-LiveProcesses` usa `Get-Process` fuera de Windows) y compara rutas con
`/` o `\`; **falta la primera corrida real en el Mac** para darlo por verificado, igual que `turno.ps1` en macOS.

| Clave                                                              | Valor                           |
| ------------------------------------------------------------------ | ------------------------------- |
| Tarjeta de estado de las pruebas (vacío si no hay)                 | `https://trello.com/c/Z2ITgmYe` |
| Suite completa (el comando que la tarjeta refleja)                 | `.\scripts\run-all-tests.ps1`   |
| Archivo de avance de la suite (vacío si el comando no escribe uno) | `TestResults\report.md`         |

## Topes en paralelo

| Clave                                                                     | Valor                                                                                                       |
| ------------------------------------------------------------------------- | ----------------------------------------------------------------------------------------------------------- |
| Máximo de ramas esperando el gate antes de dejar de tomar tarjetas nuevas | `0` (sin tope; decisión del owner, 2026-12-04: «quitar límite de ramas». `topes.ps1 -Max 0` nunca da lleno) |
| Máximo de implementadores a la vez                                        | `6` (decisión del owner, 2026-12-07: «ampliar el tope a 6»; antes `2`)                                      |

## Despachador

| Clave                                         | Valor                                                                                     |
| --------------------------------------------- | ----------------------------------------------------------------------------------------- |
| Tarea programada (id en la app de escritorio) | `despachar-qep-backend-2`                                                                 |
| Frecuencia de la ronda (cron, hora local)     | `*/10 * * * *` (cada 10 min, todo el día, todos los días; decisión del owner, 2026-11-29) |

## Modelos

| Clave                                                             | Valor    |
| ----------------------------------------------------------------- | -------- |
| Modelo de la sesión de la ronda (se elige en la tarea, en la app) | `sonnet` |
| Modelo del spec                                                   | `opus`   |
| Modelo para implementar una tarjeta simple                        | `sonnet` |
| Modelo para implementar una tarjeta normal                        | `sonnet` |
| Modelo para implementar una tarjeta compleja                      | `sonnet` |
| Modelo de la revisión antes del merge                             | `opus`   |

El código lo implementa siempre Sonnet 5.5, sea cual sea la clase de la tarjeta (decisión del owner, 2026-12-05:
«implementación de código es con sonnet 5.5»). La clase sigue anotándose en la tarjeta.

## Estado

| Clave                          | Valor                                                                                |
| ------------------------------ | ------------------------------------------------------------------------------------ |
| Archivo de estado (qué existe) | `docs/estado.md`, sólo en `develop`                                                  |
| Registro de cambios            | `docs/estado/registro-<AAAA-MM>.md`, la entrada nueva arriba, dos líneas como máximo |
| Specs y planes                 | `docs/superpowers/specs/` y `docs/superpowers/plans/`                                |

## Revisión

| Clave                                        | Valor                                                                                                           |
| -------------------------------------------- | --------------------------------------------------------------------------------------------------------------- |
| Revisión por rama                            | `/code-review` nivel `medium`                                                                                   |
| Puntos sensibles (añaden `/security-review`) | auth, permisos, secretos, aislamiento de tenant (403, nunca 404), datos guardados y migraciones, contratos HTTP |

## Idioma y entorno

| Clave                                        | Valor                     |
| -------------------------------------------- | ------------------------- |
| Idioma con el owner y en textos del producto | español colombiano, tuteo |
| Idioma de commits y código                   | inglés                    |
| Shell de los comandos que se le dan al owner | PowerShell                |
| Stack (para `entorno-agentes`)               | `dotnet`                  |
