# SPEC 08 — Worker de notificaciones

> **Status:** implementado
> **Depends on:** SPEC 03, SPEC 04, SPEC 06, SPEC 07
> **Date:** 2026-12-26
> **Objective:** Añadir un `NotificationWorker` que ejecute periódicamente el procesamiento de notificaciones pendientes, con independencia de las peticiones HTTP y sin detenerse ante una caída de PostgreSQL.

## Alcance

**Dentro:**

- `NotificationWorker`, un `BackgroundService` que controla cuándo se ejecuta cada ciclo.
- Contrato `INotificationProcessor` entre el worker y el procesamiento.
- `NotificationProcessor` provisional: consulta si hay pendientes, sin procesarlas ni modificarlas.
- Opción `PollingIntervalSeconds` (30 por defecto) en `NotificationProcessing`, validada al arrancar.
- Método de registro `AddNotificationProcessing`, usado en `Program.cs`.
- Tests xUnit del worker, del processor provisional y de la validación.
- Actualización de `CLAUDE.md`.

**Fuera de alcance (para futuras specs):**

- Procesamiento real: selección por lotes, `AssignSender`, `StartProcessing`, envío y cambios de estado.
- Política de reintentos de cada notificación y límite de tiempo del envío.
- Recuperación de notificaciones atascadas en `Processing`.
- Bloqueo o token de concurrencia entre varias instancias, o entre el worker y la cancelación.
- Aviso en el log cuando falta `Sender`.
- Espera creciente entre reintentos y health checks.

## Modelo de datos

```csharp
namespace NotificationDispatcher.Processing;

public interface INotificationProcessor
{
    // true: procesó al menos una notificación. false: no había trabajo.
    Task<bool> ProcessPendingAsync(CancellationToken cancellationToken);
}

public class NotificationProcessor(
    AppDbContext dbContext,
    IOptions<NotificationProcessingOptions> options,
    TimeProvider timeProvider,
    ILogger<NotificationProcessor> logger) : INotificationProcessor;

public class NotificationWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<NotificationProcessingOptions> options,
    TimeProvider timeProvider,
    ILogger<NotificationWorker> logger) : BackgroundService;

public static class NotificationProcessingExtensions
{
    public static IServiceCollection AddNotificationProcessing(
        this IServiceCollection services, IConfiguration configuration);
}
```

```csharp
// NotificationProcessingOptions — añadido
public int PollingIntervalSeconds { get; set; } = 30;
public TimeSpan PollingInterval => TimeSpan.FromSeconds(PollingIntervalSeconds);
```

En `appsettings.json`, la sección `NotificationProcessing` añade `"PollingIntervalSeconds": 30`.

No hay cambios en la entidad ni en la base de datos.

### Ciclo del worker

| Resultado de `ProcessPendingAsync` | Log del worker | Siguiente ciclo |
| --- | --- | --- |
| `true` | Ninguno | Inmediato |
| `false` | Ninguno | Tras `PollingInterval` |
| Cualquier excepción, sin apagado en curso | `Error`, con la excepción completa | Tras `PollingInterval` |
| `OperationCanceledException` con el apagado en curso | Ninguno | El worker termina |

Convenciones:

- El primer ciclo se ejecuta al arrancar, sin esperar.
- Los ciclos nunca se solapan. La espera se cuenta desde el final del ciclo.
- Cada ciclo crea su propio scope y obtiene de él `INotificationProcessor`. El scope se libera antes de esperar.
- El token de apagado se pasa al processor y a la espera.
- Una `OperationCanceledException` sin apagado en curso se trata como cualquier otro error.
- El worker no conoce EF Core, Npgsql ni las reglas de selección.
- El intervalo se lee al arrancar. Cambiarlo exige reiniciar.
- Los mensajes de log van en inglés.

### Processor provisional

