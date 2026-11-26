# Application bootstrap and readiness

[Español](demo-readiness-es.md) · [Linux stack](containers.md)

`PROJECT_TIMELINE_DEMO=true` opts into creating the synthetic `SYNTHETIC-DEMO` project and its primary timeline through the existing project service. It requires the existing active bootstrap administrator, never promotes or changes accounts, and leaves any existing project with that code untouched. The seed creates no entries, facts or provider jobs. PostgreSQL project creation uses the service's existing transaction; in-memory tests do not prove relational rollback or concurrent startup safety.

`GET /health/ready` is anonymous and returns only `ready` (200) or `not ready` (503), depending on database reachability after initialization. It does not prove login or full application functionality. `dotnet ProjectTimeline.UI.WebApi.dll --health-probe` checks this endpoint at loopback port 8080 and returns exit 0/1 without starting another API instance.

Focused verification: 9 bootstrap/readiness tests passed, including disabled/inactive/non-admin guards and exception sanitization. The full suite has a separately documented Windows file-sharing failure; Linux/container acceptance remains pending.
