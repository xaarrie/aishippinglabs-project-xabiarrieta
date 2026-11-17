# Fact evidence budget policy

Fact reconciliation and fact research permit at most four attempted fact searches per operation, or a lower configured limit. Seed, cached, invalid and native binding attempts count; read, result, evidence and provider limits remain separate. Review fitting trials reuse one operation-wide seed search instead of issuing a query per trial. This is bounded lexical recall, not exhaustive history.

A real exhausted budget returns `BudgetExceeded` without evidence; it is not an empty successful result or a complete delivery. Native tools return a small control object without evidence. Public fact endpoints return a non-success response with `code: "BudgetExceeded"`. Ignoring a control result cannot authorize an answer, acceptance, invalidation, revision or proposal. Existing pending state remains unchanged. Adaptive sizing probes may still select a fitting complete or partial page; a probe that does not fit is not itself a delivered failure.
