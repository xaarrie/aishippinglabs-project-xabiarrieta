# Application bootstrap and readiness

[Español](demo-readiness-es.md) · [Linux stack](containers.md)

`PROJECT_TIMELINE_DEMO=true` opts into creating the synthetic `SYNTHETIC-DEMO` project and its primary timeline through the existing project service. It requires the existing active bootstrap administrator, never promotes or changes accounts, and leaves any existing project with that code untouched. The seed creates no entries, facts or provider jobs. PostgreSQL project creation uses the service's existing transaction; in-memory tests do not prove relational rollback or concurrent startup safety.

`GET /health/ready` is anonymous and returns only `ready` (200) or `not ready` (503), depending on database reachability after initialization. It does not prove login or full application functionality. `dotnet ProjectTimeline.UI.WebApi.dll --health-probe` checks this endpoint at loopback port 8080 and returns exit 0/1 without starting another API instance.

Readiness answers a narrow operational question: after initialization, can the application reach its database? For example, a ready response alone does not tell a reviewer whether an account can sign in or whether the demo contains fact data.

Focused verification: 9 bootstrap/readiness tests passed, including disabled/inactive/non-admin guards and exception sanitization. An isolated Linux run observed readiness, login and demo reads across restarts; a separate empty database with demo disabled returned no projects. A stale demoted admin bearer received 403 and an inactive bearer 401; see [runtime evidence](../odd/evidence/linux-docker-runtime-20261129.md). The parent confirmed fresh build and offline suite job-6: exit 0, 5,806 passed, 27 skipped and zero failed. A fresh database also passed readiness, login and demo reads; after `down` and `up --no-build --wait`, the parent observed the same demo IDs. Full container acceptance remains pending.
