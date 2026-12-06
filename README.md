# ShareOrb Backend

A .NET 10 Web API backend for ShareOrb.

## Prerequisites

- .NET 10 SDK
- PostgreSQL 16

## Getting Started

### 1. Clone the repository

```bash
git clone <repository-url>
cd simpleShare_backend
```

### 2. Configure the database

Set the `ConnectionStrings:Default` connection string for your local PostgreSQL instance. The development default in `appsettings.json` uses `localhost:5432` and database `simple_share`.

```bash
dotnet user-secrets set "ConnectionStrings:Default" "Host=localhost;Port=5432;Database=simple_share;Username=postgres;Password=<your-password>"
```

### 3. Configure JWT settings

The development JWT settings are in `appsettings.json`. Set a separate signing key for any shared environment:

```bash
dotnet user-secrets set "JWT:SigningKey" "<your-signing-key>"
```

### 4. Run the application

```bash
dotnet run --launch-profile http
```

The API is available at `http://localhost:5169`. Pending EF Core migrations are applied on startup.

## API Documentation

Swagger UI is available in development mode at `/swagger`.

## Container image & releases

`.github/workflows/publish.yml` builds the Docker image and pushes it to GHCR.

| Trigger | Image tags produced |
|---|---|
| push to `main` | `:latest`, `:sha-<short>` |
| push tag `v1.2.3` | `:1.2.3`, `:1.2`, `:sha-<short>` + a GitHub Release |

Image: `ghcr.io/b0yan-p/simple_share_backend`

`:latest` is the moving tag the deployment follows. `:sha-<short>` is immutable -
that is the one to pin when rolling back a bad `:latest`.

### Cutting a release

```bash
git checkout main && git pull
git tag v0.2.0
git push origin v0.2.0
```

Release notes are generated automatically. **They list merged pull requests
only** - commits pushed straight to `main` do not appear as entries, and are
covered only by the "Full Changelog" compare link. Work through PRs if the
changelog should be readable.

### Building locally

```bash
docker build -t simpleshare-api .
```

### Pulling

The package is private and inherits this repository's permissions, so a pull
needs a personal access token (classic) with the `read:packages` scope:

```bash
echo "$PAT" | docker login ghcr.io -u YOUR_GITHUB_USERNAME --password-stdin
docker pull ghcr.io/b0yan-p/simple_share_backend:latest
```

Publishing itself needs no token - the workflow uses the built-in
`GITHUB_TOKEN`.

## Tech Stack

- .NET 10
- ASP.NET Core Web API
- Entity Framework Core 10
- PostgreSQL
- ASP.NET Core Identity
- JWT Authentication
- Swagger/OpenAPI

## Project Structure

```
simpleShare_backend/
├── Data/                    # Database context
├── Migrations/              # EF Core migrations
├── Models/                  # Domain models
│   └── Identity/            # Identity models
├── Properties/              # Launch settings
├── Program.cs               # Application entry point
├── appsettings.json         # Configuration
└── simpleShare_backend.csproj
```

## License

MIT
