# Ejecución de comandos en PowerShell (Windows)

Regla para todos los agentes y pasos de workflow en este proyecto. Evita fallos de la herramienta `execute_pwsh` (salida corrupta, comando repetido, `Exit Code: -1`).

## Qué hacer

1. **Lógica compleja en archivo `.ps1`.** Si el comando tiene SQL, varias comillas, `$()`, bucles o más de una o dos instrucciones, escríbelo con `fs_write` en `$env:TEMP` y ejecútalo con:
   `powershell -NoProfile -ExecutionPolicy Bypass -File "<ruta>"`
2. **Salida a archivo y lectura con `read_file`.** Redirige la salida de cada comando a un archivo temporal (`> "$env:TEMP\resultado.txt"`) y léelo después. No dependas de la salida que devuelve la terminal.
3. **sqlite3 en modo lista o CSV.** Usa `-list` o `-csv`. No uses `-header` con modo tabla: genera caracteres de caja y líneas anchas que se cortan.
4. **Rutas con espacios.** Pon la ruta del ejecutable entre comillas y usa el operador `&` solo al inicio de la instrucción.
5. **Una acción por comando.** No encadenes con `;` más de dos instrucciones. Cada paso importante va en su propio comando, con su verificación.
6. **Limpieza.** Borra los archivos temporales que creaste al terminar (`Remove-Item` sobre `$env:TEMP`).

## Qué no hacer

- No reenvíes el mismo comando largo tras un fallo sin cambiarlo.
- No pegues SQL con comillas anidadas en la línea de comando. Usa un archivo `.sql` con `.read` o un `.ps1`.
- No dejes que un fallo se repita: tras **dos fallos seguidos** del mismo tipo, detente, reporta el error y la última salida útil, y pide instrucciones.

## Verificación antes de avanzar

Confirma el resultado leyendo el archivo de salida. Si la terminal no devuelve nada, no asumas que la acción se ejecutó: repórtalo como pendiente y no sigas con pasos que dependan de ella.
