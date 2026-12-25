# `qep-backend` — reglas del repositorio

Monolito modular .NET 10. Este archivo es **prescriptivo**: reglas, precedentes y gotchas
que **no** se deducen leyendo el código. Lo descriptivo —qué existe, cómo se corre, los
contratos HTTP y la arquitectura— vive en [`README.md`](README.md) y no se duplica acá.

Es autosuficiente para el trabajo diario: no depende del `CLAUDE.md` de la carpeta
contenedora, que es local, no está versionado y puede no existir en un clon nuevo.

## Topología

`qep-backend` y `qep-frontend` son **repositorios git independientes**, cada uno con su
remoto. Desde el 2026-12-04 el owner es el único developer de todos los repos de QEP: lo que
los separa es el repo, no la persona. La carpeta que los contiene **no es un repositorio**.
Nunca se commitea desde ahí.

**Que el checkout hermano exista no alcanza: hay que verificar en qué rama está.** El
2026-08-11 se leyó `qep-frontend` estando ese repo en `feature/catalog`, nueve commits detrás
de `develop`, y se reportó como faltante contenido que sí existe. El árbol de trabajo del otro
repo es un **estado**, no la autoridad. Antes de concluir que algo falta ahí:
`git -C ../qep-frontend branch --show-current`, y si el dato no aparece,
`git -C ../qep-frontend log -S "<término>" --all` más `git branch -a --contains <sha>`.

## Cada agente trabaja en su repo

Decisión del owner, 2026-11-26. Los agentes de este repo **no hacen tareas de `qep-frontend`** (ni de otro repo): no
escriben archivos, specs ni planes allá, no crean ramas ni worktrees, no commitean y no lanzan subagentes para hacerlo.
**Leer** el otro repo para verificar un contrato sí se puede.

Cuando un trabajo cruza repos, terminas la parte del backend y **creas la tarjeta `[frontend]`** en «Por hacer» con la
skill `qcode-dev-ai:entregar-al-otro-repo` (decisión del owner, 2026-11-28; reemplaza el «prompt al owner»). La tarjeta se
entiende sola: qué se pide y por qué, el contrato verificado en el código, el spec, la rama o el merge y
`Estado: rama | develop | desplegado`, y las decisiones pendientes.

## Flujo de trabajo: plugin `qcode-dev-ai`

