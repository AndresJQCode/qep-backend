# Postgres de prueba falla a veces con «Interrupted system call» al abrir un archivo (729)

Tarjeta 729 (Trello, `[backend]`): <https://trello.com/c/peuClLXM>.

Risk: bajo. Sólo toca el apoyo de pruebas; no cambia producción, contratos ni migraciones.

## Qué y por qué

`ProjectChargeDraftsApiTests.TwoDraftsAtOnceLeaveOne` cayó una vez en tres corridas completas (2026-12-23, `46f3dd140`, Kiri). Una de las dos
peticiones respondió 500 con `XX000: could not open file "base/16384/16484": Interrupted system call`. El código no tiene que ver, pero la roja
ensucia el gate de cualquier rama.

Criterios de aceptación, de la tarjeta:

- La causa queda escrita con evidencia, o se dice qué se descartó y cómo.
- Si hay arreglo, va en el apoyo de pruebas o en la configuración del motor, sin reintentar pruebas ni tapar errores 500.

Necesidad: https://trello.com/c/fU1UAO7s

Evidencia: ninguna

## Diseño

### Causa (confirmada)

Es la combinación de overlayfs con la imagen migrada, no un defecto de Kiri:

1. `MigratedPostgres` guarda los datos **dentro de la imagen** (`/var/lib/qep/pgdata`). En cada contenedor quedan en la capa de sólo lectura.
2. Postgres abre sus archivos con `O_RDWR`, aunque sólo lea. La primera apertura así de cada archivo obliga a overlayfs a copiarlo entero a la
   capa del contenedor, con `fsync`: unos 4 ms por archivo, y hay 3.209.
3. Si otra conexión abre el mismo archivo mientras tanto, espera en `ovl_copy_up_start`, que usa `mutex_lock_interruptible`
   (`fs/overlayfs/util.c` y `overlayfs.h`, Linux 6.6.114). Una señal en esa espera devuelve `EINTR`, y `SA_RESTART` no lo evita.
4. Postgres se manda señales solo: tras quedar ociosa, cada conexión arma un temporizador de 10 s (`PGSTAT_IDLE_INTERVAL`) que llega como `SIGALRM`
   aunque ya esté en otra consulta. `md.c` no reintenta la apertura y responde `XX000`.

Hacen falta las tres cosas a la vez: archivo que nadie ha abierto en ese contenedor, dos conexiones y una señal. Por eso es rara y sale en las
pruebas de «dos a la vez».

### Evidencia (2026-12-23, Kiri 0.3.4, kernel 6.6.114.1 de WSL2, overlay sobre ext4)

Programa que abre los 3.209 archivos de datos, con dos procesos a la vez y `SIGUSR1` cada ~100 µs (manejador con `SA_RESTART`):

| Caso (una variable cambiada) | Aperturas | `EINTR` |
| --- | --- | --- |
| Overlay, primera apertura, `O_RDWR` | 6.418 | **2.451** |
| Lo mismo, segunda pasada en el mismo contenedor | 6.418 | 0 |
| Primera apertura, `O_RDONLY` | 6.418 (y 3.850.800 en bucle) | 0 |
| Primera apertura, un solo proceso | 3.209 | 0 |
| Primera apertura, sin señales | 6.418 | 0 |
| Datos en un volumen (ext4) | 6.418 (y 3.850.800 en bucle) | 0 |
| Datos en tmpfs | 6.418 | 0 |

Postgres real, contenedor recién arrancado, sesiones que leen a la vez las 489 tablas:

| Caso | Consultas | `Interrupted system call` |
| --- | --- | --- |
| Imagen de hoy, 4 sesiones, con señales | 1.956 | **901**, con el mensaje literal de la tarjeta |
| Segunda pasada en el mismo contenedor | 1.956 | 0 |
| Imagen con `VOLUME`, 4 sesiones, con señales | 1.956 y 1.956 | 0 y 0 |
| Imagen de hoy, 2 sesiones, **sin señales nuestras**, 5 contenedores | 4.890 | **6**, en 4 de los 5 |
| Imagen con `VOLUME`, igual, 5 contenedores | 4.890 | 0 |

