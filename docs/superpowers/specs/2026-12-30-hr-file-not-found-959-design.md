# 959 - RRHH: una sola construcción del error «archivo no encontrado»

- **Tarjeta:** 959 (`[backend]`), https://trello.com/c/qimrmkdc · **Clase:** simple
- **Rama:** `refactor/hr-file-not-found-959` (sale de `develop` `ecd21a59a`)
- **Origen:** 952, https://trello.com/c/wHWmF4WG ([spec](2026-12-30-employee-create-resume-952-design.md))

## 1. Qué y por qué

El pedido, copiado de la tarjeta:

> Pendiente: el error `hr.file.not_found` con el texto `File '{id}' was not found or was not uploaded.` se construye igual en tres
> sitios: `src/Modules/Hr/Modules.Hr.Application/CreateEmployee.cs:106` (`ResolveResumeAsync`) y
> `src/Modules/Hr/Modules.Hr.Application/HrDocumentAttachment.cs:27` y `:47`. Código y texto deben ser idénticos para no revelar que un
> archivo existe. Conviene un método compartido en `HrDocumentAttachment`.

Con tres copias, basta retocar una para que la respuesta distinga «no existe» de «ya lo usa otro registro».

Criterios de aceptación:

- **CA-1.** El error se construye en un solo método y lo usan los tres sitios.
- **CA-2.** El código, el texto y el status de las respuestas no cambian; las pruebas de hoy siguen en verde.

Prototipo: ninguno

Necesidad: https://trello.com/c/6RrNWvVz

Evidencia: ninguna

## 2. Diseño

Capa Application de Hr. `HrDocumentAttachment` (`internal static`) gana una fábrica de excepción, que devuelve y no lanza, como `HrNotFound`:

```csharp
public static HrDomainException NotFound(Guid id) =>
    new(HrErrorCodes.FileNotFound, $"File '{id}' was not found or was not uploaded.");
```

La usan `ResolveUnusedAsync`, `ResolveAsync` y `CreateEmployeeHandler.ResolveResumeAsync`, con `throw HrDocumentAttachment.NotFound(id)`.
La comparación con el PDF del contrato se queda en el handler. La clave `resumeFileId` la sigue poniendo `HrFileErrors`, que conserva
código y mensaje.

**Fuera de alcance.** `HrUnitOfWork.cs:89` (Infrastructure) responde el mismo código con otro texto, sin id
(`The file was not found or was not uploaded.`), cuando dos escrituras compiten por la misma hoja de vida y decide el índice único.
Unificarlo cambiaría una respuesta, contra CA-2. Tampoco se tocan los 404 con ese código (`HrNotFound.File`, `GetEmployeeResume`,
`SetMedicalExamDocument`): son otro status y otro texto.

Decisión tomada: la fábrica es `HrDocumentAttachment.NotFound(Guid id)`; alternativa: sumarla a `HrNotFound`; se deshace con: mover el método y cambiar tres llamadas; fuente: `HrNotFound` sólo arma `ResourceNotFoundException` (404) y ya tiene un `File(id)` con otro texto, y este error es un 422.

Decisión tomada: el texto de la carrera en `HrUnitOfWork` no se toca; alternativa: igualarlo al de los tres sitios; se deshace con: una tarjeta que acepte el cambio de respuesta; fuente: `HrUnitOfWork.cs:85-90` y CA-2.

Decisión tomada: el `detail` se fija en las pruebas de integración que ya recorren los tres caminos, no en unitarias nuevas; alternativa: unitarias de `HrDocumentAttachment` más el handler; se deshace con: quitar la afirmación nueva; fuente: `EmployeeResumeApiTests` ya cubre los tres por HTTP sin afirmar el `detail`, y el tercer camino en unitaria exige armar `CreateEmployeeHandler` con 17 dependencias.

Descartado, además:

- Dejar las tres copias e igualarlas con un comentario (el camino corto): nada impide que se separen.
- Compartir sólo una constante de texto: quedarían tres construcciones.
- Pasar `contractFileId` a `ResolveUnusedAsync`: metería en el helper común un caso que sólo tiene el alta.

## 3. Código a imitar

- `src/Modules/Hr/Modules.Hr.Application/HrNotFound.cs`: fábricas estáticas que devuelven la excepción.
- `src/Modules/Catalog/Modules.Catalog.Application/CategoryInUse.cs`: el mismo motivo, un solo lugar para un error que sale de varios sitios.
- `tests/Modules/Hr/Modules.Hr.IntegrationTests/EmployeeResumeApiTests.cs`, `AssertResumeErrorAsync`: forma del ayudante de la prueba.

