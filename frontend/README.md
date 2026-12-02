# MEPBMmanager

Gestor de partidas de Middle-earth Play By Mail (MEPBM). Plataforma web para jugar MEPBM con procesamiento de turnos automatizado.

## Tech Stack

- **Frontend**: React 18 + TypeScript + Vite + Tailwind CSS + Leaflet
- **Backend**: .NET 10 + ASP.NET Core Web API + EF Core
- **Database**: PostgreSQL 16 (EF Core Migrations)
- **Auth**: JWT + BCrypt
- **Deploy**: Docker Compose

## Estructura del monorepo

```
MEPBMmanager/
├── backend/                  # Solución .NET 10
│   ├── MEPBMmanager.Api/         # Web API (controllers, services)
│   ├── MEPBMmanager.Domain/      # Entidades, enums, constantes
│   └── MEPBMmanager.Infrastructure/  # EF Core DbContext, migraciones, seed
├── frontend/                 # Frontend React (npm workspaces)
│   ├── packages/shared/          # Tipos y constantes compartidos
│   ├── packages/web/             # App React (Vite)
│   └── docker-compose.yml        # Postgres + backend + web (producción)
└── .gitignore
```

## Requisitos previos

- .NET SDK 10 (`dotnet --version` → 10.x)
- Node.js 20+ (`node --version`)
- Docker Desktop (para PostgreSQL) o un PostgreSQL local en `localhost:5432`

## Desarrollo local

### 1. Arrancar la base de datos (PostgreSQL)

Con Docker:

```bash
docker run --name mepbm-postgres -e POSTGRES_USER=postgres -e POSTGRES_PASSWORD=postgres -e POSTGRES_DB=mepbm -p 5432:5432 -d postgres:16-alpine
```

> Nota: al arrancar, el backend ejecuta el seed de `GameTypes` y `NationTemplates` automáticamente.

### 2. Backend (.NET) — Terminal 1

```bash
cd backend
dotnet run --project MEPBMmanager.Api
```

- API en: `http://localhost:5171`
- Swagger/OpenAPI (desarrollo): `http://localhost:5171/openapi/v1.json`

### 3. Frontend (React) — Terminal 2

```bash
cd frontend/packages/web
npm install        # solo la primera vez
npm run dev
```

- Frontend en: `http://localhost:5173`
- El proxy de Vite reenvía `/api` → `http://localhost:5171` (configurado en `vite.config.ts`)

### Credenciales de prueba (seed de desarrollo, `SEED_DEMO_USERS=true`)

- Jugadora: `alice@example.com` / `alicepass1`
- Admin de pruebas: `tina@example.com` / `tinapass1`

## Endpoints de la API

### Auth
- `POST /api/auth/register` - Registro
- `POST /api/auth/login` - Login
- `GET /api/auth/me` - Usuario actual

### Games
- `GET /api/games` - Listar partidas
- `POST /api/games` - Crear partida (el creador es admin)
- `GET /api/games/:id` - Detalles
- `POST /api/games/:id/join` - Unirse a una nación
- `POST /api/games/:id/leave` - Salir
- `POST /api/games/:id/start` - Empezar (solo admin)
- `POST /api/games/:id/process-turn` - Procesar turno (solo admin)
- `GET /api/games/:id/state` - Estado completo de la partida
- `GET /api/games/:id/nations` - Naciones disponibles

### Orders
- `GET /api/games/:id/orders` - Listar órdenes
- `POST /api/games/:id/orders` - Enviar orden
- `DELETE /api/games/:id/orders/:orderId` - Cancelar orden
- `POST /api/games/:id/orders/validate` - Validar órdenes

### Turnos
- `GET /api/games/:id/turns/:turnId/report` - Informe narrativo del turno

### Messages
- `GET /api/games/:id/messages` - Listar mensajes
- `POST /api/games/:id/messages` - Enviar mensaje

## Producción (Docker Compose)

```bash
cd frontend
docker-compose up -d --build
```

Levanta: `postgres` + `backend` (.NET, puerto 5171) + `web` (nginx, puerto 80).
El nginx redirige `/api` al servicio `backend`.

## HTTPS (dominio propio)

Sin dominio no se puede provisionar nada: con dominio, en el VPS:

```bash
cd frontend
sudo apt install -y certbot
sudo certbot certonly --standalone -d tu-dominio --non-interactive --agree-tos -m admin@tu-dominio
mkdir -p certs
sudo cp /etc/letsencrypt/live/tu-dominio/fullchain.pem certs/
sudo cp /etc/letsencrypt/live/tu-dominio/privkey.pem certs/
sudo chown -R $USER:$USER certs && chmod 600 certs/*
CORS_ALLOWED_ORIGINS=https://tu-dominio  # en .env
docker compose -f docker-compose.yml -f docker-compose.https.yml up -d --build
```

Sirve 443 con HSTS y redirige 80→443 (`packages/web/nginx.https.conf`).
Renueva con `certbot renew` y repite la copia (o un cron que lo haga).

## Backups (pg_dump)

Bajo demanda (no arranca con `up` normal); guarda en `frontend/backups/`
(gitignoreado) y rota por `BACKUP_RETENTION_DAYS` (defecto 14):

```bash
cd frontend
docker compose --profile backup run --rm backup
```

Restaura un `.sql.gz` (SQL plano):

```bash
gunzip -c backups/mepbm-<fecha>.sql.gz | docker compose exec -T postgres psql -U postgres -d mepbm
```

Automatiza con cron: `0 4 * * * cd /opt/mepbm/frontend && docker compose --profile backup run --rm backup`.

## Monitoring (Prometheus)

Bajo demanda (no arranca con `up` normal). El backend expone `/metrics`
(contadores `mepbm_games_total`, `mepbm_orders_pending_total`, etc.):

```bash
cd frontend
docker compose --profile monitoring up -d
```

UI en `http://<vps>:9090` (targets + gráfica de `mepbm_*`, retención 30d).

## CI (GitHub Actions)

`.github/workflows/ci.yml`: `dotnet test` + chequeo de migraciones,
`tsc` + `vite build` del front y `docker compose build` (+ validación del
override HTTPS). Sin push de imágenes (no hay registry configurado).

## Características

- Gestión de partidas (crear, unirse, empezar, procesar turnos)
- 25 naciones para el escenario 2950 (Free Peoples, Dark Servants, Neutrales)
- Sistema de 142 órdenes (económicas, reclutamiento, combate, magia, mercado, espionaje)
- Combate de ejércitos/armadas con terreno y tácticas
- Economía: impuestos, mercado, producción, mantenimiento
- Diplomacia: relaciones entre naciones, cambio de alianzas
- Mapa hex interactivo con Leaflet
- Informes narrativos de turno por nación

## Reglas del juego

Basado en el MEPBM Rulebook v1.90 (ver `docs/`).
