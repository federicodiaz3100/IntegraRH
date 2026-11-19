# Regla de pruebas: solo modo SIMULACIÓN para legajos

Cualquier prueba de ejecución de interfaces que involucre un legajo (empleado) debe usar el modo **SIMULACIÓN**. Nunca ejecutar en modo REAL para testeo.

- Una ejecución en SIMULACIÓN no entrega datos al destino. El dispatcher registra el envío como `SIMULADO` (`PaginationEngine.cs:282` y documentación §8).
- Antes de lanzar una prueba, confirmar en la configuración de la interfaz o del run que el modo es SIMULACIÓN.
- Si una prueba requiere comprobar la entrega real, detenerse y pedir confirmación explícita al usuario antes de ejecutar.
- Los workflows y agentes que ejecuten interfaces deben incluir esta regla en su prompt.

Recordatorio de efectos: SIMULACIÓN consulta las APIs de origen y puede modificar staging, estado de hash y checkpoint. No bloquea lecturas. Por eso la regla protege el destino, no el origen.
