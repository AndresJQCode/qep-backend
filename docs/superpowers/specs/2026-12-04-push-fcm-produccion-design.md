# Push FCM en producción (manifiestos k8s y variables de `Backend-prod`)

- **Fecha:** 2026-12-04
- **Tarjeta:** <https://trello.com/c/1CNrhUgf>
- **Rama:** `feature/push-fcm-prod`
- **Contrato HTTP:** no cambia (ninguna ruta, campo, permiso ni código de error).
- **Arquitectura:** no cambia (sin referencias nuevas entre módulos ni pruebas de `ArchitectureTests` tocadas).
- **Decisiones abiertas del owner:** ninguna.

## Pedido (literal)

> [backend] Configurar push FCM en producción (manifiestos k8s y variables Backend-prod)
> Qué y por qué: El backend de producción no manda push: los manifiestos de k8s no tienen ninguna clave `Notifications__Push__*`, así que `Notifications:Push:Provider` queda en `off`. El owner eligió un proyecto Firebase de producción aparte del de desarrollo (2026-12-04). La app Android release ya está compilada con ese proyecto y apunta a producción; sólo falta que el backend mande.
> Contrato: no cambia ninguna ruta, campo ni código de error. Es configuración de despliegue. Opciones: `Notifications:Push:Provider` (off|log|fcm), `Notifications:Push:Fcm:ProjectId`, `Notifications:Push:Fcm:ServiceAccountJson` (NotificationsOptions.cs, NotificationsOptionsValidator.cs). Con fcm exige las dos; log se rechaza en Production. FcmPushSender.cs ya existe.
> Requisitos:
> 1. k8s/prod-configMap.yaml: `Notifications__Push__Provider: "fcm"` (fijo, como `Notifications__EmailProvider: "infobip"`) y `Notifications__Push__Fcm__ProjectId: "#{NOTIFICATIONS_PUSH_FCM_PROJECT_ID}#"`.
> 2. k8s/prod-secret.yaml: `Notifications__Push__Fcm__ServiceAccountJson` con `#{NOTIFICATIONS_PUSH_FCM_SERVICE_ACCOUNT_JSON}#`. Ojo: el JSON trae comillas dobles; dentro de un string YAML con comillas dobles rompe el apply. Propuesta: comillas simples y el JSON minificado en una línea (el private_key lleva \n escapados, válidos en comillas simples). Verificar que el reemplazo de tokens del pipeline lo deja como YAML válido.
> 3. NotificationsOptionsValidator: tratar `#{…}#` como ausente en Production para ProjectId y ServiceAccountJson, como ShopifyAppOptionsValidator y la regla de build-y-despliegue («Un token del pipeline sin resolver llega literal, no vacío»).
> 4. README / estado.md: documentar las dos variables nuevas del grupo Backend-prod.
> Lo hace el owner fuera del repo: proyecto Firebase, clave de cuenta de servicio, variables en Azure DevOps Library Backend-prod, desplegar.
> Decisiones pendientes del owner: ninguna (nombres de variables: propuesta, se pueden ajustar).

## Lo verificado en el código

- `NotificationsOptions.cs`: `PushOptions.Provider` (`off` por defecto), `FcmOptions.ProjectId` y `FcmOptions.ServiceAccountJson`, ambos
  `string.Empty` por defecto.
- `NotificationsOptionsValidator.ValidatePush`: proveedor desconocido falla; `log` falla en `Production`; con `fcm` exige `ProjectId` y
  `ServiceAccountJson` **sólo con `IsNullOrWhiteSpace`**. Un `#{NOMBRE}#` literal pasa hoy como configurado.
