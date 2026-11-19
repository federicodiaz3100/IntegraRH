# IntegraRH — Cifrado y protección de datos

**Versión del documento:** 1.1
**Diseño original:** 07/10/2026. **Revisión:** 12/11/2026.
**Estado:** SQLCipher, DPAPI y provisión implementados; activación y seguridad operativa dependen de la instalación.
**Identidad:** Integra·RH — Integration Manager. Un producto de BlatoRH; identificadores técnicos `IntegraRH` conservados.
**Alcance:** Cifrado de la base de datos en reposo, gestión de llaves y provisión de credenciales

---

## 1. Propósito

IntegraRH se distribuye como Engine Windows Service y Web opcional que el cliente
instala en su propio servidor. Ese servicio orquesta integraciones de APIs a partir de
una base SQLite de configuración (`integrarh.db`), que contiene:

- **Credenciales de acceso** a sistemas externos (usuarios, contraseñas, API keys,
  client secrets, tokens OAuth, passphrases de certificados).
- **Datos personales de empleados** extraídos de las APIs (nombres, documentos,
  correos, datos de liquidación de haberes), almacenados en las tablas de staging.
- **Payloads de salida** con esos mismos datos, en la cola de outbound.

El riesgo que motivó el diseño era la base en texto plano. Hoy el bootstrap SQLCipher está implementado y se ejecuta con `IntegraRH:CifradoEnReposo=true` (default). Si se configura `false`, se usa texto plano; `AppMode=Cliente` no activa el cifrado por sí mismo. `subir-aislado.bat` usa explícitamente `false` para pruebas: no es un modelo de seguridad para distribución.

### Obligación de fondo

El sistema maneja datos personales de empleados y datos de haberes. En Argentina esto
implica obligaciones de protección de datos (Ley 25.326). El cumplimiento legal es
responsabilidad de un asesor de compliance; lo que este desarrollo aporta es el
**habilitador técnico** (cifrado en reposo) que hace posible ese cumplimiento, no el
cumplimiento en sí.

---

## 2. Objetivo de la protección

Que `integrarh.db` quede **cifrada en reposo** en la máquina del cliente, de forma que:

1. Abrir el archivo `.db` **sin la clave** no revele credenciales ni datos personales. Una herramienta compatible con SQLCipher y con acceso a la clave sí puede leerlo.
2. Una copia del `.db`, incluso con `key.dat`, no sea directamente utilizable en **otra máquina** mediante DPAPI. Esta protección supone que la passphrase no fue extraída ni expuesta.
3. El Engine y la Web sigan funcionando de forma **transparente**, sin exponer la llave
   ni pedir intervención manual en cada arranque.
4. El archivo de base que el proveedor **entrega** al cliente **no contenga credenciales
   en texto plano** durante el transporte.

---

## 3. Decisiones de diseño (y por qué)

| Decisión | Elección | Motivo |
|---|---|---|
| Mecanismo de cifrado | **SQLCipher** (base completa) | Cifra TODO el archivo: credenciales + datos personales + outbound de una vez. El cifrado por campos solo protegería credenciales y dejaría los datos personales de staging en texto plano. |
| Protección de la llave | **DPAPI, scope LocalMachine** | La passphrase de SQLCipher se protege con una clave derivada de la máquina del cliente. No queda en texto plano en ningún config. Scope LocalMachine (no CurrentUser) para que funcione estable bajo cuenta de servicio. |
| Dónde se genera la llave | **En la máquina del cliente, primer arranque** | DPAPI LocalMachine solo descifra en la misma máquina donde cifró. Si la llave se generara en la máquina del proveedor, el cliente no podría abrir la base. |
| Carga de credenciales | **Camino 2: archivo de secrets cifrado** | El `.db` entregado NO lleva credenciales. Estas viajan en un archivo de secrets cifrado aparte, se inyectan en el primer arranque en la máquina del cliente, y el archivo se borra. |
| Compilación | **En la máquina del proveedor** | El `.exe` self-contained es portable; no requiere compilar en el cliente. La máquina de compilación no queda atada al ejecutable. |

