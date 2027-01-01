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