- `FcmPushSender.cs:33`: `CredentialFactory.FromJson<ServiceAccountCredential>(fcm.ServiceAccountJson)`. Recibe el JSON crudo, no base64.
- **No hay helper compartido** para el token sin resolver. Cada módulo tiene el suyo, privado: `PurchasesPdfOptionsValidator`,
  `SupportPdfOptionsValidator` y `SiigoOptionsValidator` (`Trim`, largo > 4, empieza en `#{` y termina en `}#`), `MetaAppOptions`
  (`internal static`), `ShopifyAppOptionsValidator` (sólo `StartsWith("#{")`), y en Bootstrapper `SeedOptions.IsUnreplacedPipelineToken`,
  `StartupLockConnectionString` y `ValkeyOptionsValidator`. El comentario de `PurchasesPdfOptionsValidator` explica por qué: el de
  Bootstrapper no lo ve un módulo.
- `k8s/prod-secret.yaml` usa **`stringData`** y todas sus claves van entre comillas dobles (`"#{…}#"`). `k8s/prod-configMap.yaml` igual;
  `Notifications__EmailProvider: "infobip"` es el precedente de valor fijo.
- El reemplazo de tokens no está en este repo: `azure-pipelines.yml` usa `k8s/deploy.yml@k8sTemplates` (repo `devops/pipeline-templates`),
  que corre `qetza.replacetokens.replacetokens-task.replacetokens@5` con `targetFiles` `**/*.yaml` (entre otros) y sin `escapeType`. El
  default es `auto`, que escapa JSON o XML **según la extensión del archivo**: en un `.yaml` el valor se pega **tal cual**, sin escapar.
- Pruebas existentes del validador: `tests/Modules/Notifications/Modules.Notifications.UnitTests/PushOptionsValidatorTests.cs` (las de push;
  `ProductionOptions(...)` y `StubHostEnvironment` ya existen) y `NotificationsOptionsValidatorTests.cs` (correo y resto).
- Ninguna prueba ni script valida `prod-secret.yaml`. `MultiReplicaInventoryTests` lee `prod-deployment.yaml` y `prod-configMap.yaml`, sólo
  para las reglas de réplicas: hoy `replicas: 1` y `Valkey__Areas__Presence: "true"`, así que la advertencia del README («con más de una
  réplica, `fcm` no se prende sin Presence») ya se cumple.
- El README (§ Secretos de usuario, bloque de Firebase) dice que en producción el JSON es «el secreto del despliegue (repo
  `migracion-k8s`)». **Es falso:** el Secret del pod lo aplica el pipeline de este repo desde `k8s/prod-secret.yaml`. Se corrige.

## Diseño

### Nombres finales de las variables (`Backend-prod`)

Se usan los propuestos, que siguen el prefijo `NOTIFICATIONS_` de las de Infobip:

| Variable | Tipo en Azure DevOps | Va a | Clave de configuración |
| --- | --- | --- | --- |
| `NOTIFICATIONS_PUSH_FCM_PROJECT_ID` | normal | `k8s/prod-configMap.yaml` | `Notifications:Push:Fcm:ProjectId` |
| `NOTIFICATIONS_PUSH_FCM_SERVICE_ACCOUNT_JSON` | **secreta** | `k8s/prod-secret.yaml` | `Notifications:Push:Fcm:ServiceAccountJson` |

`Notifications:Push:Provider` no es variable: va fijo en `"fcm"` en el ConfigMap.

### 1. `k8s/prod-configMap.yaml`

Debajo de las claves de Infobip, con un comentario corto (por qué es fijo y qué pasa si falta la variable):

```yaml
  Notifications__Push__Provider: "fcm"
  Notifications__Push__Fcm__ProjectId: "#{NOTIFICATIONS_PUSH_FCM_PROJECT_ID}#"
```

### 2. `k8s/prod-secret.yaml`

Debajo de `Notifications__Infobip__ApiKey`, **con comillas simples**, y un comentario que explique la excepción:

```yaml
  Notifications__Push__Fcm__ServiceAccountJson: '#{NOTIFICATIONS_PUSH_FCM_SERVICE_ACCOUNT_JSON}#'
```

