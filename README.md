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
