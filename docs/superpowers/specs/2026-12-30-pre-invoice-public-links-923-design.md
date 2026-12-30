# Prefactura: encender el enlace público en producción (tarjeta 923)

Tarjeta: https://trello.com/c/pbmgcoH1. Clase: simple. Rama `chore/pre-invoice-links-923`.

## Qué y por qué

El correo de la prefactura sale hoy sin enlace en producción, así que el cliente no puede aceptarla ni pedir cambios en línea. El spec
`2026-12-23-project-pre-invoice-email-659-design.md` (§2.6) dejó escrito cómo se enciende cuando existan las rutas y la página.

Criterios de aceptación (de la tarjeta):

- **CA-1.** El configMap de producción define la opción en `"true"`.
- **CA-2.** Después del despliegue, una prefactura enviada a un cliente de prueba llega con el enlace; éste abre la página en una ventana privada y
  «Aceptar prefactura» deja la respuesta como del cliente. **No probado: exige despliegue.** Lo comprueba el owner.

Necesidad: https://trello.com/c/fU1UAO7s
Evidencia: ninguna

## Diseño

Verificado en el código (`origin/main` ea4548519 y esta rama):

- `src/Api/appsettings.json` trae `Projects:PreInvoices:PublicLinks` en `false` y `k8s/prod-configMap.yaml` no la define.
- `ProjectPreInvoiceUrls` (Bootstrapper) devuelve `null` con la opción apagada, y es el único que la lee.
- Las rutas públicas (`PublicProjectPreInvoiceEndpoints`) están en `origin/main`, y la página `/prefactura/$tenantSlug` está en `origin/main` de
  `qep-frontend`.
- El pod lee el configMap por `envFrom`, así que `Projects__PreInvoices__PublicLinks` llega como `Projects:PreInvoices:PublicLinks` sin tocar el
  deployment ni el pipeline.

El cambio es de configuración: una clave literal nueva en `k8s/prod-configMap.yaml` y la fila de la opción en `README.md`. No hay código, contrato,
permiso ni migración. Término del glosario: **Prefactura** (`PreInvoice`).

Al final de `k8s/prod-configMap.yaml`, después de `Seed__ExportLoad__Quotations`, van estas líneas, con dos espacios de sangría:

```yaml
  # Enlace público de la prefactura en el correo al cliente (spec 2026-12-23, tarjeta 659 §2.6; encendido por la 923). Literal y no
  # token: no es un secreto ni cambia por despliegue. El enlace sale de Notifications__AppBaseUrl, de arriba, que tiene que ser el
  # dominio de la consola. Es global: vale para todas las empresas. Volver a "false" no rompe los enlaces ya enviados.
  Projects__PreInvoices__PublicLinks: "true"
```

Decisión tomada: la clave va al final del configMap; alternativa: junto a `Quotations__PaymentProofs__PublicLinks`, que corre las líneas y deja vieja la cita `k8s/prod-configMap.yaml:198` de `MultiReplicaInventory.cs`; se deshace con: mover el bloque y corregir la cita; fuente: `k8s/prod-configMap.yaml` y `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs:272`.

Decisión tomada: no se escribe una prueba nueva y la comprobación es una búsqueda antes y después más la prueba que ya lee el archivo; alternativa: una prueba que afirme el literal del YAML; se deshace con: agregarla en `tests/ArchitectureTests`; fuente: `ProjectPreInvoiceUrlsTests`, `MultiReplicaInventoryTests` y `atajos.md` § Pruebas.

El motivo: qué hace la opción encendida y apagada ya lo fija `ProjectPreInvoiceUrlsTests`. Una prueba del literal sólo repetiría el YAML, y se
pondría en rojo por una decisión de operación legítima, como apagarla. La única prueba que lee el configMap real es
`MultiReplicaInventoryTests.MoreThanOneReplicaRequiresNoUnsafeEntry`, y mira otras claves (Valkey y la carga sintética), que cambian la seguridad
con dos réplicas.

Decisión tomada: se corrige sólo la fila de la opción en `README.md`; alternativa: tocar también `.claude/rules/projects.md` y la sección «Prefactura» del README; se deshace con: editar esos textos; fuente: `README.md:148`, `:9022` y `:9071`, y `.claude/rules/projects.md:259`, que describen la opción sin decir que esté apagada en producción.

Descartado:

- Poner `true` en `src/Api/appsettings.json` (el camino corto): la encendería también en local y en las pruebas, y la tarjeta dice que ese valor no cambia.
- Un token `#{…}#` del pipeline: no varía por despliegue y, sin la variable, llegaría literal.