Por qué comillas simples: como el task no escapa en `.yaml`, el JSON entra crudo. Entre comillas dobles, la primera `"` del JSON cierra el
escalar (el apply falla) y YAML interpretaría los `\n` del `private_key` como saltos de línea reales, que `System.Text.Json` rechaza dentro de
un string. Entre comillas simples, YAML no interpreta `\` ni `"`: el valor llega idéntico y `CredentialFactory.FromJson` lee los `\n`
como corresponde. El JSON de una cuenta de servicio de Google no trae `'` en ninguno de sus campos.

**Requisito del valor (lo cumple el owner):** el JSON va **minificado en una sola línea**. Pegado con saltos de línea, las líneas de
continuación de un escalar entre comillas simples dependen de la sangría y el apply puede fallar o el valor quedar plegado.

### 3. `NotificationsOptionsValidator`

Mínimo cambio coherente: un `private static bool IsUnresolvedPipelineToken(string value)` en el propio validador, **idéntico al de
`PurchasesPdfOptionsValidator`** (`Trim`, largo > 4, `#{` … `}#`), con su `<summary>` que cite el mismo criterio. No se crea un helper
compartido: hoy no existe ninguno en `BuildingBlocks`, y unificar los ocho copiados es un refactor de varios módulos fuera de esta tarjeta.

En `ValidatePush`, rama `fcm`, para cada credencial:

- vacía o en blanco → el mensaje de hoy, en cualquier ambiente (sin cambio);
- si no, **sólo en `Production`** y si es un token sin resolver → falla con
  `Notifications:Push:Fcm:<Clave> is an unresolved pipeline token in Production: add <VARIABLE> to the Backend-prod group.`
  (`NOTIFICATIONS_PUSH_FCM_PROJECT_ID` o `NOTIFICATIONS_PUSH_FCM_SERVICE_ACCOUNT_JSON`).

Los mensajes nunca repiten el valor (regla vigente del validador: «A message never echoes the service account JSON»). Fuera de
`Production` el comportamiento queda igual que hoy.

### 4. README

En § Secretos de usuario, bloque de Firebase:

- corregir la frase de `migracion-k8s`: en producción el `ProjectId` llega por el ConfigMap y el JSON por `k8s/prod-secret.yaml`, desde las
  dos variables de `Backend-prod` de la tabla de arriba;
- decir que el JSON va minificado en una línea, que la clave del Secret va entre comillas simples y por qué, y que un token sin resolver deja
  el pod en crash-loop a propósito;
- para verificar sin imprimir: `kubectl -n prod-qep-backend describe secret qep-backend-secret` muestra el nombre y el tamaño en bytes,
  nunca el valor.

`docs/estado.md` y su registro **no se tocan en la rama**: los actualiza la sesión que mergea a `develop`.

## Criterios de aceptación

1. `k8s/prod-configMap.yaml` trae `Notifications__Push__Provider: "fcm"` y `Notifications__Push__Fcm__ProjectId` con el token
   `#{NOTIFICATIONS_PUSH_FCM_PROJECT_ID}#`.
2. `k8s/prod-secret.yaml` trae `Notifications__Push__Fcm__ServiceAccountJson: '#{NOTIFICATIONS_PUSH_FCM_SERVICE_ACCOUNT_JSON}#'` bajo
   `stringData`, con comillas simples y su comentario.
3. En `Production`, con `Provider=fcm`, un `ProjectId` o un `ServiceAccountJson` que sea `#{…}#` hace fallar la validación, cada uno con
   su mensaje y sin repetir el valor.
4. Fuera de `Production`, el validador se comporta como hoy (un token literal no falla).
5. Con valores reales en `Production`, la validación pasa.
6. El README describe las dos variables y deja de mencionar `migracion-k8s` para este secreto.
7. Simulación del reemplazo (ver Pruebas) da un YAML que `kubectl` acepta y un valor idéntico al JSON de entrada.

## Pruebas (TDD)

En `PushOptionsValidatorTests.cs`, reusando `ProductionOptions` y `StubHostEnvironment`. RED es una falla de aserción (el validador hoy
acepta el token), no de compilación; no levanta contenedores.

