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