**Reversa:** volver a `"false"` y desplegar. Las rutas no miran la opción, así que los enlaces enviados siguen abriendo.

**Para el owner, antes de desplegar:** la variable `NOTIFICATIONS_APP_BASE_URL` del pipeline debe ser `https://qep.qcode.co`. El repo no permite
comprobarlo. Las prefacturas ya enviadas no ganan enlace solas: se reenvían.

## Código a imitar

- `Quotations__PaymentProofs__PublicLinks: "true"` en `k8s/prod-configMap.yaml:174-180`: opción booleana literal con su comentario.
- La fila `Storage:PaymentProofOrphanCleanup:DryRun` de `README.md:143`: dice el valor de `appsettings.json` y el de producción.

## Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: comprobar la rama antes del commit, conventional commits con `Session: Despachador qep-backend` como último párrafo y sin
  `Co-Authored-By`; no imprimir valores de un Secret; `docs/estado.md` no se toca en la rama.
- `CLAUDE.md` § Cómo se escriben los mensajes: comentarios y README en español colombiano, tuteando.
- `.claude/rules/build-y-despliegue.md`: un token sin resolver llega literal al pod; por eso esta clave es un literal.
- `.claude/rules/projects.md` (tarjeta 659): que la página exista lo sabe sólo `ProjectPreInvoiceUrls`.

## Archivos

- `k8s/prod-configMap.yaml` (modificar): la clave nueva y su comentario, al final.
- `README.md` (modificar): la fila `Projects:PreInvoices:PublicLinks` de la tabla de configuración (línea 148).

Pruebas: ningún archivo nuevo ni modificado (motivo en `Diseño`).

## Pasos

1. **Comprobación en rojo (CA-1).** Desde el worktree:
   `Select-String -Path k8s/prod-configMap.yaml -Pattern '^  Projects__PreInvoices__PublicLinks: "true"$'`. No devuelve nada. Guarda la salida. Hace
   el papel del RED, porque no hay prueba que escribir.
2. **Cambio (CA-1).** Agrega el bloque de `Diseño` al final de `k8s/prod-configMap.yaml` con la herramienta de edición. El archivo es UTF-8 con BOM y CRLF:
   conserva los dos.
3. **Comprobación en verde (CA-1).** Repite la búsqueda del paso 1: una sola coincidencia. `git diff` muestra sólo el bloque nuevo (comentario y clave), sin
   caracteres rotos en las tildes. Después corre
   `dotnet test tests/ArchitectureTests/ArchitectureTests --filter "FullyQualifiedName~MultiReplicaInventoryTests"`, que lee el archivo real, y
   `dotnet test tests/Bootstrapper/Bootstrapper.UnitTests --filter "FullyQualifiedName~ProjectPreInvoiceUrlsTests"`, que fija el enlace con la opción
   encendida. Las dos en verde. Commit: `chore(k8s): enable the pre-invoice public link in production`.
4. **README.** En la fila de la opción, la segunda columna queda
   «`false` en `appsettings.json`; `true` en `k8s/prod-configMap.yaml`» y la tercera:
   «Con `true`, el correo de la prefactura lleva el enlace a la página pública, que sale de `Notifications:AppBaseUrl`. Es global: vale para todas las
   empresas. Las ya enviadas no ganan enlace: se reenvían. Apagarla no rompe los enlaces ya enviados». Va en una sola línea de la tabla. No hay prueba:
   es documentación. Commit: `docs: record the pre-invoice public link as enabled in production`.
5. **CA-2:** el implementador no lo ejecuta. En el reporte y en la tarjeta queda «No probado: exige despliegue».

Al mergear, en `develop` (no en esta rama), se corrigen las filas de `docs/estado.md` de las tarjetas 659 y 662, que dicen que el enlace sigue apagado.

## Atajos prohibidos

- Cambiar el `false` de `src/Api/appsettings.json` o de `appsettings.example.json`.
- Escribir una prueba que sólo compare el literal del YAML.
- Dar CA-2 por cumplido con las pruebas unitarias, o tocar el clúster con `kubectl` para probarlo.
- Reescribir el configMap con `Set-Content` u `Out-File`: daña las tildes y el diff.

## Lo que queda al criterio del implementador

- Dónde se parten las líneas del comentario del YAML.
- El relleno de espacios de la fila del README, sin realinear las demás filas.
