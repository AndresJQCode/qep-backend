# Dos rojas inestables de `Bootstrapper.UnitTests` (695 y 712)

Tarjetas 695 y 712 (Trello, `[backend]`, deuda). Una rama, un commit por tarjeta como mínimo.

Risk: bajo. La 712 toca `StartupLock`, que corre en cada arranque: no cambia cuándo se toma ni se suelta el candado, sólo qué excepción sale si la
conexión se pierde esperando. La 695 sólo toca pruebas.

## 712: perder la conexión esperando el candado da siempre lo mismo

**Pedido.** «Perder la conexión mientras se espera el candado da siempre el mismo resultado, también si se detecta entre dos sondeos, y no se registra
como liberación temprana (4110). Una prueba fuerza ese caso sin depender del reloj.»

**Causa por confirmar con el RED.** Si Npgsql ya vio la conexión rota antes del siguiente sondeo, `BeginTransactionAsync` lanza
`InvalidOperationException: Connection is not open` en vez de `NpgsqlException`.

**Diseño.** Decide `StartupLock` y no la prueba: quien opera debe ver una sola causa. Una `InvalidOperationException` en la fase de espera, antes de
tener el candado y con la conexión ya no abierta, sale como `NpgsqlException` con la original adentro y sin host ni cadena en el mensaje. Lo que lance
el trabajo (`work`) nunca se traduce, ni tampoco una `InvalidOperationException` con la conexión sana. El 4110 sigue saliendo sólo si se tenía el
candado.

**Prueba.** `internal RunAsync` recibe la pausa entre sondeos como parámetro opcional (por defecto, el `Task.Delay` de hoy). La prueba la sustituye:
mata la sesión con `pg_terminate_backend`, deja que Npgsql lo note con un comando que falla, y sólo entonces devuelve el control. Sin `Task.Delay`.
Otra prueba afirma que una `InvalidOperationException` del trabajo sale tal cual.

## 695: el Postgres de `CatalogVariantUsageCheckerTests` no arranca bajo carga

**Pedido.** «La prueba pasa estable en 10 corridas seguidas del proyecto completo con Kiri, o la causa del arranque fallido queda confirmada y
corregida.»

**Lo verificado.** Siete clases del proyecto copian el mismo `StartDatabaseAsync`, que levanta **un contenedor por prueba**, sin reintento ni
volcado del log. Las clases corren en paralelo, así que hay varios `initdb` a la vez encima de lo que tenga corriendo otra sesión. `initdb` sale con código 1 y el
log se pierde con el contenedor.

**Diseño.**

1. Un arranque compartido de Postgres para el proyecto: un contenedor por clase (`IClassFixture`), y cada prueba recibe su propia base vacía dentro
   de él (`CREATE DATABASE`). Conserva el aislamiento entre pruebas y no comparte contenedor entre clases, que es regla del repo.
2. Si el contenedor no arranca, el error lleva su log (stdout y stderr), y se reintenta **una** vez con uno nuevo; el intento fallido queda escrito
   en la salida. Se imita `tests/Shared/ValkeyStartup.cs`, y si su núcleo sirve se comparte en vez de copiarse.
3. Se quitan las siete copias. Lo que sea global al servidor (roles, `ALTER DATABASE`, advisory locks) se revisa clase por clase: los advisory locks
   son por base, así que cada prueba sigue aislada.

**Prueba.** El reintento y el volcado del log se prueban sin Docker, como en `ValkeyStartup`. Las 10 corridas del proyecto completo las hace la sesión.

**Desviación.** Las 10 corridas mostraron otra roja inestable, `QueueDoorbellTests.WithValkeyDownWaitIsTheTodaysPoll`: pedía 290 ms y midió
289,54, porque el reloj de Windows avanza a saltos de unos 15,6 ms. Las tres cotas inferiores iguales bajan 20 ms (290 a 270 y 990 a 970) y siguen
probando que se espera el sondeo completo. No se sube ninguna espera.

## Atajos prohibidos

Aceptar las dos excepciones en la prueba de la 712; subir esperas; `[Fact(Skip)]`; reintentar la prueba en vez del arranque; reintentar sin dejar
rastro; bajar el paralelismo de xUnit de todo el proyecto.
