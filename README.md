# AuthGraph

The application project and Docker configuration are in `src/`.

Build the application from the repository root:

```sh
dotnet build src/authgraph.csproj
```

Start the application and its PostgreSQL database with Docker Compose:

```sh
docker compose -f src/docker-compose.yaml up --build
```

Run the identity API and validator tests:

```sh
dotnet test tests/AuthGraph.Tests/AuthGraph.Tests.csproj
```

The HTTP tests use EF Core's in-memory provider, so they do not require PostgreSQL.
They do not verify PostgreSQL constraints or concurrent-write behavior.