### Por qué NO cifrado de campos

El cifrado de columnas individuales (ej. solo `Password`, `ApiSecret`) se descartó porque:
- Solo protege credenciales; deja los **datos personales** de `Staging_GenericData` y
  `Outbound_PayloadQueue` en texto plano, que es el mayor volumen y el núcleo de la
  obligación de compliance.
- Requeriría una clave para descifrar los campos: si es compartida (compilada en el
  `.exe`), cualquiera con el ejecutable la obtiene (ofusca, no protege). SQLCipher con
  DPAPI evita ese problema.

---

## 4. Capas del proceso

```
CAPA 1 — SQLCipher: base cifrada mediante una passphrase.
         Engine y Web abren conexiones con esa clave.

CAPA 2 — DPAPI LocalMachine: passphrase protegida en key.dat.
         La protección depende de la máquina y de las ACL.

CAPA 3 — Provisión: secrets cifrados por un canal separado.
         Se inyectan en la base cifrada y se eliminan lógicamente.
```

### Capa 1 — Cifrado de almacenamiento (SQLCipher)

- SQLCipher cifra el archivo `.db` completo con AES. La aplicación abre la conexión
  pasando la passphrase (vía `Password=` en el connection string, con el bundle
  SQLCipher de `Microsoft.Data.Sqlite`).
- El bootstrap compartido se aplica al **Engine**, la **Web** y las utilidades CLI del Engine que abren la base, como `autoconfig` y `fields`.
- Verificación: la app lee y escribe normalmente; `sqlite3.exe` estándar **no puede**
  abrir el `.db`.

### Capa 2 — Gestión de la llave (DPAPI LocalMachine)

- **Primer arranque:** se genera una passphrase aleatoria fuerte, se protege con
  `ProtectedData.Protect(..., DataProtectionScope.LocalMachine)` y se guarda cifrada en
  un archivo `key.dat` en `AppContext.BaseDirectory` de cada proceso. Si Engine y Web están en carpetas distintas y comparten base, deben disponer de la misma clave protegida; no generar dos claves independientes.
- **Arranques siguientes:** se lee `key.dat`, se descifra con DPAPI, y se usa para abrir
  la base.
- La passphrase **nunca** se escribe en texto plano ni en `appsettings` ni en logs.
- Como DPAPI LocalMachine deriva la clave de la máquina, `key.dat` **solo sirve en esa
  máquina**. Mover `key.dat` + `.db` a otro equipo no permite leer la base.

### Capa 3 — Provisión de credenciales (Camino 2)

Flujo de entrega e instalación:

1. **En desarrollo (proveedor):** se configura todo (endpoints, interfaces, mappings) en
   la base. Los campos de credenciales quedan **vacíos o con placeholders**.
2. **Entrega al cliente:** se envían la publicación completa (ejecutable, configuración y recursos nativos) y el `.db` **sin credenciales ni PII**; por un **canal seguro separado**, un **archivo de secrets
   cifrado** (`secrets.enc` / `secrets.json` cifrado) con las credenciales reales por
   sistema. La passphrase viaja por otro canal, separada también del archivo cifrado.
3. **Primer arranque en la máquina del cliente:**
   1. Genera la passphrase de SQLCipher → la protege con DPAPI → la guarda en `key.dat`.
   2. Cifra la base (que venía en texto plano, sin credenciales).
   3. Lee el archivo de secrets, lo descifra, e **inyecta** las credenciales en la base
      ya cifrada.
   4. **Elimina lógicamente** el archivo tras la inyección. Se limpian buffers criptográficos, pero no se garantiza eliminar toda copia de secretos de la memoria administrada.
4. **Arranques siguientes:** `key.dat` ya existe, la base ya está cifrada, no hay archivo
   de secrets → arranque normal transparente.

