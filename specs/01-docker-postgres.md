# SPEC 01 — Base de datos PostgreSQL 16 con Docker Compose

> **Status:** implementado
> **Depends on:** —
> **Date:** 2026-12-19
> **Objective:** Levantar PostgreSQL 16 en local con Docker Compose, leyendo base de datos, usuario, contraseña y puerto desde `.env` y persistiendo los datos en un volumen con nombre.

## Alcance

**Dentro:**

- Archivo `docker-compose.yml` en la raíz del repo con un único servicio `postgres`.
- Imagen `postgres:16-alpine`.
- Variables `POSTGRES_DB`, `POSTGRES_USER`, `POSTGRES_PASSWORD` y `POSTGRES_PORT` leídas desde `.env` en la raíz.
- Volumen con nombre `postgres_data` montado en `/var/lib/postgresql/data`.
- Archivo `.env.example` versionado con valores de ejemplo.
- Entrada `.env` en `.gitignore`.

**Fuera de alcance (para futuras specs):**

- Conexión desde la API .NET (connection string, Npgsql, EF Core, DbContext, migraciones).
- Healthcheck y política de reinicio del contenedor.
- Herramientas de administración (pgAdmin, Adminer).
- Contenedorizar la API NotificationDispatcher.
- Configuración para producción.

## Modelo de datos

Esta spec no introduce estructuras de datos de la aplicación. Solo define la configuración:

`.env.example`:

```env
POSTGRES_DB=notification_dispatcher
POSTGRES_USER=postgres
POSTGRES_PASSWORD=change_me
POSTGRES_PORT=5432
```

Servicio en `docker-compose.yml` (forma esperada):

```yaml
services:
  postgres:
    image: postgres:16-alpine
    environment:
      POSTGRES_DB: ${POSTGRES_DB}
      POSTGRES_USER: ${POSTGRES_USER}
      POSTGRES_PASSWORD: ${POSTGRES_PASSWORD}
    ports:
      - "${POSTGRES_PORT}:5432"
    volumes:
      - postgres_data:/var/lib/postgresql/data
volumes:
  postgres_data:
```

Convenciones:

- Postgres escucha siempre en `5432` dentro del contenedor. `POSTGRES_PORT` solo define el puerto que se expone en el host.
- Compose lee `.env` de la raíz automáticamente, porque está junto a `docker-compose.yml`.

## Plan de implementación

1. Añadir `.env` a `.gitignore`. Prueba: `git check-ignore .env` devuelve `.env`.
2. Crear `.env.example` con las cuatro variables y valores de ejemplo.
3. Crear `docker-compose.yml` en la raíz con el servicio `postgres` y el volumen `postgres_data`. Prueba: copiar `.env.example` a `.env` y ejecutar `docker compose config`, que debe mostrar los valores sustituidos sin errores.
4. Documentar en `README.md` cómo arrancar la base de datos: copiar `.env.example` a `.env` y ejecutar `docker compose up -d`.

## Criterios de aceptación

- [x] `.env` aparece en `.gitignore` y `git status` no lo muestra después de crearlo.
- [x] `.env.example` está versionado y contiene `POSTGRES_DB`, `POSTGRES_USER`, `POSTGRES_PASSWORD` y `POSTGRES_PORT`.
- [x] `docker compose config` termina sin errores y muestra la imagen `postgres:16-alpine`.
- [x] `docker compose up -d` deja el contenedor `postgres` en estado `running`.
- [x] `docker compose exec postgres psql -U <POSTGRES_USER> -d <POSTGRES_DB> -c "select version();"` devuelve PostgreSQL 16.x.
- [x] Si se cambia `POSTGRES_PORT` en `.env` (por ejemplo a `5433`) y se recrea el contenedor, `docker compose ps` lo muestra publicado en ese puerto del host.
- [x] Una tabla creada con `psql` sigue existiendo después de `docker compose down` y `docker compose up -d`.
- [x] `docker volume ls` muestra el volumen `<proyecto>_postgres_data`.

## Decisiones

- **Sí:** `postgres:16-alpine`. Es la imagen oficial y la más ligera.
- **No:** `postgres:16` (Debian). Pesa más y no aporta nada para desarrollo local.
- **Sí:** un volumen con nombre (`postgres_data`). Así no hay problemas de permisos en Windows ni de sincronización con OneDrive.
- **No:** un bind mount a una carpeta local. Da problemas de permisos en Windows y metería datos dentro de una carpeta sincronizada por OneDrive.
- **Sí:** `.env` ignorado y `.env.example` versionado. Las credenciales quedan fuera del repo.
- **Sí:** el mapeo `${POSTGRES_PORT}:5432`. El puerto interno queda fijo y la configuración es más simple.
- **No:** usar `POSTGRES_PORT` también como puerto interno (`PGPORT`). Es complejidad innecesaria.
- **No:** healthcheck ni `restart`. El usuario decidió mantener el servicio mínimo. Se pueden añadir cuando la API dependa de la base de datos.
- **No:** conectar la API .NET en esta spec. Va en una spec posterior.

## Riesgos

| Riesgo | Mitigación |
| --- | --- |
| El puerto de `POSTGRES_PORT` ya está ocupado en el host (por ejemplo, un Postgres local) | Cambiar `POSTGRES_PORT` en `.env` y recrear el contenedor. |
| Cambiar `POSTGRES_USER` o `POSTGRES_PASSWORD` después del primer arranque no tiene efecto, porque el volumen ya está inicializado | Documentarlo en el README. Para reinicializar, usar `docker compose down -v`, que borra los datos. |
| No existe `.env` al ejecutar compose | Compose avisa de variables vacías. El README indica que hay que copiar `.env.example`. |

## Lo que **no** entra en esta spec

- Connection string, Npgsql, EF Core o migraciones en la API.
- Healthcheck y política de reinicio.
- pgAdmin, Adminer u otras herramientas.
- Dockerfile de la API.
- Configuración de producción.

Cada uno de estos puntos, si se hace, irá en su propia spec.