- Comprueba si existe alguna notificación `Pending`, con `AttemptCount < MaxAttempts` y con `NextAttemptAt` en `null` o ya vencido.
- No filtra por `Sender`: se asigna justo antes de procesar (SPEC 04).
- Si existe, escribe un `Information` que dice que hay pendientes y que aún no se procesan.
- Devuelve siempre `false`, porque no procesa nada. Devolver `true` provocaría un bucle sin pausa.
- No captura excepciones: las trata el worker.

### Registro

`AddNotificationProcessing` registra:

- `NotificationProcessingOptions`, con validación de `PollingIntervalSeconds` entre 1 y 3600 y `ValidateOnStart`. Sustituye al `Configure` actual de `Program.cs`.
- `TimeProvider.System`, solo si no hay otro `TimeProvider` registrado.
- `INotificationProcessor` como scoped.
- `NotificationWorker` con `AddHostedService`.

## Plan de implementación

1. Añadir `PollingIntervalSeconds` y `PollingInterval` a `NotificationProcessingOptions.cs`, y el valor a `appsettings.json`. Prueba: `dotnet build NotificationDispatcher.slnx`.
2. Crear `INotificationProcessor.cs` y `NotificationProcessor.cs` en `NotificationDispatcher/Processing`. Añadir `Microsoft.Extensions.TimeProvider.Testing` (10.x) a `NotificationDispatcher.Tests.csproj`. Probar el processor con EF Core InMemory en `NotificationDispatcher.Tests/Processing/NotificationProcessorTests.cs`. Prueba: `dotnet test NotificationDispatcher.slnx`.
3. Crear `NotificationWorker.cs` con el ciclo, la espera, el scope por ciclo y el apagado. Probarlo en `NotificationDispatcher.Tests/Processing/NotificationWorkerTests.cs` con un processor doble y `FakeTimeProvider`. Prueba: `dotnet test NotificationDispatcher.slnx`.
4. Añadir al worker la captura de errores y el reintento, con sus tests. Prueba: `dotnet test NotificationDispatcher.slnx`.
5. Crear `NotificationProcessingExtensions.cs` y usarlo en `Program.cs`. Probar la validación en `NotificationDispatcher.Tests/Processing/NotificationProcessingExtensionsTests.cs`. Prueba: `dotnet test NotificationDispatcher.slnx` y `dotnet run --project NotificationDispatcher`.
6. Actualizar `CLAUDE.md`: estado del proyecto, carpeta `Processing/`, opción nueva y processor provisional.

## Criterios de aceptación

Tests automáticos:

- [x] El worker llama al processor al arrancar, sin avanzar el reloj.
- [x] Si el processor devuelve `false`, no hay otra llamada a los 29 s y sí a los 30 s.
- [x] Si devuelve `true` y después `false`, las dos llamadas ocurren sin avanzar el reloj.
- [x] Con `PollingIntervalSeconds = 5`, la segunda llamada ocurre a los 5 s.
- [x] Si el processor lanza una excepción, el worker escribe una sola entrada `Error` con ella y vuelve a llamar a los 30 s.
- [x] Tras dos fallos seguidos, un tercer ciclo correcto se ejecuta con normalidad.
- [x] Una `OperationCanceledException` sin apagado en curso se registra como `Error` y se reintenta.
- [x] Cada ciclo usa una instancia distinta del processor, y su scope está liberado durante la espera.
- [x] Detener el worker durante la espera o durante un ciclo lo termina sin entradas `Error`.
- [x] El processor provisional devuelve `false` y escribe un `Information` cuando hay una pendiente procesable, sin modificarla.
- [x] No escribe ese log si no hay notificaciones, si `NextAttemptAt` es futuro, si no quedan intentos o si el estado no es `Pending`.
- [x] Con `PollingIntervalSeconds` igual a `0`, `-1` o `3601`, el arranque falla con `OptionsValidationException`. Con `1` y `3600`, arranca.
- [x] `dotnet build NotificationDispatcher.slnx` termina sin errores ni warnings de nulabilidad.
- [x] `dotnet test NotificationDispatcher.slnx` pasa todos los tests sin base de datos y sin esperas reales de 30 s.

Comprobación manual, con PostgreSQL en Docker y las migraciones aplicadas:

