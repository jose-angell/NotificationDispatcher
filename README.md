# NotificationDispatcher

## Base de datos (PostgreSQL 16)

La base de datos corre en Docker con `docker-compose.yml`, en la raíz del repo.

1. Copia `.env.example` a `.env` y ajusta los valores (`POSTGRES_DB`, `POSTGRES_USER`, `POSTGRES_PASSWORD`, `POSTGRES_PORT`). `.env` no se versiona.
2. Levanta el servicio:

   ```
   docker compose up -d
   ```

3. Para detenerlo conservando los datos: `docker compose down`.

Los datos se guardan en el volumen con nombre `postgres_data`. Postgres escucha en el puerto 5432 dentro del contenedor, y `POSTGRES_PORT` es el puerto expuesto en tu máquina.

`POSTGRES_USER` y `POSTGRES_PASSWORD` solo se aplican la primera vez que se crea el volumen. Si los cambias después, no tendrán efecto. Para reinicializar la base de datos, ejecuta `docker compose down -v`, que **borra todos los datos**.

## Migraciones (EF Core)

La API usa EF Core con Npgsql. El `AppDbContext` está en `NotificationDispatcher/Persistence` y las migraciones en `NotificationDispatcher/Persistence/Migrations`. Las migraciones no se aplican solas al arrancar: hay que ejecutarlas a mano.

La connection string de desarrollo está en `NotificationDispatcher/appsettings.Development.json` (`ConnectionStrings:NotificationDispatcher`). Si tu `.env` usa otro usuario, contraseña o puerto, ajústala.

Desde la raíz del repo, con la base de datos levantada:

1. Restaura la herramienta `dotnet-ef` (definida en `.config/dotnet-tools.json`):

   ```
   dotnet tool restore
   ```

2. Aplica las migraciones pendientes:

   ```
   dotnet ef database update --project NotificationDispatcher
   ```

3. Para crear una migración nueva después de cambiar el modelo:

   ```
   dotnet ef migrations add <NombreMigracion> --project NotificationDispatcher --output-dir Persistence/Migrations
   ```

## API

Arranca la API con la base de datos levantada y las migraciones aplicadas:

```
dotnet run --project NotificationDispatcher --launch-profile http
```

| Petición | Qué hace | Éxito | Errores |
| --- | --- | --- | --- |
| `POST /notifications` | Registra una notificación. El correo se envía después, en segundo plano. | 202, cabecera `Location` y `{ "id": "…" }` | 400, 415 |
| `GET /notifications/{id}` | Consulta el estado de una notificación. | 200 | 404 |
| `GET /notifications` | Lista las notificaciones, las más recientes primero. | 200 | 400 |
| `POST /notifications/{id}/cancel` | Cancela una notificación en estado `Pending`. | 204 | 404, 409 |

Cuerpo de la creación:

```json
{
  "recipient": "to@example.com",
  "subject": "Hola",
  "message": "Mensaje de prueba"
}
```

El listado admite estos parámetros, todos opcionales:

| Parámetro | Por defecto | Valores |
| --- | --- | --- |
| `status` | Todos | `Pending`, `Processing`, `Sent`, `Failed` o `Cancelled` |
| `page` | 1 | 1 a 1.000.000 |
| `pageSize` | 20 | 1 a 100 |

La respuesta contiene `items`, `page`, `pageSize` y `totalCount`. Las consultas no devuelven remitente, destinatario, asunto ni mensaje. Los errores se devuelven como `ProblemDetails`.

En el entorno `Development`, la interfaz para probar la API está en `http://localhost:5104/scalar` y el documento OpenAPI en `/openapi/v1.json`.

La API **no tiene autenticación**: no la publiques ni la conectes a un proveedor de correo real sin añadirla antes.

Hay una petición de ejemplo de cada endpoint en `NotificationDispatcher/NotificationDispatcher.http`.
