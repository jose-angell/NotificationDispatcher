# SPEC 03 — Persistencia con EF Core y PostgreSQL

> **Status:** implementado
> **Depends on:** SPEC 01, SPEC 02
> **Date:** 2026-12-21
> **Objective:** Añadir en `NotificationDispatcher/Persistence` un `AppDbContext` con EF Core y Npgsql, mapear `Notification` con Fluent API a la tabla `notifications` y generar la migración inicial.

## Alcance

**Dentro:**

- Paquetes `Npgsql.EntityFrameworkCore.PostgreSQL` y `Microsoft.EntityFrameworkCore.Design` (versión 10.x) en `NotificationDispatcher.csproj`.
- Herramienta `dotnet-ef` en un manifest local `.config/dotnet-tools.json`.
- `NotificationDispatcher/Persistence/AppDbContext.cs` con `DbSet<Notification> Notifications`.
- `NotificationDispatcher/Persistence/Configurations/NotificationConfiguration.cs` (`IEntityTypeConfiguration<Notification>`) con todo el mapeo en Fluent API.
- Constructor privado sin parámetros en `Notification` para EF Core. Es el único cambio al dominio.
- Connection string `ConnectionStrings:NotificationDispatcher` en `appsettings.Development.json`.
- Registro de `AppDbContext` en `Program.cs` con `AddDbContext` + `UseNpgsql`.
- Migración inicial `InitialCreate` en `NotificationDispatcher/Persistence/Migrations`.
- Documentar en `README.md` cómo aplicar las migraciones.

**Fuera de alcance (para futuras specs):**

- Casos de uso, endpoints o worker que usen el `AppDbContext`.
- Repositorios, Unit of Work u otros patrones sobre el `DbContext`. En este MVP el caso de uso usa `AppDbContext` directamente.
- Token de concurrencia (`xmin`) y bloqueo entre workers. Va en la spec del worker.
- Aplicar migraciones automáticamente al arrancar.
- Tests de integración contra PostgreSQL.
- Connection string de producción o secretos.
- Eliminar el endpoint `/weatherforecast`.

## Modelo de datos

No se introducen entidades nuevas. Se mapea `Notification` de la SPEC 02.

```csharp
namespace NotificationDispatcher.Persistence;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Notification> Notifications => Set<Notification>();
    // OnModelCreating: modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
}
```

```csharp
// NotificationDispatcher.Domain.Notification — único añadido
private Notification() { } // Solo para EF Core.
```

Tabla `notifications`:

| Propiedad | Columna | Tipo Postgres | Nulable | Notas |
| --- | --- | --- | --- | --- |
| `Id` | `id` | `uuid` | no | PK. `ValueGeneratedNever()`: lo genera el dominio. |
| `Sender` | `sender` | `varchar(320)` | no | |
| `Recipient` | `recipient` | `varchar(320)` | no | |
| `Subject` | `subject` | `varchar(200)` | no | |
| `Message` | `message` | `text` | no | |
| `Status` | `status` | `varchar(20)` | no | `HasConversion<string>()`. |
| `AttemptCount` | `attempt_count` | `integer` | no | |
| `LastAttemptAt` | `last_attempt_at` | `timestamptz` | sí | |
| `NextAttemptAt` | `next_attempt_at` | `timestamptz` | sí | |
| `LastError` | `last_error` | `varchar(2000)` | sí | |
| `CreatedAt` | `created_at` | `timestamptz` | no | |
| `UpdatedAt` | `updated_at` | `timestamptz` | sí | |
| `SentAt` | `sent_at` | `timestamptz` | sí | |

Índices:

- PK `pk_notifications` sobre `id`.
- `ix_notifications_status_next_attempt_at` sobre (`status`, `next_attempt_at`).

`appsettings.Development.json`:

```json
"ConnectionStrings": {
  "NotificationDispatcher": "Host=localhost;Port=5432;Database=notification_dispatcher;Username=postgres;Password=change_me"
}
```

Convenciones:

- Nombres de tabla, columnas, PK e índices en snake_case, escritos explícitamente con Fluent API (`ToTable`, `HasColumnName`, `HasDatabaseName`). Sin paquetes de convenciones.
- Todo el mapeo vive en `NotificationConfiguration`. Sin data annotations en el dominio.
- Las fechas son UTC (SPEC 02) y se guardan como `timestamptz`, el tipo por defecto de Npgsql para `DateTime`.
- Los valores de la connection string coinciden con `.env.example` de la SPEC 01. Si el `.env` local usa otros, se ajusta el archivo.

## Plan de implementación

1. Añadir los paquetes `Npgsql.EntityFrameworkCore.PostgreSQL` y `Microsoft.EntityFrameworkCore.Design` (10.x). Crear el manifest con `dotnet new tool-manifest` e instalar `dotnet-ef`. Prueba: `dotnet build NotificationDispatcher.slnx` y `dotnet ef --version`.
2. Añadir el constructor privado sin parámetros a `Notification`. Prueba: `dotnet test NotificationDispatcher.slnx` sigue en verde.
3. Crear `Persistence/AppDbContext.cs` y `Persistence/Configurations/NotificationConfiguration.cs` con el mapeo de la tabla de arriba. Prueba: `dotnet build`.
4. Añadir la connection string a `appsettings.Development.json` y registrar el contexto en `Program.cs` con `builder.Services.AddDbContext<AppDbContext>(o => o.UseNpgsql(builder.Configuration.GetConnectionString("NotificationDispatcher")))`. Prueba: `dotnet run --project NotificationDispatcher` arranca.
5. Generar la migración: `dotnet ef migrations add InitialCreate --project NotificationDispatcher --output-dir Persistence/Migrations`. Revisar que el SQL use los nombres snake_case. Prueba: `dotnet build`.
6. Con el contenedor de la SPEC 01 levantado, aplicar con `dotnet ef database update --project NotificationDispatcher`. Documentar ambos comandos en `README.md`.

