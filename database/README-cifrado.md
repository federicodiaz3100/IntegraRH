# IntegraRH — Cifrado en reposo (SQLCipher + DPAPI): guía operativa

**Revisión:** 12/11/2026. Integra·RH — Integration Manager, producto de BlatoRH. Identificadores `IntegraRH` conservados.

**Condición:** `IntegraRH:CifradoEnReposo=true` efectivo en Engine y Web. El modo Web Cliente es independiente. Las verificaciones aquí propuestas no se ejecutaron durante esta revisión documental.

Esta guía resume el procedimiento de **provisión, instalación y operación** de una base IntegraRH cifrada con SQLCipher. Complementa [seguridad-cifrado.md](../docs/seguridad-cifrado.md) y [documentacion-tecnica.md](../docs/documentacion-tecnica.md). No reabre decisiones: SQLCipher base completa, passphrase aleatoria
protegida con DPAPI `LocalMachine` en `key.dat`, y provisión de credenciales por **Camino 2** (base
entregada sin credenciales + archivo `secrets.enc` consumido una sola vez en el primer arranque).

## Modelo de amenaza (resumen)

El cifrado protege contra la **copia de la base a otra máquina**: la passphrase vive en `key.dat`,
protegido con DPAPI en scope `LocalMachine`, por lo que solo se puede descifrar en la **misma máquina**
que lo generó. LocalMachine **no aísla por usuario**: proteger `key.dat` mediante ACL. No protege frente al administrador local ni frente a acceso autorizado a clave/memoria. Logs y exportaciones quedan fuera del cifrado de la base.

## 1. Crear la base de un cliente (schema canónico)

La base **nace en texto plano** con el schema canónico y el primer arranque la cifra en destino (ver
§3). El único schema canónico es `schema_sqlite.sql`, que el build deposita en la **raíz** de la salida
(junto a `IntegraRH.Engine.exe` y a la base), de modo que el comando operativo funciona **sin ruta**:

```
sqlite3.exe integrarh.db ".read schema_sqlite.sql"
```

Ejecutarlo únicamente al preparar una **base nueva** en el directorio de instalación, no sobre una base cifrada existente. Crea las tablas e índices del paquete. El `.csproj` publica `src/IntegraRH.Data/Migrations/schema_sqlite.sql`; `database/schema_sqlite.sql` es otra fuente de desarrollo que debe mantenerse alineada. No sustituir el schema publicado por semillas históricas.

Preparar configuración sin credenciales, PII ni cola de demo y controlar la activación de interfaces antes de arrancar: el Engine puede comenzar a ejecutarlas.

> La máquina del cliente **no** tiene la carpeta `database/`: el schema canónico viaja en la raíz de la
> salida publicada.

## 2. Generar el archivo de secrets (`secrets.enc`)

Las credenciales (claves, secrets, tokens) **no** se entregan dentro de la base: se empaquetan aparte
en un `secrets.enc` cifrado que el proveedor produce con `tools/make-secrets.ps1` y que el primer
arranque consume y borra.

### 2.1. Preparar las credenciales

Armá un JSON **plano** indexado por `SistemaOrigen`, por ejemplo `creds.json`:

```json
{
  "SAP_SF_SBX":     { "Password": "...", "ApiSecret": "..." },
  "GeoVictoria_CL": { "ClientSecret": "...", "params": { "RefreshToken": "..." } }
}
```

Las claves de primer nivel mapean a columnas de `Config_Authentication` (`Password`, `ApiSecret`,
`ApiKey`, `Username`, `ClientId`, `ClientSecret`→`ApiSecret`, `CompanyId`, `OAuthGrantType`,
`AuthURL`, `MetodoHTTP`, `JSON_Path_Token`). El sub-objeto `params` mapea a filas de
`Config_AuthParams`. Un sistema del secrets que **no exista** en la base se omite con Warning (no es
fatal).

### 2.2. Generar el archivo cifrado

Generá el `secrets.enc` (requiere **PowerShell 7+ / .NET 6+** por `AesGcm`):

```powershell
.\tools\make-secrets.ps1 -InputJsonPath .\creds.json -OutputPath .\secrets.enc
# pide la passphrase de forma interactiva (o pasala con -Passphrase)
```

El formato es `IRSEC1` (AES-256-GCM, clave derivada con PBKDF2-HMAC-SHA256, 200.000 iteraciones).
La **passphrase del secrets** NO se guarda en ningún lado ni va a `appsettings`: viaja por un canal
**separado** hacia el operador que instala.

### 2.3. Preparar el primer arranque

En la máquina del cliente, antes del primer arranque, exponé la passphrase y (opcional) la ruta:

```powershell
$env:INTEGRARH_SECRETS_PASSPHRASE = "la-passphrase-del-canal-separado"
# opcional: apuntar a una ubicación efímera (ver §5)
$env:INTEGRARH_SECRETS_FILE = "D:\provision\secrets.enc"
```

## 3. Cómo nace una base cifrada (plana → estado B → cifrada en destino)

El primer arranque (sin `key.dat`) ejecuta el **orden canónico**:

1. Sondea el estado de la base (`.db`):
   - **A — no existe**: fatal, pedí correr `schema_sqlite.sql` (§1).
   - **C — existe pero sin schema** (faltan las tablas `Config_*`): fatal, pedí correr el schema (§1).
   - **D — ya cifrada pero sin `key.dat`** válido en esta máquina: fatal (restaurá el `key.dat` o
     reprovisioná).
   - **B — plana con las tablas `Config_*`**: continúa.