Decisión del owner, 2026-11-28. El flujo con agentes vive en el plugin de Claude Code `qcode-dev-ai`
(<https://github.com/AndresJQCode/qcode-dev-ai>, privado), que sirve para cualquier proyecto. Este repo declara sus valores
en [`.claude/flujo.md`](.claude/flujo.md) y lo anuncia en `.claude/settings.json`; cada persona lo instala una vez:
`claude plugin install qcode-dev-ai@qcode-dev-ai`.

- **Tablero:** Trello **Lulo CRM** (<https://trello.com/b/hhjA716M/lulo-crm>), tarjetas `[backend]`. Tomar, bloquear,
  devolver y cerrar se hace con la skill `qcode-dev-ai:tarjeta`. Las decisiones del owner viven en la tarjeta
  (`APROBADO`, `CAMBIAR:`, `RECHAZADO`); un spec pide aprobación sólo si cambia un contrato o la arquitectura.
- **Cerrar una rama:** skill `qcode-dev-ai:cerrar-rama`, con las excepciones de la regla «Una rama terminada se cierra
  sola» de abajo.
- **Implementar:** el agente `qcode-dev-ai:implementador`, con el encargo, el spec y los trailers de commit.
- **Proceso:** superpowers (specs y planes en `docs/superpowers/`). No se usa ODD ni `odd/tasks/`, ni copia en Engram,
  aunque un `CLAUDE.md` global lo pida. Se conserva la línea `Risk:` al cerrar un cambio y la copia literal del pedido
  en el spec.
- **Dónde va cada dato:** Trello dice qué se está haciendo; `docs/estado.md` dice qué existe; las lecciones van a
  `.claude/rules/` o a este archivo. La memoria local del agente es sólo para lo efímero: no viaja a otro PC.
- **Prohibido usar la API de Claude** para desarrollar: sólo la suscripción del equipo (`/login`).

## Reglas duras

- **Nunca imprimir el valor de un secreto.** `dotnet user-secrets list` y equivalentes se
  corren enmascarados o contando (`| Select-String -Pattern "Clave" | Measure-Object`). Para
  verificar que un secreto existe alcanza con eso. `user-secrets` los mantiene fuera del repo
  —su único trabajo— pero **no están cifrados**: lo que se lea queda en el historial de la
  sesión, en un log o en una captura. Lo que se filtre se rota. Precedente: el 2026-08-09 se
  imprimió la API key de Infobip completa al verificar si estaba configurada. Qué secretos usa
  el repo y cómo se cargan: [README § Secretos de usuario](README.md#secretos-de-usuario).
- **`kubectl get secret` imprime los valores. `describe` no.** El campo `.data` es base64 —
  codificación, no cifrado— así que `-o yaml`, `-o json` y cualquier `-o custom-columns` que
  incluya `.data` filtran el secreto completo. Para ver **qué claves** tiene un Secret, sin sus
  valores:

  ```powershell
  kubectl -n <ns> describe secret <nombre>            # nombres y tamaño en bytes
  kubectl -n <ns> get secret <nombre> -o jsonpath='{range $k,$v := .data}{$k}{"\n"}{end}'
  ```

  Precedente: el 2026-08-11 se volcaron las cuatro credenciales de `qep-backend-secret`
  —contraseña de base, API key de Infobip y el par de R2— al verificar un despliegue con
  `-o custom-columns=KEYS:.data`. Las cuatro se rotaron. Es la **segunda** vez que pasa en este
  proyecto: la primera fue la API key de Infobip el 2026-08-09.

- **`.mcp.json` se versiona: la clave va por `${VAR}`, nunca literal.** No está en `.gitignore`,
  así que un valor escrito ahí se commitea. Claude Code expande variables de entorno en `url`,
  `headers`, `command`, `args` y `env`, así que el archivo puede viajar en el repo sin secreto
  adentro y cada quien pone el suyo en su entorno. La única que usa hoy es
  `QCODE_PDF_API_KEY` — de dónde sale y dónde se configura, en
  [README § `QCODE_PDF_API_KEY`](README.md#qcode_pdf_api_key--el-mcp-de-qcode-pdf). **No es** la
  clave con la que el backend renderiza cotizaciones (`Quotations:Pdf:ApiKey`): `qcode-pdf`
  resuelve el `clientId` por el hash de la clave, así que compartirla mezclaría las pruebas de
  un desarrollador con el tráfico real en sus logs, y rotarla obligaría a tocar producción.

- **IMPORTANTE: el `Up` de una migración nunca borra datos** (decisión del owner, 2026-12-02: «no se puede eliminar
  datos en migraciones»; acotada al `Up` el 2026-12-03: «admite en down los drop y delete lo que no quiero es que en un
  deploy me borre datos o información de registros de la tabla eso debe ser revisado por mi»). Lo que corre en un
  despliegue es el `Up`. Si parece necesario borrar ahí, **no se escribe: se alerta al owner** con la tabla y lo que se
  perdería, y se espera su respuesta. Cuenta como borrar `DELETE`, `TRUNCATE`, quitar una tabla o columna, acortar o
  convertir una columna con pérdida y un `UPDATE` que pise un valor guardado. También frena los `DROP` de «Migraciones
  de contrato pendientes» de `docs/estado.md`, que van en un `Up`. **El `Down` sí puede** traer `DROP` y `DELETE`: sólo
  corre en un rollback manual, nunca en un despliegue. **Antes de cada merge con migraciones y de cada despliegue** se
  revisan todos los `Up` nuevos y se le informa el resultado al owner, aunque ninguno borre.
- **TDD obligatorio.** RED antes que GREEN, con evidencia literal de ambos.
- **No inventar.** Campos, estados, rutas, permisos, roles y códigos de error deben existir en
  el código. Lo que falte se registra explícitamente como decisión pendiente, no se asume.
- **La autoridad es el código.** Ante discrepancia entre el código y un documento, gana el
  código y el documento se corrige.
- **Commits:** conventional commits. **Cada commit hecho por un agente declara la sesión**
  (decisión del owner, 2026-11-26, modificada el 2026-12-19: se quitó la línea `Co-Authored-By:`;
  en este repo manda sobre la regla global «sin atribución de IA»). El mensaje termina con esta
  línea, tras una línea en blanco:

  ```
  Session: <nombre de la sesión>
  ```

  El nombre de la sesión es el título que el owner ve en su pestaña. Se lee **justo antes de cada
  commit**, porque puede cambiar; el título puesto a mano gana sobre el automático. En Bash:

  ```bash
  t=$(cat "$HOME"/.claude/projects/*/"$CLAUDE_CODE_SESSION_ID".jsonl)
  { grep '^{"type":"custom-title"' <<<"$t" | tail -1; grep '^{"type":"ai-title"' <<<"$t" | tail -1; } |
    head -1 | sed -E 's/.*"(customTitle|aiTitle)":"(([^"\\]|\\.)*)".*/\2/'
  ```

  Si no devuelve nada, se usa el nombre de la primera línea de `ListAgents` («This session is …»).
  Un subagente no lo deduce: quien lo lanza le pasa la línea `Session:` en el encargo. El autor de
  Git no se cambia. Los commits ya hechos no se reescriben.
- **Antes de commitear se comprueba la rama, y si es la por defecto (`main`) se crea una
  primero.** La comprobación es `git branch --show-current` **en ese momento**, no lo que se
  haya leído al abrir la sesión: el 2026-09-05 el snapshot del arranque decía `main` mientras
  el repo estaba en `develop`, y se le informó al developer la rama equivocada. La rama es un
  **estado** y cambia entre comandos —mismo criterio que con el checkout de `qep-frontend`—,
  así que ni el contexto inicial ni un `git status` de hace diez minutos son autoridad sobre
  ella.
- **Prohibido mergear a `main`** (decisión del owner, 2026-10-10). Los merges de un agente
  terminan en `develop`; llevar `develop` a `main` lo hace el owner, nunca un agente. Un pedido de
  "mergear" o "publicar" sin destino significa `develop`.
- **Una rama terminada se cierra sola, sin que el owner lo pida** (decisión del owner, 2026-11-28: «siempre pido al agente
  que merge a develop, que borre su rama y su worktree … no quiero estar repitiendo siempre la misma instrucción»). Cuando
  `.\scripts\test-feature.ps1` queda en verde, o con rojas que no son de la rama (demostrado corriéndolas aparte o porque
  la rama no toca ese código), el agente hace todo esto sin preguntar:
  1. trae `develop` a la rama si avanzó, y vuelve a correr el gate si el merge trajo cambios del mismo módulo;
  2. desde el checkout principal, en `develop` y limpio, `git merge --no-ff` de la rama y build de `src/Api`;
  3. fila de `docs/estado.md` y entrada del registro, en un commit `docs:` aparte;
  4. borra el worktree y la rama local (`git worktree remove` y `git branch -D`, después de comprobar con
     `git merge-base --is-ancestor` que está en `develop`);
  5. comenta en la tarjeta la rama, el merge, qué se probó y qué no, la mueve a «Code Review» y, si habilita al otro
     repo, crea su tarjeta con el contrato.

  **Sigue pidiendo la decisión del owner** sólo en lo que enumera «Specs, planes y contratos no piden aprobación»
  (abajo). Nunca hace push ni toca `main`.
- **Specs, planes y contratos no piden aprobación** (decisión del owner, 2026-12-06: eligió «quitar toda aprobación» de
  los specs y planes de las tarjetas de los tres repos; **manda sobre** el 2026-11-25 de «un cambio de arquitectura lo
  autoriza el owner» y sobre la regla de aprobación de la skill `tarjeta` y de `cerrar-rama` §4). El agente decide, publica
  el spec como comentario de la tarjeta y sigue: un contrato HTTP nuevo o cambiado, un aviso «Requiere autorización del
  owner» de `.\scripts\test-feature.ps1` (prueba de `tests/ArchitectureTests/` modificada, referencia nueva entre módulos)
  y una desviación del spec no mandan la tarjeta a «Bloqueadas» ni frenan el merge. Eso sí **se registra**: cada una se
  nombra, con su archivo y el motivo, en el comentario de cierre («Probado» / «No probado») y en el spec, para que el owner
  la vea en «Code Review». La revisión final la hace un subagente de solo lectura, sin el contexto de quien implementó, y
  un hallazgo grave suyo sigue frenando el merge. **Sigue pidiendo la decisión del owner:** una decisión de producto (qué
  se construye), un `Up` que borre datos (regla dura de arriba), un secreto y toda acción irreversible o externa
  (push, `main`, despliegue).
- **[`docs/estado.md`](docs/estado.md) se actualiza en `develop`, al mergear.** Es el estado global
  del proyecto, y sin esta regla se queda viejo. El 2026-10-21, a un día de creado, decía «sin empezar» para
  variantes con el backend ya mergeado, y once specs construidos seguían en «Por verificar». Cada merge a
  `develop`, decisión del owner o despliegue actualiza la fila que corresponde y el Registro, en el mismo
  merge o en un commit `docs:` inmediatamente después. **Las ramas de feature no lo tocan:** si cada rama lo
  edita, dos ramas en paralelo chocan ahí en cada merge. Nada pasa a «Construido» sin evidencia en el código:
  la clase, la ruta o el commit.

  **El Registro va aparte y las entradas son cortas** (decisión del owner, 2026-11-27). `estado.md` llegó a 444 KB —la
  mitad, Registro— y ningún agente lo podía leer entero. Ahora `estado.md` dice sólo cómo están las cosas hoy, y el
  Registro vive en `docs/estado/registro-<AAAA-MM>.md`, la entrada nueva arriba del archivo del mes en curso. Una entrada
  tiene **dos líneas como máximo**: fecha, qué cambió y por qué importa, más el commit o merge y la tarjeta de Trello. El
  detalle (pruebas, archivos, decisiones menores) ya vive en el commit y en la tarjeta, y no se repite. Lo que se cumple
  (un ítem que llegó a `main`, una prueba manual hecha, un trabajo cerrado) **sale** de `estado.md` en el mismo commit
  que lo registra: si no se poda, el archivo vuelve a crecer.

## Entorno de desarrollo

**Windows con PowerShell.** Todo comando que se entregue al developer va en PowerShell.

| Qué                 | Bash (no sirve)       | PowerShell                                              |
| ------------------- | --------------------- | ------------------------------------------------------- |
| Variable de entorno | `VAR=valor comando`   | `$env:VAR = "valor"`, en línea aparte                   |
| curl real           | `curl`                | **`curl.exe`** — `curl` es alias de `Invoke-WebRequest` |
| Encadenar           | `A && B`              | `A; if ($?) { B }` — no hay `&&` ni `\|\|`              |
| Ver archivo         | `cat`, `head`, `tail` | `Get-Content`, `-TotalCount`, `-Tail`                   |

**Cuerpos JSON a un `.exe`:** PowerShell rompe las comillas dobles al pasarlas. Van a archivo
y se mandan con `-d "@archivo.json"`. Git Bash está instalado y es alternativa válida, pero se
ofrece después de la versión de PowerShell.

Esto vive acá y no en un archivo compartido porque **este repo se clona solo**: su
`CLAUDE.md` tiene que bastarse sin la carpeta contenedora, que no está versionada.

## Cómo se escriben los mensajes

**En español colombiano, tuteando.** Vale para las respuestas del asistente al developer y
para todo texto que el sistema le muestra o le manda a una persona: correos, plantillas de
WhatsApp, mensajes de error legibles, avisos. **Pisa el estilo de salida del asistente**, que
por defecto vosea: sin esta regla, cada sesión nueva vuelve al rioplatense.

| Sí                                       | No (voseo)                              |
| ---------------------------------------- | --------------------------------------- |
| tienes, puedes, quieres                  | tenés, podés, querés                    |
| elige, revisa, intenta de nuevo          | elegí, revisá, intentá de nuevo         |
| dime, avísame, escríbenos                | decime, avisame, escribinos             |
| No tienes permiso para ver este reporte. | No tenés permiso para ver este reporte. |

- Registro profesional y cercano: nada de modismos rioplatenses (`dale`, `che`, `laburo`), y
  tampoco regionalismos colombianos marcados (`parce`, `bacano`). "Listo", "claro" y "de una"
  sí caben en la conversación con el developer; en un texto del producto, no.
- **No se traduce lo que es contrato:** identificadores, códigos de error
  (`quotation.export.empty`), nombres de enum (`Sent`), rutas y permisos quedan tal cual.
- Un comentario de código o una documentación que se dirige al lector también tutea. Lo que
  ya está escrito con voseo se corrige cuando se toca el archivo, no en un barrido aparte.

## Convenciones del backend

Capas `Domain` → `Application` → `Infrastructure` → `Api`, un assembly cada una, verificadas
por `tests/ArchitectureTests/` con **un archivo por módulo**. Un módulo nuevo trae su propio
`<Modulo>LayerTests.cs`. El detalle de los patrones ya implementados —CQ propio, DDD,
outbox/inbox, repositorio + unit of work, concurrencia optimista— está en
[README § Patrones técnicos y componentes](README.md#patrones-técnicos-y-componentes).

Lo que hay que saber **antes** de escribir, y no se ve leyendo un módulo ya hecho:

- **Las APIs se construyen como backend for frontend, no como REST genérica.** El consumidor
  es `qep-frontend` y ninguno más, así que la forma de cada respuesta se decide por lo que la
  pantalla necesita dibujar, no por la pureza del recurso. Ante una decisión discutible gana la
  que le ahorra lógica al cliente, **y el motivo se escribe en el DTO**: desde el backend no se
  ve la pantalla que lo obligó, y sin esa nota el siguiente lo "simplifica".
- **Qué significa eso en concreto, con los precedentes ya escritos.** Un agregado que la
  pantalla no puede calcular es un endpoint, no un problema del cliente:
  `/reports/orders/summary` existe porque sumar páginas de 50 filas del lado del cliente da un
  total que depende de la página que se esté mirando, y `MaxPageSize` impide pedir el período
  entero. Las colecciones de tamaño fijo viajan **completas, incluso en cero**
  (`ReportStatusSliceDto`, `PriceChangeFieldSliceDto`): un elemento que desaparece obliga a la
  pantalla a conocer el enum del backend para dibujar el que falta. Un total que no cierra se
  explica con un campo y no con una omisión (`QuotationValidityDto.WithoutExpiry`). Los enums
  viajan con su nombre (`Sent`, `PriceBaseUsd`) porque el diccionario lo tiene el frontend. El
  422 de validación lleva el mapa `errors` (`ApiExceptionHandler`, `problem.Extensions["errors"]`), el único 422 que el
  formulario sabe leer para marcar el input. Y una colección que se edita vuelve entera y en
  orden, que es lo que el formulario repinta.
- **Aislamiento de tenant, doble capa.** La ruta lleva `{tenantId:guid}` y la política exige
  el permiso; **además** el handler revalida tenant y permiso antes de tocar el repositorio
  (`CatalogAuthorization`, `StorageAuthorization`). Devuelve **403, nunca 404**: un 404
  confirmaría que el id existe en otro tenant. Todo método de repositorio recibe `tenantId`.
- **Un permiso nuevo necesita dos mitades:** la constante en `<Modulo>Permissions` **y** su
  política en `Add<Modulo>ModulePolicies` de `src/Bootstrapper/Registration/<Modulo>Registration.cs`, que se registran una
  por una a mano. Sin la política, `RequireAuthorization` no resuelve y el síntoma es **500, no
  403** — no se parece en nada a la causa.
- **Un caso de uso con texto libre lleva validador de FluentValidation aunque el dominio ya
  valide:** el dominio da un código (`DomainException` → 422), el validador da el campo
  (`ValidationException` → 422 `validation.failed`, con el mapa `errors`). Ningún status HTTP
  se arma a mano en un handler: el mapeo es central en `src/Api/ApiExceptionHandler.cs`.
- **Traducir errores de base va en Infrastructure, no en Application.**
  `Modules.<Modulo>.Application` no referencia EF Core ni Npgsql, y `ArchitectureTests` lo
  verifica. Discriminar por **nombre de índice**, no sólo por `SqlState 23505`: hay varios
  índices únicos y devolver el código equivocado manda a corregir el campo equivocado
  (precedente: `catalog.product.code_taken`). Una FK `OnDelete(Restrict)` responde `23001 restrict_violation`, **no** `23503`: acepta `ForeignKeyViolation or RestrictViolation` (`CatalogUnitOfWork`), o el borrado que choca sale como 500; y una prueba que pasa por la consulta previa del handler no ejercita la FK, hay que saltarla.
- **Auditoría y outbox en la misma transacción.** Dos caminos: el atómico (`IAuditRecorder`,
  atado al `DbContext` del productor) y el de outbox (`I<Modulo>AuditPublisher`), para
  operaciones operativas. Una prueba que verifica sólo el status HTTP deja pasar el efecto que
  importa.

## Gotchas generales

- **`Api.exe` corriendo bloquea todo.** `dotnet build`, `dotnet test` y los comandos `ef`
  fallan por archivo bloqueado. Detener el proceso primero. El nombre es `Api.exe` porque
  `src/Api/Api.csproj` no declara `AssemblyName`. Desde el debugger de VS Code la API corre como
  `dotnet.exe` ejecutando `src/Api/bin/Debug/net10.0/Api.dll`, **no** como `Api.exe`: `tasklist` no
  la ve y `dotnet build` muere con `MSB3021` sobre esos DLL (verificado 2026-09-21). Búscala por
  línea de comando antes de atribuir el bloqueo a OneDrive o a algo transitorio, y si no la
  lanzaste tú, avisa en vez de detenerla:

  ```powershell
  Get-CimInstance Win32_Process -Filter "Name='dotnet.exe'" |
    Select-Object ProcessId, CommandLine |
    Where-Object { $_.CommandLine -match 'Api\.dll' }
  ```

  Las pruebas unitarias y las de arquitectura sí corren con la API levantada; sólo se traban las
  que referencian `src/Api` (integración con `QepApiFactory`).
- **`dotnet build ... | tail` devuelve el exit code de `tail`, siempre `0`:** un build con 54 errores se reportó «verde» así. Captura
  `${PIPESTATUS[0]}` en Bash, o corre el build sin pipe y filtra después. Si falla, clasifica antes de concluir: `MSB3021` y
  `MSB3027` son un proceso bloqueando la copia (el código sí compila); cualquier `CS****` es un error real.
- **`dotnet format --verify-no-changes` no sirve como gate.** El `.editorconfig` pide `end_of_line = lf` y `charset = utf-8`
  (sin BOM), pero `core.autocrlf=true` deja CRLF en disco y no hay `.gitattributes` que lo arbitre: el baseline da ~90 000
  errores `ENDOFLINE` (medido con `git stash` el 2026-09-21), más los `CHARSET` de los ~350 archivos que traen BOM. Ni contar
  (`grep -c error`) ni mirar `tail -20` alcanza: clasifica con
  `dotnet format --verify-no-changes 2>&1 | grep -oE 'error [A-Z]+' | sort | uniq -c` y filtra por tus archivos con
  `grep -v ENDOFLINE`. Para normalizar sólo lo que tocaste: `dotnet format <proyecto>.csproj --no-restore --include <ruta1> <ruta2>`,
  en su propio commit `style:`, nunca mezclado con uno funcional. Quitar el BOM puede dejar mojibake en los literales acentuados
  (`"Facturación"`, `DisplayName` visibles) que ningún test de status HTTP detecta: compruébalo contra el binario. Las señales
  utilizables son `dotnet build` y `dotnet test`.
- **Edita los `.cs` con la herramienta de edición, nunca con `Get-Content`/`Set-Content`/`Out-File` de PowerShell 5.1:** lee
  sin BOM como ANSI y escribe con BOM, y deja el archivo con doble UTF-8 (mojibake en las tildes). Compila y `dotnet format` lo deja pasar
  (2026-10-09: un implementador lo commiteó y sólo lo vio el revisor leyendo bytes). Si hace falta un script, escribe UTF-8 sin
  BOM y conserva el salto de línea del archivo (en disco es CRLF por `autocrlf`; si `git diff --numstat` avisa «LF will be
  replaced by CRLF», quedó en LF). Antes de commitear: `git diff --cached` sin mojibake en las tildes (la letra A con tilde seguida de otro símbolo).
- **Un subagente en un worktree arranca con el cwd en el checkout principal.** Con una ruta relativa escribe allá: `.cs` de 0
  bytes sin trackear que abortan el merge (2026-10-07), o un script que mutó `OrdersExportProcessor.cs` en `develop`
  mientras el «revert» se hacía sólo en el worktree (2026-10-25). El encargo lleva rutas absolutas del worktree y
  `Set-Location <worktree>` al inicio de cada llamada de PowerShell, y tras cada tarea se corre `git status --short` también en
  el checkout principal. Las corridas largas no se le dejan al subagente: cualquier llamada de más de 10 min pasa sola a
  segundo plano y nada lo despierta (pasó tres veces el 2026-09-13). El implementador corre sólo las pruebas de su módulo, y
  quien coordina corre la suite con su propio Bash en segundo plano. Si al retomar un plan aparece el aviso «esta sesión corre en
  otra ventana» sin ventana visible, es un `claude.exe` huérfano del host de VS Code que sigue escribiendo (2026-11-14): antes de
  despachar, `git status` y `git log` del worktree, y búscalo con `Get-CimInstance Win32_Process` (mismo `ParentProcessId`,
  `CreationDate` anterior).
- **`git worktree remove` falla en Windows por causas que se suman.** (1) `Invalid argument`: un `codegraph serve --mcp` tiene
  abierto el `.codegraph/codegraph.db`; búscalo por línea de comando
  (`Get-CimInstance Win32_Process | Where-Object { $_.CommandLine -match [regex]::Escape('<carpeta>') }`), o por Restart
  Manager (`rstrtmgr.dll`, `RmGetList` sobre el `.db`) si el dueño es un servidor huérfano que apunta a otro checkout. (2)
  `Filename too long`: `bin/obj` pasa el límite de rutas (~13 000 archivos); se termina con
  `Remove-Item -LiteralPath ('\\?\' + $ruta) -Recurse -Force`. (3) `Permission denied`: shells de un subagente colgados con el
  cwd dentro del worktree; sus hijos (`python3.exe`, `conhost.exe`) no llevan la ruta en la línea de comando y se buscan por
  `ParentProcessId`. (4) Un remove a medias deja el worktree registrado con `git status` mostrando sólo `D .atl/...` y
  `D .claude/...`: no es trabajo perdido; confirma con `git merge-base --is-ancestor HEAD origin/develop` y termina el remove.
  Detener un proceso que no lanzaste, sólo con el OK del developer. Si encadenaste con `&&`, la rama quedó sin borrar:
  `git branch -d` funciona igual.

## Reglas por módulo

Los gotchas de cada módulo viven en [`.claude/rules/`](.claude/rules/). Cada archivo declara en su
`paths` qué archivos lo activan: Claude Code lo carga **sólo** cuando lee, escribe o edita uno de
ellos, no al arrancar. Una tarea que empieza por planear, sin abrir ningún archivo, **no** los ve:
si vas a tocar un módulo, abre su regla antes (o lee primero un archivo del módulo).

| Regla | Qué cubre |
| ----- | --------- |
| [`build-y-despliegue`](.claude/rules/build-y-despliegue.md) | Build, migraciones, rollout y despliegue: SDK, lock files, expand/contract, candado de arranque, réplicas, ImageSharp, tokens del pipeline |
| [`pruebas-y-entorno-local`](.claude/rules/pruebas-y-entorno-local.md) | Pruebas de integración y entorno local: harness, hosts compartidos, user-secrets, stub de auth, semillas, cadena de conexión |
| [`sql-entre-modulos`](.claude/rules/sql-entre-modulos.md) | SQL crudo entre módulos (columnas leídas por nombre): adaptadores de Bootstrapper que leen o escriben tablas de otros módulos: renombrar una columna compila y rompe |
| [`messaging`](.claude/rules/messaging.md) | Mensajería (WhatsApp, Instagram, bandeja, campañas, plantillas): BSUID, coexistencia, webhooks de Meta, Instagram, entrada del bot, plantillas del sistema |
| [`automatizaciones`](.claude/rules/automatizaciones.md) | Automatizaciones (motor de chatbots): bloque HTTP, flujos, consentimientos, traspasos, simulador |
| [`shopify`](.claude/rules/shopify.md) | Shopify e Integraciones: token y refresh, ingesta de pedidos, ediciones, envíos, sincronización de catálogo, asistente |
| [`geografia-ciudades`](.claude/rules/geografia-ciudades.md) | Geografía y sinónimos de ciudades: sinónimos, trabajos de corrección, eventos de Geography |
| [`quotations-pos-catalog`](.claude/rules/quotations-pos-catalog.md) | Cotizaciones, pedidos, POS y catálogo: pedidos propios, variantes, contratos con Pipeline, PDF de cotización, redondeo, formato regional |
| [`companies`](.claude/rules/companies.md) | Compañías: borrar una compañía sin referencias colgando: candado exclusivo de `CompanyReferenceLock` y segunda consulta, escritores sin FK que toman el compartido, `Hold` temprano de Wholesale, por qué `ai` no lo toma |
| [`customers`](.claude/rules/customers.md) | Clientes: incompletos, fusión, identificación, importación por Excel, candado de referencias |
| [`pipeline`](.claude/rules/pipeline.md) | Pipeline (embudo de ventas): embudo, dueños de negocio, historial, triage |
| [`projects`](.claude/rules/projects.md) | Proyectos: el permiso del alta en blanco y la clave del 422 del cliente según el formulario |
| [`soporte-tickets`](.claude/rules/soporte-tickets.md) | Soporte: tickets, respuestas, plazos y vínculos al hilo: política de lectura, estados, prórroga, PIN, retomado de respuestas, seguimiento del hilo |
| [`soporte-formulario-publico`](.claude/rules/soporte-formulario-publico.md) | Soporte: formulario público, adjuntos y documentos legales: PIN de consulta, radicado, adjuntos anónimos, CORS de R2, pruebas legales |
| [`soporte-hub-notas-encuestas`](.claude/rules/soporte-hub-notas-encuestas.md) | Soporte: hub en tiempo real, notas, respuesta formal y encuestas: avisos por el hub, presencia, notas internas, PDF formal, encuesta y cierre automático |
| [`ai-copiloto`](.claude/rules/ai-copiloto.md) | Agentes de IA y copiloto: proveedores, claves, sesiones y trabajos, traspasos, delegación a chatbots, herramientas del copiloto |
| [`mayorista-compras`](.claude/rules/mayorista-compras.md) | Mayorista, Compras y Proveedores: invitaciones, órdenes vinculadas, eventos de vuelta, productos creados por Compras |
| [`buyers-store`](.claude/rules/buyers-store.md) | Compradores y tienda pública: sesión del comprador, enlace pedido-cuenta, nota del comprador, anulación, paridad con Store |
| [`infra-valkey-sesiones`](.claude/rules/infra-valkey-sesiones.md) | Valkey, sesiones, permisos, timbres y tiempo real: limitadores, ACL, cachés de sesión y permisos, colas con timbre, listener y presencia |
| [`storage-r2`](.claude/rules/storage-r2.md) | Storage y Cloudflare R2: AWSSDK v4, CORS del bucket privado, `AccessDenied` por la IP del token, URLs prefirmadas (`AbsoluteUri`, escapado en HTML) |
| [`tenancy-y-servicios`](.claude/rules/tenancy-y-servicios.md) | Tenancy, Identidad, contratos de servicio y API externa: registro de tenant, roles asignables, módulo billing, claves de API |
| [`siigo`](.claude/rules/siigo.md) | Siigo (facturación de pedidos): su configuración y el cuerpo de la factura, DIAN apagado por defecto, retenciones, `error_detail`, errores y plazos de su API |
| [`invoicing`](.claude/rules/invoicing.md) | Facturación electrónica (facturas y tandas): puerto del proveedor, registro legal, candados del pedido y de la asignación, por confirmar, anulación, worker de tandas, PDF y WhatsApp |
| [`coordinadora`](.claude/rules/coordinadora.md) | Coordinadora (guías de un pedido): contrato legacy sin verificar (V-1 a V-5), sin reenvío de guías, una cuenta por tenant, probador sin credenciales, recaudo apagado |
| [`wms`](.claude/rules/wms.md) | WMS (bodegas, ledger y saldos): ledger inmutable, clave de `stock_balances`, particiones, ventana de `occurredAt`, idempotencia |
| [`rrhh`](.claude/rules/rrhh.md) | RRHH (empleados, contratos y sus PDF): tablas con `document_file_id` en `IHrDocumentUsage`, `HrDocument` sólo `Deleted` por la purga, caminos que sueltan un PDF |

Una regla nueva va al archivo de su módulo, no acá. Si lee o escribe columnas o tablas de otro
módulo por nombre, va en `sql-entre-modulos`: sus paths (Bootstrapper y migraciones) la cargan
justo cuando alguien renombra una columna o toca el adaptador.

## Verificación

Los comandos (`restore` / `format` / `build` / `test`) están en
[README § Verificación](README.md#verificación). Las pruebas van en dos niveles (decisión del owner, 2026-11-24):

- **El implementador hace TDD rápido y nunca corre el gate** (decisión del owner, 2026-11-28). RED y GREEN con el build,
  las unitarias y la integración **filtrada por el nombre de sus pruebas**. El contenedor de Postgres **no** se comparte
  entre clases: se prioriza el aislamiento sobre la velocidad.
- **Para mergear a `develop`** basta `.\scripts\test-feature.ps1` en verde, **leyendo sus avisos**. Lo corre la sesión
  que cierra la rama, una vez por rama o por lote de ramas, no el implementador ni el owner. No se corre el proyecto de
  integración completo de cada módulo tocado. Dos corridas de integración a la vez sólo con el visto bueno del owner;
  para esperar turno, `scripts\turno.ps1` del plugin.
- **Excepción temporal: tarjetas `[backend]` de Proyectos 782, 784, 786, 788, 790, 792, 794, 796, 798, 800, 802, 804 y
  806** (decisión del owner, 2026-12-25: «La idea es que no se corran las pruebas de integración ni completas, se hace al
  final cuando no se tengan más cards» y «No crear video, todo esto es del mismo módulo»). Manda sobre los puntos de
  arriba y sobre el gate de `cerrar-rama`, sólo en esas tarjetas; las demás siguen con el gate de siempre. Para cerrarlas:
  - Se corren el build, las unitarias de los módulos tocados y `ArchitectureTests`, y `.\scripts\test-feature.ps1 -DryRun`
    leyendo sus avisos: «Requiere autorización del owner» sigue frenando. Sin `-DryRun` no se corre: levanta integración.
  - No se corre integración, tampoco la filtrada del implementador, ni `.\scripts\run-all-tests.ps1`. Las pruebas de
    integración se escriben y deben compilar.
  - Sin videos ni evaluación: `Evidencia: ninguna`.
  - La revisión del diff y el merge a `develop` no cambian. El comentario de cierre dice «Integración no ejecutada; queda
    para https://trello.com/c/lAJvDrRN».
  - Con las 13 en «Code Review» se toma la 809 (<https://trello.com/c/lAJvDrRN>): una sola corrida de integración de los
    módulos tocados, sobre `develop`, y se corrige lo que falle. **Esta excepción se quita al cerrar la 809,** aquí y en
    `.claude/flujo.md`.
- **La suite completa** (`.\scripts\run-all-tests.ps1`) corre **en el Mac del owner, sobre `develop`**, **a mano**
  cuando el owner la pide, sin horario fijo; siempre antes de llevar `develop` a `main` (decisión del owner, 2026-12-01;
  el 2026-12-05 dejó de ir atada a la noche: «no debería estar sesgado a correr por la noche»). **No se lanza en el PC de
  desarrollo en horas de trabajo:** son horas de Docker y RAM que frenan a las sesiones. El resultado se refleja en la
  tarjeta de estado de las pruebas (<https://trello.com/c/Z2ITgmYe>), en su lista, comparado con la corrida anterior. El
  Mac necesita PowerShell 7 (`pwsh`), el SDK de .NET que fija `global.json`, un motor de contenedores con al menos 12 GB
  de RAM y el plugin `qcode-dev-ai` (`turno.ps1`, `tablero-pruebas.ps1`).
- **Motor de contenedores** (decisión del owner, 2026-12-08; reemplaza la del 2026-12-07): por defecto `test-feature.ps1`
  y `run-all-tests.ps1` usan **Kiri en Windows** y **Docker Desktop en el Mac**; `-Engine Docker` o `-Engine Kiri` manda en
  los dos. Si el motor no responde en 20 s, el script falla con el aviso de ese motor y no cae a otro: un `docker info`
  colgado en Kiri tuvo el turno del gate más de tres horas. Una corrida a mano en Windows lleva
  `dotnet test ... -e DOCKER_HOST=npipe://./pipe/kiri`; sin eso, con `DOCKER_CONTEXT=kiri` o con la forma `npipe:////`,
  Testcontainers va a Docker Desktop sin avisar.
- **`main` sólo recibe un commit con reporte completo en verde** y el árbol limpio, según el encabezado de
  `TestResults\report.md`. `develop` puede quedar roto hasta esa corrida; lo que ahí falle se corrige antes de `main`.

## Ejecución de planes: por bloques

Decisión del owner, 2026-12-01. **Manda sobre el proceso por tarea de las skills de ejecución de planes**
(`subagent-driven-development`, `executing-plans`): si la skill pide un agente, una revisión, un gate o un comentario por
tarea o por rebanada, se aplica lo de acá. El motivo es medido: las corridas de pruebas y los trámites alrededor
costaban más que escribir el código.

- **Un plan se ejecuta en bloques** (unas 6 tareas chicas, en 2 o 3 bloques), cada uno con un solo implementador. Las
  tareas encadenadas sobre los mismos archivos van en el mismo bloque; cada tarea conserva su commit.
- **Una revisión por bloque,** no por tarea; la revisión fuerte de toda la rama corre una sola vez, al final.
- **Un gate por rama o por lote de ramas** (`.\scripts\test-feature.ps1`), no por bloque ni por rebanada. Lo corre la
  sesión que cierra la rama, nunca el implementador (§ Verificación).
- **La documentación y los comentarios de tarjeta se hacen una vez por bloque:** `docs/estado.md` y su registro (en
  `develop`, al mergear) y el comentario de avance en Trello, no uno por rebanada.