Formato del archivo de secrets (ejemplo conceptual):

```json
{
  "SAP_SF_SBX":   { "Password": "..." },
  "GeoVictoria_CL": { "ClientSecret": "..." }
}
```

Este JSON va **cifrado** con una passphrase que el proveedor transmite por canal
separado. Se consume y elimina lógicamente tras una inyección exitosa. No implica borrado físico en SSD ni de copias anteriores.

---

## 5. Orden de arranque (primer arranque en cliente)

El orden es crítico y debe respetarse:

```
1. Con CifradoEnReposo=true, inicializar SQLCipher.
2. Sin key.dat: exigir base plana con schema; generar clave DPAPI y migrar (deja .plain.bak).
   Base ausente, sin schema o cifrada sin clave válida: error fatal.
   Con key.dat: desproteger y abrir base cifrada. Una base plana restaurada se rechaza.
3. Verificar cipher_version y lectura negativa sin passphrase; activar/verificar WAL.
4. Si existe secrets.enc: descifrar, inyectar y eliminar lógicamente.
5. Operación normal. El Engine puede comenzar a ejecutar interfaces activas.
```

---

## 6. Encuadre de seguridad

### Qué protege este diseño

- **Base copiada sin la passphrase:** ilegible. Copiar también `key.dat` no permite desprotegerlo directamente por DPAPI en otra máquina; no cubre la extracción previa de la clave.
- **Inspección del `.db` en disco:** sin la passphrase, el archivo es ruido cifrado.
- **Credenciales en el transporte de entrega:** el `.db` entregado no las contiene;
  viajan cifradas y aparte.
- **Credenciales y datos personales en reposo:** cifrados dentro de la base en la máquina
  del cliente.

### Qué NO protege (modelo de amenaza aceptado)

- **Acceso local al material de clave:** DPAPI LocalMachine no aísla por usuario. Usuarios con permisos suficientes sobre `key.dat` en el equipo pueden desprotegerlo; las ACL son esenciales. Un administrador local también puede acceder a memoria y archivos. No afirmar protección frente a ese actor.
- **Datos en memoria durante la ejecución:** mientras el servicio corre, los datos se
  manipulan descifrados en RAM (necesario para operar). El cifrado es "en reposo", no
  "en uso".
- **Seguridad del canal de transporte del archivo de secrets:** depende del medio que
  elija el proveedor (responsabilidad operativa, no técnica del producto).

### Controles complementarios y límites vigentes

- **Logs y exportaciones:** el dispatcher de simulación registra JSON completo; respuestas/errores también pueden incluir PII. SQLCipher no cifra estos archivos externos. Aplicar acceso restringido, retención y revisión de contenido.
- **Retención / purga:** implementada para histórico y archivos de salida; configurar y verificar sus exclusiones. No equivale a un borrado físico garantizado.
- **Transporte:** configurar HTTPS y validar certificados y endpoints. El producto admite `http(s)` y no impone HTTPS universalmente. En SQL Server, `Encrypt` y `TrustServerCertificate` son configurables; el valor predeterminado de este último es `True`, por lo que debe revisarse la validación del certificado en cliente.
- **Autenticación Web:** no está implementada como identidad propia de usuarios. Exponerla requiere protección de infraestructura; modo Cliente no reemplaza autorización.
- **Simulación:** evita entregas outbound, pero consulta APIs y modifica datos locales, hash/checkpoint; no es un entorno de solo lectura ni una frontera de aislamiento.

---

## 7. Modelo de distribución (resumen)