2. Genera una passphrase aleatoria, la protege con DPAPI `LocalMachine` y la guarda en `key.dat`.
3. **Migra** la base plana a cifrada con `sqlcipher_export` dejando un backup `integrarh.db.plain.bak`.
4. Verifica el cifrado con **dos gates**: provider SQLCipher activo (`cipher_version`) y **prueba
   negativa** (reabrir sin passphrase debe fallar con error 26 `SQLITE_NOTADB`).
5. Fuerza/verifica WAL.
6. Si hay `secrets.enc`, lo descifra, inyecta las credenciales y **borra** el archivo.

Arranques siguientes (ya existe `key.dat`): abre la base cifrada con la passphrase resuelta por DPAPI,
revalida los gates y procesa `secrets.enc` solo si existe. **No** re-cifra ni regenera la llave.

## 4. Backup y restore

- **Backup consistente:** detener Engine y Web, cerrar conexiones y completar/verificar el cierre WAL antes de copiar la base; alternativamente, usar un mecanismo SQLite de backup validado. No copiar DB y sidecars mientras se escribe como si fueran una instantánea atómica. Si quedan sidecars tras una interrupción, preservar el conjunto y resolver su recuperación antes de restaurar; no descartarlos arbitrariamente.
- Resguardar base cifrada y `key.dat` con ACL. Este archivo se busca en `AppContext.BaseDirectory` de cada proceso; ambos necesitan la misma clave al compartir base.
- **Restore en la misma instalación:** restaurar el respaldo consistente con procesos detenidos y clave original; verificar lectura y configuración antes de reactivar. Base + `key.dat` **no ofrecen portabilidad a otro equipo** con DPAPI actual.
- **Restore de una base PLANA sobre una instalación cifrada**: si restaurás por error un `.db` en
  texto plano teniendo `key.dat`, el arranque es **fatal** con un mensaje accionable ("se restauró una
  base en TEXTO PLANO…"); restaurá el `.db` cifrado correcto o reprovisioná.
- `integrarh.db.plain.bak` es **texto plano**, anterior a la inyección de secrets de ese arranque; puede contener PII o credenciales anteriores. Custodiarlo y eliminarlo según el procedimiento acordado tras validar cifrado y recuperación. `.gitignore` no lo protege en disco; borrado lógico no garantiza destrucción física.

## 5. Pérdida de `key.dat` (reprovisión, no recuperación)

El `key.dat` protege la **única** passphrase de la base. Si se pierde (o se corrompe, o se copió de otra
máquina), **no hay recuperación**: la base cifrada ya no se puede abrir en esta máquina. El procedimiento
es **reprovisionar**:

1. Crear una base nueva con el schema canónico (§1).
2. Volver a cargar la configuración y, si corresponde, un `secrets.enc` nuevo (§2).
3. Dejar que el primer arranque genere un `key.dat` nuevo y cifre la base.

Una base nueva no recupera los datos cifrados de la anterior. Reinyectar credenciales tampoco recupera la clave SQLCipher perdida. Por eso `key.dat` forma parte del respaldo, junto con la dependencia de la máquina original (§4).

## 6. Ubicación efímera del `secrets.enc` y permiso de borrado

El `secrets.enc`, una vez descifrado en memoria, contiene credenciales **en claro**. El producto lo
borra con `File.Delete` tras inyectar, pero ese borrado es **lógico** (no garantiza borrado físico en
NTFS/SSD). Por eso, la recomendación operativa:

- Apuntá `INTEGRARH_SECRETS_FILE` a una **ubicación efímera y controlable por el operador**: un volumen
  cifrado, una carpeta temporal que el operador limpia, o un medio removible.
- La **cuenta de servicio** que corre IntegraRH debe tener permiso de **borrado** en esa ubicación (si
  no puede borrar el archivo tras inyectar, el producto emite un Warning llamativo y hay que borrarlo a
  mano de inmediato).
- La passphrase del secrets va **solo** por variable de entorno (`INTEGRARH_SECRETS_PASSPHRASE`), nunca
  en `appsettings`.

## 7. Verificaciones manuales

Estas verificaciones **no** están automatizadas (dependen de DPAPI LocalMachine y permisos efectivos y de ejecutar
dos procesos reales a la vez). Hay que correrlas a mano al validar una instalación:

- **Portabilidad bloqueada (verif. 9):** copiá `integrarh.db` + `key.dat` a **otra** máquina (o VM) e
  intentá arrancar. Debe fallar al desproteger el `key.dat` (DPAPI no cruza máquinas), con un `Critical`
  en el log. Esta prueba cubre la protección DPAPI de la copia, no la extracción previa de la passphrase en el equipo original.
- **Cuenta de servicio (verif. 10):** instalá como Windows Service corriendo bajo la cuenta de servicio
  real (p. ej. LocalSystem) y verificá que el primer arranque **genera** `key.dat` y arranca (DPAPI
  `LocalMachine` funciona bajo esa cuenta). El source de EventLog "IntegraRH" lo crea el **instalador**
  (con privilegios de admin), no el proceso en runtime; si no existe, el arranque cae a logging por
  consola sin ser fatal.
- **Concurrencia Engine + Web (verif. 20):** ambos procesos leen y escriben. Ensayá concurrencia autorizada sobre la misma base cifrada y verificá ausencia de "database is locked" durante la prueba. WAL coordina accesos, pero mantiene un solo escritor y no garantiza ausencia de bloqueos ante toda carga; el bootstrap omite `Cache=Shared`.

## 8. Prueba negativa rápida (base realmente cifrada)

Para confirmar que la base quedó cifrada, un `sqlite3.exe` estándar (sin SQLCipher) **no** debe poder
abrirla:

```
sqlite3.exe integrarh.db "SELECT count(*) FROM sqlite_master;"
```

Debe fallar con `file is not a database` (equivale al error 26 `SQLITE_NOTADB`). Si **abre** y devuelve
un conteo, la base está en texto plano y hay un problema de cifrado.