## 4. Reglas del repo que aplican

- `CLAUDE.md`: TDD con evidencia literal; ningún status HTTP se arma a mano (`src/Api/ApiExceptionHandler.cs` da el 422 y pone el mensaje en
  `detail`); capas verificadas por `tests/ArchitectureTests/`; los `.cs` se editan con la herramienta de edición; el commit lleva `Session:`.
- `.claude/rules/rrhh.md`, «Un archivo de Hr tiene un solo dueño…»: el archivo ya usado responde lo mismo que el inexistente, y el alta
  compara además los dos PDF de la petición.
- `CLAUDE.md` § Verificación: integración filtrada por nombre de prueba; en Windows, con Kiri (`-e DOCKER_HOST=npipe://./pipe/kiri`).

## 5. Archivos

| Archivo | Cambio |
| --- | --- |
| `src/Modules/Hr/Modules.Hr.Application/HrDocumentAttachment.cs` | Suma `NotFound(Guid id)` y lo usa en `ResolveUnusedAsync` y `ResolveAsync` |
| `src/Modules/Hr/Modules.Hr.Application/CreateEmployee.cs` | `ResolveResumeAsync` usa `HrDocumentAttachment.NotFound(id)` |
| `tests/Modules/Hr/Modules.Hr.IntegrationTests/EmployeeResumeApiTests.cs` | Afirma el `detail` de los tres caminos |

No se crea ningún archivo. `fix/hr-pdf-debt-957`, sin mergear, no toca ninguno de los tres.

## 6. Pasos

1. **Prueba primero: fijar el texto (CA-2).** En `EmployeeResumeApiTests`, un ayudante `AssertFileNotFoundDetailAsync(response, fileId)`
   afirma que `detail` es `File '<id>' was not found or was not uploaded.`, escrito en la prueba y no tomado del código de producción. Se llama después de
   `AssertResumeErrorAsync` en:
   - `HiringWithAnInvalidResumeIs422OnItsFieldAndCreatesNothing`, sólo en las filas `hr.file.not_found`: inexistente, sin subir e id vacío (`HrDocumentAttachment.cs:47`).
   - `HiringWithAFileOfAnotherRecordIs422OnItsField`: ya usado por un contrato, un examen u otra hoja de vida (`:27`).
   - `HiringWithTheContractFileAsTheResumeIs422OnItsField`: igual al PDF del contrato (`CreateEmployee.cs:106`).

   Son de caracterización: **nacen en verde** contra el código de hoy, y así se declaran. Esa corrida en verde es la línea base.
2. **Evidencia de que protegen: mutación.** Antes de refactorizar, cambia el texto en los tres sitios, con un sufijo distinto en cada uno, y
   corre esas tres pruebas en una sola corrida. Deben caer 7 casos (3, 3 y 1), cada uno con el sufijo de su sitio; la fila `rejected` sigue
   en verde. Deshaz la mutación con la herramienta de edición y comprueba que `git diff -- src` queda vacío. Commit
   `test(hr): pin the text of the file not found error (959)`.
3. **Refactor (CA-1).** Agrega `NotFound` y cambia los tres sitios. No hay prueba nueva que nazca en rojo, porque el comportamiento no cambia: lo
   cubren las del paso 1. Corre el build, esas tres pruebas y `Modules.Hr.UnitTests`, todo en verde. Comprueba que
   `git grep -n "was not found or was not uploaded" -- src/Modules/Hr` da dos líneas: `NotFound` y la de `HrUnitOfWork`. Commit
   `refactor(hr): build the file not found error in one place (959)`.
4. **Cierre (CA-2).** `EmployeeResumeApiTests` completa, una vez, en verde.

## 7. Atajos prohibidos

- Cambiar el texto, el código o el status, o «aprovechar» para igualar el de `HrUnitOfWork` o los 404.
- Presentar como RED una prueba que nació en verde, o inventar uno de compilación con una prueba que llame a `NotFound`: sólo repetiría la fábrica.
- Armar el `detail` esperado llamando a `HrDocumentAttachment.NotFound`: sería tautológico.
- Commitear la mutación del paso 2.
- Dejar una de las tres construcciones a mano, o crear una clase nueva para un solo método.

## 8. Lo que queda al criterio del implementador

- La posición de `NotFound` en la clase y la redacción de su comentario, que debe decir por qué los tres casos comparten texto.
- El nombre del ayudante de la prueba y los sufijos de la mutación.