Con `ptrace` sobre las sesiones, la única señal que llega es `SIGALRM` del kernel a los 9,94–9,96 s. En una de las corridas, el error de esa misma
sesión cae en ese instante.

### Lo que no está demostrado

- El archivo de la tarjeta, `16484`, es en la imagen medida `IX_memberships_tenant_id_advisor_code`, un índice de la tabla que lee
  `MembershipDirectory.FindAsync`. Encaja, pero no se repitió la falla con esa prueba.
- El 500 de `ProjectOptionalPhasesApiTests.TwoAdditionsAtOnceLeaveOnePhase` no dejó traza: puede ser lo mismo y no se afirma. Repetirlo 44.451
  veces contra un mismo servidor no podía mostrarlo, porque sus archivos ya estaban copiados.
- Docker Desktop no se midió: estaba apagado y no se prendió. El mecanismo es del kernel, no del motor, así que se espera igual allá y en el Mac
  siempre que los datos estén en overlay.

### Descartado

- **Un sistema de archivos FUSE, 9p o remoto en Kiri.** Es overlay sobre ext4 local.
- **Que ext4 o la carga devuelvan `EINTR`.** Cero en 3.850.800 aperturas en el volumen, con señales.

### Arreglo

La imagen migrada declara su carpeta de datos como volumen al hacer el commit. En `MigratedPostgres.BuildAsync`, `docker commit` recibe además
`--change "VOLUME /var/lib/qep/pgdata"` (con la constante `DataDirectory`), y `Recipe` sube a `"2"` para no reusar las imágenes que ya existen.

Docker y Kiri llenan un volumen anónimo con lo que la imagen trae en esa ruta al crear el contenedor. Los datos quedan en ext4 antes de que Postgres
arranque y ya no hay copia al abrir. La semilla no cambia: escribe en su propia capa y el volumen sólo se declara en el commit.

Costo medido:

| | Imagen de hoy | Con `VOLUME` |
| --- | --- | --- |
| Hasta aceptar conexiones, de a uno (5) | 481–1.152 ms | 505–549 ms |
| Hasta aceptar conexiones, 4 a la vez (2 tandas) | 759–797 ms | 567–1.024 ms |
| Primera lectura de las 489 tablas, 2 sesiones | 12,2–22,0 s | 0,45–0,49 s |

- **Disco:** unos 85 MB por contenedor vivo. Se van con él: Testcontainers y Ryuk borran con `RemoveVolumes`, y en Kiri se comprobó que el volumen
  desaparece al irse un contenedor `--rm`.
- **RAM:** no reserva. Los archivos leídos ocupan caché de página propia de cada contenedor, que el kernel libera; hoy comparten la de la imagen.

### Alternativas descartadas

- **tmpfs.** También da 0, pero son 85 MB de RAM fijos por contenedor, más lo que escriba la prueba, y hay que copiar los datos al arrancar.
- **Abrir todos los archivos antes de Postgres**, para forzar la copia. Son 13,6 s o más por contenedor.
- **Copiar los datos en el arranque con un comando propio.** Mismo resultado que el volumen, con un script más.
- **Volver a la imagen vacía (`QEP_TEST_POSTGRES_MIGRATED=0`).** Sus datos ya van en un volumen, pero cuesta ~10 s de migraciones por prueba.
- **Cambiar Kiri o el kernel.** No está en nuestras manos ni viaja con el repo.
- **Reintentar.** Lo prohíbe la tarjeta y esconde la causa.

Decisión tomada: declarar `VOLUME` en la imagen migrada; alternativa: tmpfs, sin disco pero con RAM fija por contenedor; se deshace con: quitar el
`--change` y subir `Recipe`.
Decisión tomada: vale para todos los motores, sin distinguir Kiri, porque el mecanismo es del kernel; alternativa: sólo Kiri, que deja dos imágenes
distintas; se deshace con: el mismo cambio.