- [x] La API arranca con PostgreSQL detenido (`docker compose stop postgres`), escribe un `Error` del worker en cada ciclo y sigue respondiendo en `/weatherforecast`.
- [x] Tras `docker compose start postgres`, el siguiente ciclo termina sin errores y sin reiniciar la API.
- [x] Con una fila `Pending` en la tabla `notifications`, el log avisa de que hay pendientes y la fila no cambia.
- [x] Ctrl+C detiene la API sin entradas `Error` del worker.

Revisión:

- [x] `NotificationWorker.cs` no hace referencia a EF Core, Npgsql ni `AppDbContext`.
- [x] `appsettings.json` contiene `NotificationProcessing:PollingIntervalSeconds = 30`.
- [x] `CLAUDE.md` describe la carpeta `Processing/` e indica que el processor es provisional.

## Decisiones

- **Sí:** separar worker y processor. Uno decide cuándo y el otro qué, y se prueban por separado.
- **Sí:** el processor consulta si hay trabajo. Una sola consulta y las reglas de selección en un solo sitio.
- **No:** un `AnyAsync` en el worker. Duplicaría la condición de selección.
- **Sí:** interfaz `INotificationProcessor`. Permite probar el ciclo sin base de datos.
- **Sí:** devolver `bool`. El worker solo necesita saber si debe esperar.
- **Sí:** processor provisional que consulta sin modificar. Permite probar la caída real de PostgreSQL.
- **No:** processor vacío o worker sin registrar. No comprobarían nada en la aplicación.
- **Sí:** repetir de inmediato cuando hubo trabajo. Vacía la cola lo antes posible.
- **No:** esperar siempre 30 s. Limitaría el volumen a un lote por intervalo.
- **Sí:** el mismo intervalo para la cola vacía y los errores. Un solo valor de configuración.
- **No:** espera creciente. Más lógica sin una necesidad demostrada.
- **Sí:** sobrevivir a cualquier excepción. En .NET, una no controlada en un `BackgroundService` detiene toda la API.
- **No:** capturar solo `NpgsqlException`. Acoplaría el worker al proveedor de datos.
- **Sí:** `Error` completo en cada ciclo fallido. El worker no guarda estado.
- **Sí:** no arrancar con un intervalo inválido. Un 0 causaría un bucle sin pausa contra PostgreSQL.
- **Sí:** `TimeProvider` con `FakeTimeProvider` en los tests. Son rápidos y deterministas.
- **Sí:** el worker vive en la misma aplicación que la API. No hay otro proyecto que desplegar.

## Riesgos

| Riesgo | Mitigación |
| --- | --- |
| Un processor que devuelve `true` sin avanzar deja al worker en un bucle sin pausa | El contrato exige haber procesado al menos una notificación. La siguiente spec debe comprobarlo con un test. |
| Un ciclo que no termina bloquea todos los siguientes, por ejemplo con `timeout@simulated.test` | No ocurre con el processor provisional. La siguiente spec debe limitar el tiempo de cada envío. |
| Un bug permanente se repite en el log cada 30 s sin detener la API | Aceptado: cada entrada `Error` incluye la excepción completa. |
| EF Core también registra sus propios errores y, en `Information`, la consulta de cada ciclo | Aceptado. Los criterios sobre entradas `Error` se refieren solo al log del worker. |
| Varias instancias de la API ejecutan un worker cada una | Sin efecto ahora, porque no se modifica nada. La siguiente spec debe resolver la concurrencia. |
| Un test avanza el reloj antes de que el worker empiece a esperar y falla de forma intermitente | Los tests esperan a que se cree el temporizador antes de avanzar el reloj. |

## Lo que **no** entra en esta spec

- Procesamiento real, envío y cambios de estado.
- Política de reintentos y límite de tiempo del envío.
- Recuperación de notificaciones atascadas en `Processing`.
- Concurrencia entre instancias o con la cancelación.
- Aviso por falta de `Sender`.
- Espera creciente y health checks.

Cada uno de estos puntos, si se hace, irá en su propia spec.
