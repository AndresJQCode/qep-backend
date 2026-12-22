# Runbook: despliegue con corte de `develop` a `main` (módulo Invoicing)

Lo ejecuta el owner. **No hay que correr SQL a mano:** todos los cambios de la base van en migraciones que corren solas al arrancar
el pod nuevo. Los comandos de `kubectl` van en WSL (bash); los de `git` y `dotnet`, en PowerShell.

**Por qué con corte.** Las migraciones agregan el módulo `invoicing` a los tenants con Siigo y mueven las facturas de `siigo` a
`invoicing`. La versión vieja no lee ninguna de las dos cosas, así que no puede quedar un pod viejo atendiendo mientras el nuevo
migra. Las demás migraciones nuevas son aditivas y ninguna borra datos.

**La guarda.** La primera migración (`AddInvoicingModuleKey`, en Tenancy) revisa si quedó una factura o una tanda a medias. Si la
hay, el pod nuevo no arranca y **la base queda sin cambios**: vuelves a la versión anterior y listo.

## 0. Requisitos

No sigas si falta alguno:

- [ ] Suite completa en verde y árbol limpio sobre el commit exacto que vas a subir (`TestResults\report.md`).
- [ ] Ensayo con una copia de los datos reales: arrancar la versión nueva y anotar cuánto tardó la migración (log 4109). La sonda
      de arranque da 180 s.
- [ ] Frontend de `develop` listo para salir después del backend.

## 1. Guardar la imagen actual (WSL)

Sólo en el primer intento. En un reintento el Deployment puede tener ya la imagen nueva, y este paso pisaría la buena.

El contexto tiene que ser el del clúster de QEP:

```bash
kubectl config current-context
```

```bash
kubectl -n prod-qep-backend get deployment/qep-backend -o jsonpath='{.spec.template.spec.containers[0].image}' | tee ~/qep-imagen-anterior.txt
```

## 2. Bajar el backend

Avisa que no se facture y revisa en la aplicación que no haya tandas en curso. El backend se baja **antes del push**: Deploy arranca
solo cuando termina Build. El servicio queda abajo también mientras se construye la imagen.

```bash
kubectl -n prod-qep-backend scale deployment/qep-backend --replicas=0
```

Repite este comando hasta que responda `No resources found` (tarda menos de un minuto):

```bash
kubectl -n prod-qep-backend get pods -l app=qep-backend
```

## 3. Respaldo

Con el backend abajo. Contiene datos de clientes: guárdalo fuera del repo y de OneDrive, y bórralo cuando ya no haga falta.

```bash
PG=$(kubectl -n database get cluster pg-platform -o jsonpath='{.status.currentPrimary}'); echo "$PG"
```

El nombre de la base de QEP sale de esta lista:

```bash
kubectl -n database exec "$PG" -c postgres -- psql -U postgres -l
```

```bash
DB=<base_de_qep>
```

```bash
(umask 077; kubectl -n database exec "$PG" -c postgres -- pg_dump -U postgres -Fc "$DB" > ~/qep-antes-del-corte.dump); echo "salida: $?"
```

```bash
ls -lh ~/qep-antes-del-corte.dump
```

**Esperado:** `salida: 0` y un tamaño razonable. Si no, no sigas.

## 4. Publicar

Lleva `develop` a `main` como lo haces siempre y sube `main`. El push dispara Build y luego Deploy, que levanta el pod nuevo.

Si Build falla, no se tocó la base: sube la versión vieja y termina ahí.

```bash
kubectl -n prod-qep-backend scale deployment/qep-backend --replicas=1
```

## 5. Vigilar el arranque

Espera a que termine la etapa Deploy. Antes de eso `rollout status` responde éxito sobre el Deployment viejo, que está en cero.
**La pipeline en verde tampoco prueba que el pod arrancó:** no lo espera.

La imagen tiene que ser distinta de la del paso 1. Queda guardada por si hay que reintentar:

```bash
kubectl -n prod-qep-backend get deployment/qep-backend -o jsonpath='{.spec.template.spec.containers[0].image}' | tee ~/qep-imagen-nueva.txt
```

```bash
kubectl -n prod-qep-backend rollout status deployment/qep-backend --timeout=10m
```

```bash
kubectl -n prod-qep-backend logs deployment/qep-backend --tail=200
```

Si el pod se reinicia, el error está en el contenedor anterior:

```bash
kubectl -n prod-qep-backend logs deployment/qep-backend --previous --tail=200
```

| Qué ves | Qué hacer |
| --- | --- |
| `successfully rolled out` y `Now listening on` | Sigue al paso 6 |
| Un error que dice `No se cambió nada: vuelve a subir la versión anterior` | Paso 8, caso A |
| Otro error de migración | Paso 8, caso B |
| Reinicios sin error de migración | Puede ser la sonda de 180 s: mira `kubectl -n prod-qep-backend describe pod -l app=qep-backend` |

## 6. Comprobar en la aplicación

Con un tenant que use Siigo:

- [ ] Entra y ve sus módulos.
- [ ] Abre un pedido facturado, con su número y estado.
- [ ] Descarga el PDF de una factura vieja.
- [ ] Ve el historial de tandas.
- [ ] La configuración de Siigo muestra su empresa y su conexión.

**Todavía no emitas una factura nueva:** después de la primera ya no se debe hacer rollback. Emite una sola, real, cuando todo lo
anterior esté bien, y confirma en Siigo que quedó una vez.

