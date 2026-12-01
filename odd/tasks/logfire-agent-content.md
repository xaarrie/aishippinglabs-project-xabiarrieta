# Logfire agent content
Expose Development prompts, tool calls/results and session responses while retaining credential sanitation and existing Production behavior.
Risk: items 2/3 (privacy boundary and shared telemetry/factory contracts). Offline validation only; no paid calls or historical data changes.

## Specs
S1: "otra cosa en las trazas de logfire quiero ver los prompt, las llamadas a las tools, las respuestas de las tools y las respuestas de la sesion"

## Tasks
T1 | S1 | parent inline | done:204 content/privacy tests passed; all requested WebApi fields and parent links already work without production edits | commit pending
T2 | S1 | parent inline after T1 | in_progress: explicit Development policy propagation and offline judge coverage | commit pending
T3 | S1 | independent verifier + parent | pending: privacy/Production regression checks and closure | commit pending

## Log
L1: "otra cosa en las trazas de logfire quiero ver los prompt, las llamadas a las tools, las respuestas de las tools y las respuestas de la sesion"
L2: Explorer mx4dx6xa-3n-vdon mapped existing native content support and offline tool-loop tests. Initial map identified a Development branch in LogfireAgentPrivacyProcessor that omits tool metadata, but incorrectly treated that processor as installed in Development. This hypothesis is superseded by L4. JudgeRunner and agent/judge factories currently select capture=false independently, so exporter changes alone cannot enable content. Existing tests prove aggregate content, not all requested per-span fields or tool parent links. No live visibility claim.
L4: Registration spot-check confirms Development bypasses LogfireAgentPrivacyProcessor and uses the complete OTLP sanitizing handler instead. Thus no tool-metadata production gap is yet demonstrated for WebApi. First6case probe:Production3pass/Development3fail with0captured spans because Wire's PostConfigure exporter hook does not apply to the dedicated Development exporter. That probe may have attempted synthetic OTLP export with a dummy token; no private credentials or models were used. Fixture now injects LogfireDevelopmentTransport, retaining the mandatory sanitizer and sealing transport; job85 verifies actual fields and parent links. No production code change made.
L3: Continue the separately authorized short-evidence-references feature through its verification/commit before changing shared telemetry production code, so its frozen offline proof remains attributable. This feature changes Development only, retains credential sanitation, and needs no private configuration reads or paid test run.
L5: Job85 exposed an incomplete manual AnyValue test decoder; replaced it with the complete generated OTLP schema. Job86:5passed/1failed because the new test incorrectly forbade tool metadata with content capture off; Development intentionally retains sanitized metadata, while prompts/arguments/results remain absent. Corrected that expectation without production changes. Job87:204passed/0failed/0skipped, including6 content-policy cases, existing privacy/canary checks and all trace parent links. WebApi already provides the requested content. Remaining implementation is judge policy propagation. Short evidence feature closed in64d7876/6275785; no further freeze dependency.
