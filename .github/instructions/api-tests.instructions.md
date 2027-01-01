---
applyTo: "tests/AuthGraph.Tests/**/*.cs"
---

# API tests

- Add focused xUnit tests under `tests/AuthGraph.Tests/` for the behavior being
  introduced or fixed. Follow the existing HTTP tests' `WebApplicationFactory`
  and isolated database patterns where suitable.
- Cover relevant successful requests, validation failures, missing records,
  conflicts, and endpoint-specific edge cases. Verify response status, body,
  and `Location` when they are part of the contract.
- For soft delete, verify the record remains persisted, `DeletedAt` is set,
  normal reads hide it, and any additional domain state is preserved.
- The existing HTTP test factories replace DbContext configuration with EF
  InMemory without registering `AuditableInterceptor`. Explicitly register it
  on the test DbContext when testing interceptor-driven behavior. Ensure test
  setup does not accidentally change the timestamps being asserted.
- EF InMemory does not prove PostgreSQL constraints, foreign-key behavior,
  filtered indexes, or concurrency. Use PostgreSQL-backed verification when
  the behavior requires it and the environment permits; otherwise report the
  limitation.
- Do not weaken existing tests or silently skip failing checks. Run the
  relevant tests and report the actual results.
