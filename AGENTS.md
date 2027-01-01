# AuthGraph repository guidance

AuthGraph is an ASP.NET Core Minimal API using .NET 10, EF Core, and PostgreSQL.
Inspect the current code before making changes; existing examples and diagrams
are useful context, not a substitute for the requested behavior.

## Repository map

- `src/Program.cs`: dependency registration and versioned API route groups.
- `src/Endpoints/v1/`: endpoint mappings and request records.
- `src/Models/`, `src/Enums/`, `src/Interfaces/`: domain types and contracts.
- `src/Infrastructure/AuthGraphDbContext.cs`: DbSets and EF configuration loading.
- `src/Infrastructure/Configurations/`: relational constraints, relationships,
  indexes, conversions, and query filters.
- `src/Infrastructure/Interceptors/AuditableInterceptor.cs`: audit timestamps
  and tracked soft deletes.
- `src/Migrations/`: database schema history.
- `src/Utils/`: reusable validation helpers.
- `tests/AuthGraph.Tests/`: xUnit tests, including HTTP integration tests.
- `src/docs/diagrams/`: domain context; verify details against the code.

## General rules

- Follow the existing C# and Minimal API conventions. Keep changes focused and
  preserve existing API behavior unless the task explicitly changes it.
- Before implementing behavior, inspect the relevant model, configuration,
  endpoint, tests, and persistence rules. Respect database constraints and
  existing query filters.
- Reuse existing utilities. Place genuinely shared validation or utility logic
  in focused classes under `src/Utils/`; keep route-specific logic local.
- Do not add a migration, change the data model, or alter unrelated routes
  unless the task requires it.
- Treat overlapping edits to shared files as coordination points when working
  in parallel. Do not overwrite another worker's changes.
- Add focused tests for new or changed behavior. Follow
  `.github/instructions/api-tests.instructions.md` when working on tests,
  including in environments that do not load path-specific instructions.

## Validation

Run the relevant checks from the repository root:

```sh
dotnet build src/authgraph.csproj
dotnet test tests/AuthGraph.Tests/AuthGraph.Tests.csproj
```

The existing HTTP tests use EF Core InMemory. They do not establish PostgreSQL
constraint, relational, or concurrent-write behavior. Report actual results
and any checks that could not be performed.