## 7. Frontend y cierre

1. Despliega el frontend después del backend. El de `main` funciona con el backend nuevo; el de `develop` no funciona con el viejo.
2. Avisa que ya se puede facturar.
3. Revisa los logs y las llamadas fallidas a la mañana siguiente.

Cambios que pueden notar los clientes: los servicios quedan como «no manejan inventario», y los tenants con Mayorista activo y sin
listas de precios reciben una «Lista base» de 0 %.

## 8. Rollback

En los dos casos, `main` sigue con el código nuevo: **no hagas otro push a `main`** hasta resolver la causa.

### Caso A: la guarda abortó

La base no cambió y basta con la imagen anterior. **Baja a cero primero:** si los dos pods conviven, el nuevo puede reiniciarse justo
cuando el viejo termina la tanda, pasar la guarda y migrar con el viejo ya atendiendo.

```bash
kubectl -n prod-qep-backend scale deployment/qep-backend --replicas=0
```

Repite hasta que responda `No resources found`:

```bash
kubectl -n prod-qep-backend get pods -l app=qep-backend
```

```bash
kubectl -n prod-qep-backend set image deployment/qep-backend qep-backend="$(cat ~/qep-imagen-anterior.txt)"
```

```bash
kubectl -n prod-qep-backend scale deployment/qep-backend --replicas=1
```

Con la versión anterior arriba:

- **Tandas a medias:** espera a que terminen. Si el apagado cortó un envío, el worker lo retoma sólo después de 12 minutos.
- **Facturas de un envío sin registrar:** el error sólo dice cuántas son. No reintentes hasta identificarlas y resolverlas.

**Reintentar sin otro push** (`main` ya tiene el código, así que la pipeline no se dispara sola): repite los pasos 2 y 3, pon la imagen
nueva y sigue en el paso 5.

```bash
kubectl -n prod-qep-backend set image deployment/qep-backend qep-backend="$(cat ~/qep-imagen-nueva.txt)"
```

```bash
kubectl -n prod-qep-backend scale deployment/qep-backend --replicas=1
```

### Caso B: la migración ya pasó y hay que volver

**Sólo si no se ha facturado con la versión nueva.** Los `Down` no lo revisan: si ya se facturó, se corrige hacia adelante.

Se usan los `Down` de las migraciones, desde este checkout en el mismo commit que subiste.

1. Baja el backend y espera a que no queden pods, como en el paso 2.
2. En una terminal de WSL, abre un túnel a la base y déjalo corriendo (`$PG` es el del paso 3):

   ```bash
   kubectl -n database port-forward "pod/$PG" 55432:5432
   ```
3. En PowerShell, pon la conexión sin que la contraseña se vea. Cambia la base y el usuario:

   ```powershell
   $s = Read-Host "Contraseña" -AsSecureString
   ```

   ```powershell
   $env:ConnectionStrings__QepDatabase = "Host=localhost;Port=55432;Database=<base_de_qep>;Username=<usuario>;Password=" + [Net.NetworkCredential]::new("", $s).Password
   ```
4. Mira hasta dónde llegó Invoicing:

   ```powershell
   dotnet ef migrations list --project src/Modules/Invoicing/Modules.Invoicing.Infrastructure --context InvoicingDbContext
   ```

   Si `InitialInvoicing` sale como `(Pending)`, falló un módulo anterior: **salta el primer comando del paso siguiente**, porque la
   aplicaría en vez de revertir.
5. Revierte **en este orden**. Si el primero falla, no corras el segundo:

   ```powershell
   dotnet ef database update InitialInvoicing --project src/Modules/Invoicing/Modules.Invoicing.Infrastructure --context InvoicingDbContext
   ```

   ```powershell
   dotnet ef database update AddTenantCompanyColors --project src/Modules/Tenancy/Modules.Tenancy.Infrastructure --context TenancyDbContext
   ```
6. Quita la conexión de la terminal y cierra el túnel:

   ```powershell
   Remove-Item Env:ConnectionStrings__QepDatabase; Remove-Variable s
   ```
7. Vuelve a la imagen anterior y súbela:

   ```bash
   kubectl -n prod-qep-backend set image deployment/qep-backend qep-backend="$(cat ~/qep-imagen-anterior.txt)"
   ```

   ```bash
   kubectl -n prod-qep-backend scale deployment/qep-backend --replicas=1
   ```
8. Si ya habías desplegado el frontend nuevo, vuelve también al anterior.

Quedan las tablas y columnas aditivas, los permisos `invoicing.*` y `invoicing.company_providers`, que la versión vieja no usa. Esas
dos siembras **no se repiten** en el siguiente intento. Si entre tanto alguien cambia la empresa o la conexión de Siigo, o crea o
edita un rol con permisos de Siigo, hay que revisar la asignación de esa empresa y los permisos de ese rol.

**Último recurso, el respaldo.** Restaurarlo pierde todo lo escrito después del corte. Se restaura en una base **nueva**, nunca
encima de la actual.

## Qué se ensayó

El 2026-12-21, en una base local con el esquema de `main` y datos de prueba (800 facturas, 5 tandas): la guarda aborta sin cambiar
nada; el despliegue pasa; los dos `Down` devuelven `siigo` y `tenancy.tenant_modules` idénticos; y el segundo despliegue pasa. No se
ensayó con datos reales ni contra el clúster.
