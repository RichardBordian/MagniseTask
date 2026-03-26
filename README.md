# MagniseTask

## What it is
ASP.NET Core Web API that:
- Stores supported market assets in a database
- Exposes REST endpoints to list assets and fetch latest prices (with update time)
- Pulls **historical/latest** prices via Fintacharts REST (on-demand)
- Pulls **realtime** prices via Fintacharts WebSocket (background) and caches/persists them

## Endpoints
- `GET /api/assets`
- `GET /api/prices?symbols=EUR/USD,GOOG`
  - Returns:
    - `data`: array of `{ symbol, price, updatedAt }`
    - `unsupported`: requested symbols not present in DB

Swagger UI is available at `/swagger`.

## Configuration
All configuration is in `MagniseTask/appsettings.json` and can be overridden by environment variables.

### Supported assets seed
Edit `SupportedAssets` in `MagniseTask/appsettings.json`. On startup, any missing assets are inserted into DB.

### Fintacharts integration
This project uses the same credentials and base URLs as in the provided Postman **Test environment** and Postman collection.

Required config keys (environment-variable form shown):
- `Fintacharts__BaseUrl` (Postman: `URI`, default `https://platform.fintacharts.com`)
- `Fintacharts__Realm` (Postman token request uses `fintatech`)
- `Fintacharts__ClientId` (Postman token request uses `app-cli`)
- `Fintacharts__Username` / `Fintacharts__Password` (Postman: `USERNAME` / `PASSWORD`)

Historical price calls:
- Token endpoint (POST): `/identity/realms/{realm}/protocol/openid-connect/token`
- Resolve symbol → instrumentId (GET): `/api/instruments/v1/instruments?provider=oanda&kind=forex&symbol=EUR/USD`
- Latest historical bar (GET): `/api/bars/v1/bars/count-back?...&barsCount=1`

Notes:
- This implementation returns the latest bar close as “price”.
- Realtime WS integration is implemented using `wss://platform.fintacharts.com/api/streaming/ws/v1/realtime?token=ACCESS_TOKEN`.
  - The subscribe message schema is not present in the provided materials; by default `WebSocketSubscribeMode=auto` sends a few common subscription message shapes.
  - If you provide the exact subscribe/payload schema, set `Fintacharts__WebSocketSubscribeMode` accordingly and we can simplify it to the single correct message type.

## Run with Docker
From repo root:

```bash
docker compose up --build
```

Then:
- API: `http://localhost:8080`
- Health: `http://localhost:8080/health`
- Swagger: `http://localhost:8080/swagger`

## Run locally (no Docker)
1. Start Postgres (or change `ConnectionStrings:AppDb` to your DB).
2. Run:

```bash
dotnet run --project MagniseTask/MagniseTask.csproj
```

