# CREO SPACE

Agency operating system and production management for advertising agencies and production houses: Jira-style project management plus shoot scheduling, editor scheduling and creative reviews.

**Stack:** C# / .NET 10 · .NET MAUI Blazor Hybrid · MudBlazor · ASP.NET Core · Hot Chocolate GraphQL · Strawberry Shake · PostgreSQL · EF Core · SignalR · ASP.NET Core Identity · Quartz.NET · Docker

## Quick start

```bash
docker run -d --name creo-db -e POSTGRES_PASSWORD=postgres -p 5432:5432 postgres:16-alpine
dotnet tool restore

# API (auto-migrates in Development)
ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/CreoSpace.Api --urls http://localhost:5199

# UI in a browser (development preview of the app UI)
dotnet run --project src/CreoSpace.DevHost --urls http://localhost:5200

# Tests (needs PostgreSQL; override with CREO_TEST_DB)
dotnet test tests/CreoSpace.Tests
```

Native apps: `dotnet workload install maui`, then `dotnet build -t:Run -f net10.0-android` (or `-ios`, `-maccatalyst`, `-windows10.0.19041.0`) in `src/CreoSpace.App`.

Server deployment: `cp .env.example .env`, fill in the secrets, then run `docker compose up -d --build`.

**Full setup, architecture, permission matrix and the remaining-work plan: [docs/HANDOVER.md](docs/HANDOVER.md).**

## Screenshots

See `docs/screenshots/`: sign-in, overview, Kanban, shoot schedule, mobile, task panel, backlog & sprints, projects, settings.

## Layout

| Path | What |
|---|---|
| `src/CreoSpace.Domain` | Entities and pure business rules |
| `src/CreoSpace.Data` | EF Core context, tenant filters, migrations |
| `src/CreoSpace.Application` | Module services: all permissions and business logic |
| `src/CreoSpace.Api` | GraphQL, auth endpoints, files, SignalR hub, background jobs |
| `src/CreoSpace.UI` | Shared Razor UI and design system |
| `src/CreoSpace.App` | .NET MAUI host (Windows, macOS, Android, iOS) |
| `src/CreoSpace.DevHost` | Development-only browser preview |
| `tests/CreoSpace.Tests` | Unit and integration tests (real PostgreSQL) |
| `deploy/` | Backup and restore scripts |

`CreoSpace.Server.slnf` opens everything except the MAUI app, for Linux or CI machines without the MAUI workload.
