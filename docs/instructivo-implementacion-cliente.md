# IntegraRH — Instructivo de implementación en cliente

**Versión:** 1.3
**Fecha original:** 08/10/2026. **Revisión:** 17/11/2026.
**Identidad:** Integra·RH — Integration Manager. Un producto de BlatoRH; nombres técnicos `IntegraRH` conservados.
**Destinatario:** proveedor/integrador que instala IntegraRH en el servidor del cliente.
**Objetivo:** dejar IntegraRH funcionando como Windows Service en el servidor del cliente, con
la base de datos **cifrada en reposo** y las credenciales provisionadas de forma segura.

> Este instructivo es la guía operativa paso a paso. El detalle técnico está en
> `database/README-cifrado.md` y el encuadre de seguridad en `docs/seguridad-cifrado.md`.

---

## Resumen del modelo (leer una vez)

- IntegraRH se entrega con la **salida completa de publicación del Engine** (`IntegraRH.Engine.exe`, configuración y recursos nativos), base SQLite preparada y Web opcional. No copiar únicamente el `.exe`.
- La base de datos se **cifra en reposo** con SQLCipher. La llave de cifrado se genera **en la
  máquina del cliente** en el primer arranque y queda protegida con DPAPI (atada a esa máquina).
- Las **credenciales no viajan dentro de la base**: se entregan aparte en un archivo cifrado
  (`secrets.enc`) que el primer arranque consume e inyecta, y luego borra.
- La UI web (`IntegraRH.Web`) es opcional para administración y monitoreo; comparte la misma base cifrada y también escribe en ella.

**Importante:** la instalación inicial y la primera provisión de credenciales se hacen **en la
máquina del cliente** (la llave de cifrado no se puede preparar desde la máquina del proveedor).

**Herramientas locales, no instaladores:** los batches versionados `subir-aislado.bat`, `subir-principal.bat`, `bajar-aislado.bat` y `bajar-principal.bat` son para desarrollo/demo en las rutas del repositorio. El aislado fija cifrado false y usa publicaciones existentes; el principal compila Debug. Ambos pueden iniciar el scheduler y ejecutar interfaces REAL. `tools/detener-instancia.ps1` identifica rutas locales concretas y su parada es forzada con confirmación; `-SoloConsultar`/`-WhatIf` no detienen. No administra Windows Services ni reemplaza la instalación, parada ordenada y recuperación del cliente descritas aquí.

---

## FASE A — En la máquina del PROVEEDOR (preparación)

### A.1. Configurar la integración (sin credenciales)

Preparar una base de entrega nueva con endpoints, interfaces, reconciliaciones y mappings, **sin staging, bitácoras, payloads ni PII de la demo**, y **con los campos de credenciales vacíos o con placeholders**
(Password, ApiKey, ApiSecret, ClientSecret, tokens, etc.). Las credenciales reales van en el
`secrets.enc`, no en la base entregada.

### A.2. Compilar el ejecutable self-contained

```powershell
dotnet publish src/IntegraRH.Engine/IntegraRH.Engine.csproj `
    -c Release -r win-x64 --self-contained -p:PublishSingleFile=true `
    -o publish\IntegraRH-cliente
```

El resultado incluye `IntegraRH.Engine.exe`, el schema canónico `schema_sqlite.sql` en la raíz,
y los binarios nativos de SQLCipher (`e_sqlcipher.dll`). Verificá que **NO** haya `e_sqlite3.dll`.

### A.3. Confirmar que el cifrado está activado

En el `appsettings.json` que se distribuye (NO el `.Development.json`), confirmá:

```json
{ "IntegraRH": { "CifradoEnReposo": true } }
```

`true` (o ausente) activa el bootstrap. Revisar también variables de entorno y overrides, no solo este archivo. **No entregar con cifrado efectivo `false`.** El modo Web `IntegraRH:Modo=Cliente` debe establecerse por separado; no activa cifrado ni aporta autenticación de usuarios.