## Código a imitar

- `tests/Shared/MigratedPostgres.cs`, `UnclaimedLabelsAsync`: cómo se pasan los `--change` a `docker commit`, y el estilo de los comentarios.
- `tests/Modules/Loans/Modules.Loans.IntegrationTests/MigratedDatabaseTests.cs`, `TheImageOutlivesTheTestcontainersSession`: dónde y cómo se prueba
  una propiedad de la imagen con un contenedor real.
- `MigratedPostgres.ExecAsync`: ejecutar un comando en el contenedor y fallar si sale distinto de 0.

## Reglas del repo que aplican

- TDD con RED y GREEN literales. La integración se filtra por nombre de prueba; el implementador no corre el gate.
- Cada prueba conserva su propio contenedor: el arreglo no lo cambia.
- En Windows, `-e DOCKER_HOST=npipe://./pipe/kiri`, antes de cualquier `--`. Antes de correr se mira si hay otro `testhost`.
- Todo Postgres de pruebas arranca con `StartWithCleanPoolAsync` (727); la prueba nueva entra por `StartDatabaseAsync` y ya lo cumple.
- Los `.cs` se editan con la herramienta de edición, no con `Set-Content`. `docs/estado.md` no se toca en la rama.

## Archivos

Modificados:

- `tests/Shared/MigratedPostgres.cs`: `BuildAsync`, `Recipe` y el comentario de `DataDirectory`.
- `tests/Modules/Loans/Modules.Loans.IntegrationTests/MigratedDatabaseTests.cs`: la prueba nueva.
- `.claude/rules/pruebas-y-entorno-local.md`: la trampa, junto a las tres de la receta.

## Pasos

1. **Los datos del Postgres de prueba no están en overlay.** Prueba primero, en `MigratedDatabaseTests`: arranca una base con
   `StartDatabaseAsync`, pregunta `SHOW data_directory`, lee `/proc/mounts` dentro del contenedor y toma el montaje más específico que contiene esa
   ruta. Afirma que su tipo no es `overlay`. No busca la falla al azar: comprueba la condición que la hace posible.
   - RED: con la imagen de hoy el montaje es `/`, de tipo `overlay`.
   - GREEN: el `--change VOLUME` y `Recipe = "2"`. La primera corrida construye la imagen de nuevo.
2. **Lo demás sigue igual.** La clase `MigratedDatabaseTests` completa, en verde: base migrada antes del host, imagen que sobrevive a la sesión y host
   que responde. Sin prueba nueva.
3. **La regla queda escrita** en `.claude/rules/pruebas-y-entorno-local.md`: la causa, el síntoma (`XX000 … Interrupted system call`) y que los datos
   de la imagen van en un `VOLUME` declarado en el commit. No lleva prueba.
4. **Verificación de la sesión, no del implementador:** en el gate, `Modules.Projects.IntegrationTests` en verde. Ese verde no demuestra el arreglo,
   porque la falla es rara; lo demuestran la prueba del paso 1 y las mediciones.

## Atajos prohibidos

- Reintentar la prueba, la petición, la consulta o la conexión; atrapar `XX000`; aceptar un 500 en una prueba de «dos a la vez».
- Marcar pruebas con `Skip` o bajar el paralelismo para que salga menos.
- Tocar `src/`: en producción los datos no vienen en la capa de una imagen.
- Una prueba que repita aperturas hasta que falle, o que sólo mire que el texto `VOLUME` esté en el código.
- Dejar `Recipe` en `"1"`: las imágenes viejas se seguirían usando.
- Apagar el temporizador de estadísticas o las señales de Postgres: es el disparador, no la causa.

## Lo que queda al criterio del implementador

- El nombre de la prueba y del ayudante que lee los montajes, mientras digan qué pasa.
- Si el `VOLUME` se arma en `BuildAsync` o junto a las etiquetas.
- La redacción de la regla, en dos o tres líneas.
