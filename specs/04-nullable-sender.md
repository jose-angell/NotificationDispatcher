# SPEC 04 — Remitente opcional en Notification

> **Status:** implementado
> **Depends on:** SPEC 02, SPEC 03
> **Date:** 2026-12-22
> **Objective:** Permitir crear una `Notification` sin `Sender` y asignarlo antes de cada intento, impidiendo que comience su procesamiento sin un remitente válido.

## Alcance

**Dentro:**

- `Notification.Sender` pasa a ser `string?`.
- El constructor de `Notification` acepta `null` o un email válido como `sender`.
- Método nuevo `Notification.AssignSender(string sender, DateTime utcNow)`.
- `CanProcess` exige un remitente válido. `StartProcessing` lo aplica a través de `CanProcess`.
- Columna `sender` nulable en `NotificationConfiguration` y migración `MakeSenderNullable`.
- Propiedad `Sender` en `NotificationProcessingOptions` y en la sección `NotificationProcessing` de `appsettings.json`.
- Tests xUnit del dominio, nuevos y adaptados.

**Fuera de alcance (para futuras specs):**

- Worker o caso de uso que lea `NotificationProcessingOptions.Sender` y llame a `AssignSender`.
- Validar la configuración al arrancar.
- Registrar en `LastError` que falta el remitente.
- Historial de los remitentes usados en cada intento.
- Endpoints HTTP.

## Modelo de datos

```csharp
// NotificationDispatcher.Domain.Notification — solo lo que cambia
public string? Sender { get; private set; }

public Notification(string? sender, string recipient, string subject, string message, DateTime utcNow);

public void AssignSender(string sender, DateTime utcNow);
```

```csharp
// NotificationDispatcher.Options.NotificationProcessingOptions — añadido
public string? Sender { get; set; }
```

`appsettings.json`:

```json
"NotificationProcessing": {
  "ProcessingTimeoutMinutes": 10,
  "MaxAttempts": 2,
  "Sender": null
}
```

Tabla `notifications`, único cambio:

| Propiedad | Columna | Tipo Postgres | Antes | Después |
| --- | --- | --- | --- | --- |
| `Sender` | `sender` | `varchar(320)` | no nulable | nulable |

### Reglas de comportamiento

Sustituyen a las de la SPEC 02 solo en lo que se indica.

| Método | Estado requerido | Efecto | Si no se cumple |
| --- | --- | --- | --- |
| Constructor | — | Con `sender` `null`, `Sender` queda en `null`. El resto no cambia. | `ArgumentException` si `sender` es vacío, espacios o un email inválido. |
| `AssignSender` | `Pending` | Si `sender` es distinto de `Sender`: lo reemplaza y fija `UpdatedAt = utcNow`. Si es igual: no cambia nada. | `ArgumentException` si `sender` es null, vacío, espacios o un email inválido. `InvalidOperationException` si el estado no es `Pending`. |
| `CanProcess` | — | A las condiciones actuales se suma que `Sender` sea un email válido. No modifica el estado. | — |
| `StartProcessing` | `CanProcess == true` | Sin cambios. | `InvalidOperationException`, sin modificar la entidad. Si falta un remitente válido, el mensaje lo indica. |

Convenciones:

- `null` es la única forma de representar "sin remitente".
- La validez se comprueba con el `IsValidEmail` que ya existe en `Notification`.
- `AssignSender` compara los remitentes de forma exacta, distinguiendo mayúsculas.
- `AssignSender` no comprueba `NextAttemptAt` ni los intentos restantes. Eso sigue siendo tarea de `CanProcess`.
- El dominio no lee la configuración. El remitente configurado llega como parámetro.

### Orden de uso en cada intento o reintento

Es el contrato para la futura spec del worker:

1. Si hay remitente configurado, llamar a `AssignSender` con él. Si difiere del de la entidad, gana la configuración.
2. Evaluar `CanProcess`.
3. Si devuelve `true`, llamar a `StartProcessing`.

Si no hay remitente configurado, se omite el paso 1. Con un `Sender` válido previo, la notificación se procesa con él. Con `Sender` en `null`, sigue en `Pending` sin consumir intentos.

## Plan de implementación

1. En `NotificationDispatcher/Domain/Notification.cs`, pasar `Sender` a `string?`, aceptar `null` en el constructor, quitar `Sender = null!` del constructor privado y añadir el remitente válido a `CanProcess` y al mensaje de `StartProcessing`. En `NotificationConstructorTests.cs`, quitar el caso `null` de `Constructor_RejectsEmptySender` y añadir un test que lo acepte. En `NotificationProcessingTests.cs`, cubrir `CanProcess` y `StartProcessing` sin remitente. Prueba: `dotnet test NotificationDispatcher.slnx`.
2. Implementar `AssignSender` con sus tests en `NotificationDispatcher.Tests/Domain/NotificationSenderTests.cs`: asignación, reemplazo, mismo valor, valores inválidos, estados no permitidos y cambio entre reintentos. Prueba: `dotnet test NotificationDispatcher.slnx`.
3. En `NotificationConfiguration.cs`, cambiar `Sender` a `IsRequired(false)`. Generar la migración con `dotnet ef migrations add MakeSenderNullable --project NotificationDispatcher --output-dir Persistence/Migrations` y revisar que solo altere `sender`. Prueba: `dotnet ef database update --project NotificationDispatcher` con el Postgres de la SPEC 01 levantado.
4. Añadir `Sender` a `NotificationProcessingOptions.cs` y a `appsettings.json`. Prueba: `dotnet run --project NotificationDispatcher` arranca sin errores.