## Criterios de aceptación

- [x] Existen `NotificationDispatcher/Persistence/AppDbContext.cs` y `NotificationDispatcher/Persistence/Configurations/NotificationConfiguration.cs`.
- [x] `Notification` no tiene atributos de EF Core y su único cambio es el constructor privado sin parámetros.
- [x] `.config/dotnet-tools.json` contiene `dotnet-ef` y `dotnet tool restore` lo instala.
- [x] `dotnet build NotificationDispatcher.slnx` termina sin errores ni warnings de nulabilidad.
- [x] `dotnet test NotificationDispatcher.slnx` pasa todos los tests existentes.
- [x] Existe la migración `InitialCreate` en `NotificationDispatcher/Persistence/Migrations`.
- [x] `dotnet ef database update --project NotificationDispatcher` termina sin errores contra el Postgres de la SPEC 01.
- [x] `\d notifications` en `psql` muestra las 13 columnas con los nombres, tipos y nulabilidad de la tabla del modelo.
- [x] `status` es `character varying(20)` y guarda el texto del enum (por ejemplo `Pending`).
- [x] Existe el índice `ix_notifications_status_next_attempt_at` sobre (`status`, `next_attempt_at`).
- [x] `appsettings.json` no contiene connection string; `appsettings.Development.json` sí.
- [x] `Program.cs` registra `AppDbContext` y la API arranca con `dotnet run --project NotificationDispatcher`.
- [x] `README.md` explica cómo crear y aplicar migraciones.

## Decisiones

- **Sí:** carpeta `Persistence` (en inglés), coherente con `Domain` y `Options`.
- **No:** carpeta `Persistencia`. Mezclaría idiomas en el código.
- **Sí:** `AppDbContext` usado directamente por los casos de uso.
- **No:** repositorios ni Unit of Work. El usuario pidió no añadir patrones sin consultar; `DbContext` ya cumple ambos roles.
- **Sí:** Fluent API en una clase `IEntityTypeConfiguration` por entidad, cargada con `ApplyConfigurationsFromAssembly`.
- **No:** data annotations. Ensucian el dominio.
- **Sí:** constructor privado sin parámetros en `Notification`. Mínimo cambio y no afecta a las validaciones públicas.
- **Sí:** snake_case explícito en la configuración. Idiomático en Postgres sin dependencias extra.
- **No:** `EFCore.NamingConventions`. Una dependencia más para algo que son pocas líneas.
- **No:** PascalCase por defecto. Obliga a usar comillas en SQL escrito a mano.
- **Sí:** `Status` como texto (`varchar(20)`). Legible y robusto si se reordena el enum.
- **No:** `Status` como entero. Ilegible en SQL y frágil.
- **Sí:** longitudes 320/320/200/2000 y `Message` como `text`.
- **Sí:** índice (`status`, `next_attempt_at`) para la futura consulta del worker.
- **No:** token `xmin` ahora. Se decide en la spec del worker.
- **Sí:** connection string en `appsettings.Development.json` con los valores de ejemplo de `.env.example`.
- **No:** user-secrets. Más fricción para un MVP local.
- **Sí:** migraciones manuales con `dotnet-ef` en manifest local. Versión fijada en el repo.
- **No:** `Database.Migrate()` al arrancar. Cambios de esquema implícitos y problemas con varias instancias.

## Riesgos

| Riesgo | Mitigación |
| --- | --- |
| Npgsql rechaza un `DateTime` con `Kind` distinto de `Utc` al escribir en `timestamptz` | La SPEC 02 exige UTC. Quien llama usa `DateTime.UtcNow`. |
| Un `Subject` > 200 o un `LastError` > 2000 falla al guardar, porque el dominio no valida longitudes | Aceptado en el MVP. Validar longitudes en el dominio irá en otra spec si hace falta. |
| El `.env` local usa credenciales o puerto distintos de `.env.example` | Ajustar `appsettings.Development.json`. Documentado en el README. |
| La credencial de ejemplo queda versionada | Es solo de desarrollo local. Producción irá en su propia spec. |
| EF Core no materializa `Notification` porque los setters son privados | EF Core asigna setters privados. Se verifica leyendo una fila tras `database update`. |

## Lo que **no** entra en esta spec

- Casos de uso, endpoints o worker.
- Repositorios, Unit of Work u otros patrones.
- Token de concurrencia y bloqueo entre workers.
- Migración automática al arrancar.
- Tests de integración con PostgreSQL.
- Configuración de producción y secretos.
- Eliminar `/weatherforecast`.

Cada uno de estos puntos, si se hace, irá en su propia spec.