```
[Proveedor — máquina de desarrollo]
  • Configura endpoints/interfaces/mappings en la base (sin credenciales).
  • Compila el .exe self-contained (dotnet publish -r win-x64 --self-contained).
  • Prepara el archivo de secrets cifrado con las credenciales reales.

        │  entrega: publicación completa + .db sin credenciales ni PII
        │  archivo secrets.enc; passphrase por otro canal
        ▼

[Cliente — servidor on-premise]
  • Instala el Windows Service.
  • Primer arranque: genera llave DPAPI → cifra base → inyecta secrets → borra secrets.
  • Operación: el servicio abre la base cifrada de forma transparente en cada arranque.

[Cambios de configuración posteriores]
  • Se hacen en desarrollo y se entrega un nuevo paquete,
    o se cargan en la máquina del cliente por los mecanismos previstos.
```

**Nota operativa:** por el modelo de llave por máquina, la instalación/provisión inicial
de credenciales debe hacerse **en la máquina del cliente** (no se puede preparar un `.db`
cifrado y listo desde la máquina del proveedor, porque la llave no sería válida en destino).

---

## 8. Alcance de la implementación (3 bloques)

| Bloque | Contenido | Verificación |
|---|---|---|
| **1 — SQLCipher** | Paquete y connection string con clave integrados; apertura cifrada desde Engine, Web y CLI. | La app lee/escribe; `sqlite3.exe` NO abre el `.db`. |
| **2 — Llave DPAPI** | Generación de passphrase en primer arranque, protección DPAPI LocalMachine, `key.dat`, resolución en arranques siguientes. Integrado a Engine y Web. | Arranca bajo cuenta de servicio; mover `.db`+`key.dat` a otra máquina lo vuelve ilegible. |
| **3 — Secrets + migración** | Archivo de secrets cifrado → inyección → borrado. Migración de la base real actual (texto plano → cifrada) con **backup previo** (`.plain.bak`). | Datos intactos (conteos de Config_*, Staging_*, Log_*); base queda cifrada. Ingesta end-to-end sobre base cifrada. |

### Precauciones operativas

- **Backup consistente:** detener Engine y Web y cerrar conexiones, o usar un mecanismo SQLite validado. Copiar DB y WAL durante escrituras no garantiza coherencia.
- Resguardar base cifrada y `key.dat` con ACL; probar restauración en la instalación correspondiente. Con DPAPI actual, copiarlos a otra máquina no ofrece recuperación portable.
- Perder la clave no se remedia inyectando secrets de nuevo. Reprovisionar una base nueva no recupera los datos anteriores.
- `.plain.bak` contiene la base previa a la inyección del primer arranque, sin cifrar; puede incluir PII o secretos previos. Su eliminación requiere el procedimiento de custodia y borrado del cliente.
- Mantener todos los recursos nativos de la publicación y una base de distribución sin PII ni pendientes de demo.
- `.gitignore` ya excluye `*.db`, `*.bak`, `key.dat`, `secrets.*`, `*.p12`, `*.pfx`:
  ninguna credencial ni llave debe entrar al repositorio.

### Riesgos técnicos conocidos

- Binarios nativos de SQLCipher vs. SQLite estándar: posible fricción con el bundle
  (`e_sqlite3.dll` ↔ `e_sqlcipher`).
- Comportamiento de DPAPI bajo cuenta de servicio: validar en condiciones reales.
- El bootstrap actual omite `Cache=Shared` y usa WAL. Verificar concurrencia y restauración en cada instalación.
- Los ensayos de esta sección son criterios de aceptación, no pruebas ejecutadas durante la revisión documental del 12/11/2026.

---

## 9. Decisiones confirmadas con el usuario

- Cifrado: **SQLCipher base completa** (no cifrado de campos). ✔
- Cuenta del servicio: **Windows Service** (DPAPI LocalMachine aplica en LocalSystem o
  cuenta dedicada). ✔
- Portabilidad: base **atada a la máquina** del cliente (aceptado como más seguro). ✔
- Carga de credenciales: **Camino 2** (archivo de secrets cifrado, provisión en primer
  arranque). ✔
- Modelo de amenaza: protege contra copia a otra máquina; **no** contra admin de la
  propia máquina (inherente a DPAPI). ✔
- Alcance de la sesión: **los 3 bloques** completos. ✔