## Criterios de aceptación

- [x] `Notification.Sender` es `string?` con setter privado.
- [x] El constructor con `sender` `null` crea una notificación `Pending` con `Sender` en `null`.
- [x] El constructor lanza `ArgumentException` con `sender` vacío, con espacios o con un email inválido.
- [x] `CanProcess` devuelve `false` para una notificación `Pending` sin remitente, y `true` tras `AssignSender` con un email válido.
- [x] `StartProcessing` sin remitente lanza `InvalidOperationException` con un mensaje que menciona el remitente.
- [x] Tras ese fallo, la notificación sigue en `Pending` con `AttemptCount = 0` y `LastError` en `null`.
- [x] `AssignSender` con un remitente distinto reemplaza `Sender` y fija `UpdatedAt = utcNow`.
- [x] `AssignSender` con el mismo remitente no modifica `UpdatedAt`.
- [x] `AssignSender` lanza `ArgumentException` con null, vacío, espacios o un email inválido.
- [x] `AssignSender` lanza `InvalidOperationException` en `Processing`, `Sent` y `Failed`.
- [x] Tras un `ScheduleRetry`, `AssignSender` permite cambiar el remitente antes del siguiente intento.
- [x] La migración `MakeSenderNullable` solo altera la columna `sender` y se aplica sin errores.
- [x] `\d notifications` en `psql` muestra `sender` como `character varying(320)` nulable.
- [x] `NotificationProcessingOptions` tiene `Sender` de tipo `string?`, y `appsettings.json` contiene `NotificationProcessing:Sender` en `null`.
- [x] `dotnet build NotificationDispatcher.slnx` termina sin errores ni warnings de nulabilidad.
- [x] `dotnet test NotificationDispatcher.slnx` pasa todos los tests.
- [x] La API arranca con `dotnet run --project NotificationDispatcher`.

## Decisiones

- **Sí:** el constructor acepta solo `null` o un email válido. Los errores de quien llama se detectan pronto.
- **No:** normalizar vacío a `null` ni aceptar cualquier valor. Ocultaría errores o guardaría remitentes inválidos.
- **Sí:** método `AssignSender` separado, llamado justo antes de procesar. No cambia la firma de `StartProcessing`.
- **No:** pasar el remitente a `StartProcessing`. Mezcla la asignación con la transición de estado.
- **Sí:** la invariante vive en `CanProcess`. Así `CanProcess` y `StartProcessing` nunca se contradicen.
- **No:** comprobarla solo en `StartProcessing`. `CanProcess` podría devolver `true` y el inicio fallar.
- **Sí:** `CanProcess` valida el email y no solo que no sea `null`. EF Core materializa la entidad sin pasar por el constructor público.
- **Sí:** en cada intento gana el remitente configurado. `Sender` refleja el usado en el último intento.
- **No:** conservar el remitente de la entidad o rechazar el intento cuando difieren.
- **Sí:** reasignar solo en `Pending`. El remitente no cambia durante un envío ni después de terminar.
- **Sí:** sin remitente, la notificación sigue en `Pending` y no consume intentos. Es un problema de configuración, no un fallo de envío.
- **No:** pasarla a `Failed` ni escribir `LastError`. Exigiría una transición o un método adicional.
- **Sí:** si no hay remitente configurado, se usa el que ya tenga la entidad. Cumple la invariante.
- **Sí:** añadir ahora la opción `Sender`, aunque nadie la consuma hasta la spec del worker.
- **Sí:** `Sender` en `null` en `appsettings.json`. No se inventa una dirección de envío.

## Riesgos

| Riesgo | Mitigación |
| --- | --- |
| Sin remitente configurado, las notificaciones se acumulan en `Pending` sin ningún aviso | Aceptado en esta spec. La del worker debe registrar el caso en el log. |
| El worker evalúa `CanProcess` antes de `AssignSender` y descarta notificaciones sin remitente | El orden de uso queda definido en esta spec. |
| La configuración reemplaza un remitente indicado al crear la notificación | Es el comportamiento elegido. Solo se conserva si no hay remitente configurado. |
| Revertir `MakeSenderNullable` con filas en `null` puede convertirlas en texto vacío | Revisar el `Down` generado y asignar remitentes antes de revertir. `CanProcess` rechaza el texto vacío. |

## Lo que **no** entra en esta spec

- Worker o caso de uso que asigne el remitente.
- Validación de la configuración al arrancar.
- Registro en `LastError` de la falta de remitente.
- Historial de remitentes por intento.
- Endpoints HTTP.

Cada uno de estos puntos, si se hace, irá en su propia spec.