- `FcmProjectIdAsUnresolvedPipelineTokenFailsInProduction`: `ProjectId = "#{NOTIFICATIONS_PUSH_FCM_PROJECT_ID}#"`, JSON válido → falla, y
  algún mensaje contiene `Notifications:Push:Fcm:ProjectId` y `NOTIFICATIONS_PUSH_FCM_PROJECT_ID`.
- `FcmServiceAccountJsonAsUnresolvedPipelineTokenFailsInProduction`: ídem con `ServiceAccountJson` y su variable.
- `UnresolvedPipelineTokenFailureNeverEchoesTheToken`: (opcional, se puede fundir en las dos anteriores) ningún mensaje contiene el
  literal configurado.
- `FcmUnresolvedPipelineTokensAreAcceptedOutsideProduction`: los dos como token en `Development` → pasa (comportamiento actual).
- Las existentes cubren el resto: `FcmWithBothCredentialsIsValidAndNeverEchoesTheSecret` (valores reales en `Production` → éxito) y
  `OptionsValidatorRejectsFcmWithoutCredentials` (vacíos). Se corren todas las de `Modules.Notifications.UnitTests` en GREEN.

**Verificación manual del YAML (no automatizada, la hace el implementador):** copia `k8s/prod-secret.yaml` al scratchpad, reemplaza el token
por un JSON **de juguete** con la forma de una cuenta de servicio (comillas dobles, `\n` escapados en un `private_key` falso, una línea) y
corre `kubectl create --dry-run=client -f <copia> -o name` (o un parser YAML). Se confirma que aplica y que el valor leído es igual al JSON de
entrada. Nunca con la clave real. No se agrega una prueba automatizada del manifiesto: el repo no tiene parser YAML en los proyectos de
prueba y sería infraestructura nueva para una sola clave.

## Riesgos

- **Un `'` dentro del JSON rompe el YAML.** El JSON de una cuenta de servicio de Google no lo trae; si algún día hiciera falta, el valor de la
  variable se guarda con `''` (escape de YAML entre comillas simples). Queda escrito en el comentario del manifiesto.
- **JSON con saltos de línea en la variable.** Puede romper el apply o plegar el valor. Mitigación: el README y el comentario exigen una sola
  línea.
- **Variable ausente.** El pipeline deja el token literal; con este cambio el pod no arranca (crash-loop), a propósito, en vez de arrancar con
  push roto. Por eso las dos variables tienen que existir en `Backend-prod` **antes** del despliegue que lleve este cambio.
- **El JSON queda en el manifiesto ya sustituido** del agente de build, como las demás credenciales del Secret: no se agrega ningún paso que
  lo imprima.
- **Alternativa descartada:** poner la clave en `data:` del mismo Secret con la variable en base64 (inmune a comillas y saltos de línea, sin
  cambio de código porque Kubernetes la decodifica). Se descarta por ahora porque obliga al owner a codificar a mano y nadie puede revisar el
  valor a ojo; es la salida si las comillas simples dieran problemas.

## Archivos a tocar

- `k8s/prod-configMap.yaml`
- `k8s/prod-secret.yaml`
- `src/Modules/Notifications/Modules.Notifications.Infrastructure/NotificationsOptionsValidator.cs`
- `tests/Modules/Notifications/Modules.Notifications.UnitTests/PushOptionsValidatorTests.cs`
- `README.md`

## Lo hace el owner, fuera del repo

1. Proyecto Firebase de producción (ya elegido) y una clave de cuenta de servicio con permiso para enviar FCM.
2. En la Library `Backend-prod` de Azure DevOps: `NOTIFICATIONS_PUSH_FCM_PROJECT_ID` (normal) y `NOTIFICATIONS_PUSH_FCM_SERVICE_ACCOUNT_JSON`
   (**secreta**, JSON minificado en una línea). Antes del despliegue.
3. Llevar `develop` a `main` y desplegar; confirmar que el pod arranca y que un push llega a la app Android release.
