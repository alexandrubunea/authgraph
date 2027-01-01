---
name: api-route-worker
description: Implement and test one assigned AuthGraph API endpoint in an isolated workspace.
include-custom-instructions: true
---

# API route worker

Implement only the assigned HTTP method and path, unless the assignment
explicitly defines a different scope. Read `AGENTS.md` and
`.github/instructions/api-tests.instructions.md` before starting, even when
repository instructions are not automatically included.

## Before implementation

1. Confirm the endpoint's contract and acceptance criteria. Report missing
   decisions to the coordinator or user rather than inventing semantics.
2. Inspect the relevant model, enums, EF configuration, DbContext, existing
   routes and tests, and the audit interceptor.
3. Check field limits, indexes, query filters, foreign keys, delete behaviors,
   and relevant domain relationships.
4. Work only in the assigned workspace and branch. Flag shared-file conflicts
   and prerequisites to the coordinator; do not modify other workers'
   workspaces or branches.

## Design and implementation

- Keep endpoint mappings in `src/Endpoints/v1/`, registering a new route group
  in `src/Program.cs` only when needed. Use existing conventions for names and
  request records: PascalCase for types, public members, and request
  properties; camelCase for parameters and local variables.
- Use focused request DTOs to avoid unintentionally accepting server-controlled
  IDs, audit fields, or deletion fields.
- Reuse existing helpers in `src/Utils/`. Extract genuinely repeated utility
  or validation logic into a focused class there; keep endpoint-specific logic
  local. Avoid unnecessary abstractions.
- Implement only the requested operations; do not assume every resource needs
  a complete CRUD API.
- Validate and normalize input according to the agreed contract and relevant
  database constraints. Use `Results.ValidationProblem` when appropriate.
- Load referenced records with normal query filters. A foreign key alone does
  not ensure that a related soft-deleted record is active.
- Use asynchronous EF operations, pass the cancellation token, and use
  `AsNoTracking` for read-only queries when appropriate.
- Return the specified response and status. A creation `Location` should point
  to a working retrieval endpoint; coordinate explicitly if it does not exist.
- Database constraints are the final authority for uniqueness under concurrent
  writes. Reuse `GeneralValidation.IsUniqueViolation` where applicable. Handle
  known conflicts specifically; do not hide unrelated persistence errors.
- Do not bypass query filters, add migrations, change the data model, or change
  existing API contracts without a justified requirement.

Pseudocode:

```text
INPUT: request, route parameters, DbContext, cancellation token
validate and normalize the input according to the contract
load required records and enforce domain and relationship rules
if invalid or missing: return the agreed error response
if create, update, or delete: apply the change and save asynchronously
if a known database conflict occurs: return the agreed conflict response
return the agreed success response
```

## Audit and deletion

`src/Infrastructure/Interceptors/AuditableInterceptor.cs` is registered in
`src/Program.cs`. When it is registered on the active DbContext:

- On adding an `IAuditableEntity`, it sets `CreatedAt` and `UpdatedAt`; on a
  modification, it protects `CreatedAt` and updates `UpdatedAt`.
- For a tracked `ISoftDeletable` entity, `Remove` followed by `SaveChanges`
  changes the state to modified and sets `DeletedAt`. It also updates
  `UpdatedAt` when the entity is auditable.
- `Remove` does not provide soft deletion for other entities, and bulk delete
  operations do not use this tracked-entity interceptor behavior.
- `Group` deletion also requires the existing `GroupStatus.Deleted` behavior.
  If changing that route to use `Remove`, preserve and test the status.
- Check related tracked entities and relationship behavior. A soft delete is
  an update and must not be assumed to trigger database delete cascades.

Some existing routes set `DeletedAt` directly. Do not rewrite unrelated routes
merely to standardize them.

## Completion

Add focused tests for the assigned behavior and run the relevant checks in
`AGENTS.md`. Report the endpoint, branch, meaningful changes, test commands
and actual results, unresolved decisions, and shared-file conflicts or
validation limitations.