Si se incluye la Web, restringir su acceso mediante infraestructura y ACL. Engine y Web deben usar la misma ruta absoluta de base y la misma clave; `key.dat` se busca en el directorio del binario de cada proceso. Realizar el primer bootstrap de forma secuencial, no simultáneamente desde dos procesos.

### A.4. Preparar la base del cliente (texto plano, sin credenciales)

Creá la base con el schema canónico (quedará en texto plano; el primer arranque la cifra):

```powershell
sqlite3.exe integrarh.db ".read schema_sqlite.sql"
```

Para una base antigua que contiene el nombre histórico corrupto de ventana horaria, el arranque incluye una migración específica a `HoraInicio`. Esto no repara cualquier diferencia de esquema: revisar las migraciones soportadas y respaldar antes de actualizar. No ejecutar este script sobre una base cifrada existente.

Cargá la configuración (endpoints, interfaces, mappings) **sin** las credenciales reales.

**F3 — separar esquema de configuración:** el bootstrap prepara la tabla de variables y columnas de políticas, pero no aplica automáticamente la configuración IF_LEGAJO. Las variables de interfaz, equivalencias, tratamientos de vacío y obligatorios deben prepararse y validarse para el entorno destino. La migración específica exige su baseline y captura local completa acreditada: no copiar filas de un ensayo atribuyéndoles un lote operativo. F3 se ensayó en copia y se aplicó exclusivamente al entorno aislado de demo el 17/11/2026, con hosts detenidos e interfaces inactivas. Ese despliegue no instala ni valida el entorno del cliente y no acredita UAT; cada instalación requiere su propia preparación y evidencia. Ver [registro de aplicación al aislado](documentacion-tecnica.md#384-aplicación-f3-al-entorno-aislado--17112026) e [IF_LEGAJO paso a paso](if-legajo-paso-a-paso.md).

### A.5. Generar el archivo de secrets (`secrets.enc`)

Armá un JSON plano indexado por `SistemaOrigen` con las credenciales reales, por ejemplo
`creds.json`:

```json
{
  "SAP_SF_SBX":     { "Password": "...", "ApiSecret": "..." },
  "GeoVictoria_CL": { "ClientSecret": "...", "params": { "RefreshToken": "..." } }
}
```

Generá el `secrets.enc` cifrado (requiere **PowerShell 7+**):

```powershell
.\tools\make-secrets.ps1 -InputJsonPath .\creds.json -OutputPath .\secrets.enc
# te pide una passphrase de forma interactiva (elegí una fuerte)
```

Guardá esa **passphrase** aparte: la vas a necesitar en el cliente y viaja por un **canal
separado** (no en un archivo junto al `secrets.enc`).

**Borrá `creds.json`** (texto plano con credenciales) una vez generado el `secrets.enc`.

### A.6. Armar el paquete de entrega

Reuní en una carpeta:
- Todos los archivos de publicación del Engine, incluidos nativos SQLCipher (y, si corresponde, publicación completa de Web).
- `integrarh.db` (texto plano, sin credenciales).
- `appsettings.json` (con `CifradoEnReposo: true`).
- `schema_sqlite.sql` (ya viene en la raíz del publish).
- Archivo cifrado `secrets.enc` por canal controlado; **passphrase por un canal diferente**, nunca junto al archivo.

No distribuir la carpeta de trabajo completa: `sandbox/`, capturas, inventarios, scripts históricos y publicaciones locales no constituyen un paquete de cliente. Que un script esté versionado no lo convierte en una migración aprobada para esa instalación.

---

## FASE B — En la máquina del CLIENTE (instalación)

### B.1. Copiar los archivos

Copiá el paquete al servidor del cliente, por ejemplo `C:\IntegraRH\`:
```
C:\IntegraRH\
  IntegraRH.Engine.exe
  integrarh.db                (texto plano, sin credenciales)
  appsettings.json
  schema_sqlite.sql
  ...                        (resto de la publicación, incluidos nativos)
```

El `secrets.enc` ponelo en una **ubicación efímera y controlable** (ej. un medio removible o
una carpeta temporal que vas a limpiar), NO junto al `.exe` de forma permanente.

### B.2. Exponer la passphrase de los secrets (antes del primer arranque)

En la máquina del cliente, en la sesión que va a correr el primer arranque:

```powershell
$env:INTEGRARH_SECRETS_PASSPHRASE = "la-passphrase-del-canal-separado"
# opcional, apuntar a la ubicación del secrets.enc:
$env:INTEGRARH_SECRETS_FILE = "D:\provision\secrets.enc"
```

> La cuenta que corre el servicio debe tener permiso de **borrado** sobre esa ubicación (el
> producto borra el `secrets.enc` tras inyectar). Si no puede borrarlo, emite un Warning y hay
> que borrarlo a mano de inmediato.

### B.3. Primer arranque (cifra la base + inyecta credenciales)

**Antes de arrancar:** verificar que la base de instalación no tenga interfaces activas capaces de enviar sin autorización. El arranque del Engine no se limita a cifrar: también inicia el scheduler. La habilitación funcional forma parte de la puesta en marcha autorizada.

Ejecutar una vez como consola para observar el bootstrap:

```powershell
cd C:\IntegraRH
.\IntegraRH.Engine.exe
```

En el log del primer arranque deberías ver:
1. "Primer arranque (sin key.dat): generando passphrase SQLCipher y protegiéndola con DPAPI."
2. "Migrando la base plana a SQLCipher…" → genera `key.dat` y deja `integrarh.db.plain.bak`.
3. "Provider SQLCipher activo (cipher_version=…)".
4. Inyección de credenciales desde `secrets.enc` → el archivo se borra.
5. "Schema SQLite verificado." → arranque normal.

Frená con Ctrl+C una vez confirmado.

### B.4. Verificar que la base quedó cifrada (prueba negativa)

```powershell
sqlite3.exe integrarh.db "SELECT count(*) FROM sqlite_master;"
```

Debe **fallar** con `file is not a database` (error 26). Si abre y devuelve un número, la base
quedó en texto plano y hay un problema — revisá que `CifradoEnReposo` sea `true`.

### B.5. Borrar el backup plano

La migración deja `.plain.bak` **sin cifrar y anterior a la inyección de secrets de ese arranque**. Puede contener datos o credenciales preexistentes. Tras validar cifrado y recuperación, eliminarlo conforme al procedimiento de custodia del cliente. El siguiente borrado es lógico, no garantiza destrucción física:

```powershell
Remove-Item C:\IntegraRH\integrarh.db.plain.bak -Force
```

### B.6. Instalar como Windows Service

```powershell
sc.exe create "IntegraRH Engine" binPath= "C:\IntegraRH\IntegraRH.Engine.exe" start= auto `
   DisplayName= "IntegraRH Integration Engine"
sc.exe start "IntegraRH Engine"
sc.exe query "IntegraRH Engine"
```

El servicio corre bajo la cuenta configurada (típicamente LocalSystem). DPAPI `LocalMachine`
funciona bajo esa cuenta en la misma máquina, con los permisos adecuados. No es aislamiento por usuario: restringir lectura/escritura de base, clave y logs mediante ACL.

> Si querés que el EventLog registre bajo el source "IntegraRH", el **instalador** (con
> privilegios de admin) debe crear ese source; si no existe, el servicio loguea igual por otros
> medios sin fallar.

---

## FASE C — Verificaciones post-instalación (recomendadas)

Son pruebas a realizar en el entorno autorizado, **no ejecutadas durante esta revisión documental**. Validar primero acceso, base/clave y configuración; los ensayos funcionales pueden consultar y modificar sistemas externos. SIMULACIÓN bloquea outbound y modifica estado local; desde F2.5 solo procesa cola del lote actual. En REAL, revisar también pendientes anteriores del mismo endpoint.

- **Portabilidad bloqueada:** copiá `integrarh.db` + `key.dat` a otra máquina e intentá
  abrirlos; debe fallar al desproteger la clave por DPAPI. No cubre la extracción previa de la passphrase desde el equipo original.
- **Concurrencia:** si usás la UI web, verificá que Engine y Web, ambos con lecturas y escrituras, conviven sin "database is locked" durante el ensayo.
- **Funcional:** revisá en los logs / UI que las interfaces ejecutan y procesan datos.

---

## Respaldo y recuperación

- **Backup consistente:** detener Engine y Web, cerrar conexiones y verificar el cierre WAL; alternativamente usar backup SQLite validado. No copiar DB y sidecars durante escrituras como si fuera una instantánea atómica.
- Resguardar base cifrada y `key.dat` con ACL y probar restauración en la misma instalación, con procesos detenidos. Si existen sidecars de una interrupción, preservar el conjunto hasta resolver la recuperación.
- **Otra máquina:** copiar DB + key.dat no basta con DPAPI LocalMachine; definir y ensayar un procedimiento de migración antes de depender de esa recuperación.
- **Pérdida de clave:** reinyectar credenciales no recupera la base cifrada. Reprovisionar significa crear otra instalación/base y no restaura los datos antiguos.

---

## Cambios de configuración posteriores

Para cambiar configuración (endpoints, interfaces, mappings) en un cliente ya instalado, el
camino recomendado es hacer el ajuste en el entorno de **desarrollo** del proveedor y entregar
un paquete actualizado, o cargar los cambios en la máquina del cliente por los mecanismos
previstos. Las credenciales nuevas se entregan en un `secrets.enc` nuevo (se vuelve a provisionar
como en B.2–B.3).

Para actualizar código, registrar la versión y entregar la publicación completa con dependencias y manifiestos; un build exitoso no actualiza los binarios instalados. Respaldar consistentemente y ensayar cambios de esquema/configuración con recuperación prevista antes de aplicarlos. No sobrescribir una base operativa con la base de demo. La compilación y pruebas de desarrollo no sustituyen las verificaciones post-instalación ni la aceptación funcional autorizada.

---

## Checklist rápida

**Proveedor:**
- [ ] Configuración de entrega sin credenciales, PII ni cola de demo; activación revisada.
- [ ] Variables, equivalencias y políticas F3 preparadas/validadas si se utilizan; esquema y migración de configuración diferenciados.
- [ ] Paquete/versiones identificados, sin scripts históricos ni capturas; procedimiento de actualización y recuperación acordado.
- [ ] `dotnet publish` self-contained; verificado `e_sqlcipher.dll` presente, `e_sqlite3.dll` ausente.
- [ ] `appsettings.json` con `CifradoEnReposo: true`.
- [ ] `secrets.enc` generado con `make-secrets.ps1`; `creds.json` borrado.
- [ ] Passphrase guardada para enviar por canal separado.

**Cliente:**
- [ ] Archivos copiados; `secrets.enc` en ubicación efímera con permiso de borrado.
- [ ] `INTEGRARH_SECRETS_PASSPHRASE` expuesta antes del primer arranque.
- [ ] Primer arranque OK (log muestra migración + cifrado + inyección de secrets).
- [ ] Prueba negativa: `sqlite3.exe` NO abre la base cifrada.
- [ ] `integrarh.db.plain.bak` borrado.
- [ ] Servicio instalado y arrancado (`sc.exe create` / `sc.exe start`).
- [ ] Respaldo consistente y `key.dat` resguardados; restauración probada y dependencia de máquina documentada.
- [ ] Web en modo Cliente, cifrado efectivo y acceso de red/ACL verificados, si se incluye.
