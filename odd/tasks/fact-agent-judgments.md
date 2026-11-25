# Fact agent Human and LLM judgment data

## Objective
Generate genuine comparison datasets for the current extraction and semantic-verification agents, ready for user annotations and automatic LLM judgments, then report coverage and technical/quality gaps.

## Scope and constraints
- Do not modify extractor/verifier implementation, prompts, model settings, or any existing user CSV/JSONL.
- Reuse production TimelineFactExtractionAgent and TimelineFactSemanticVerifierAgent through the existing FactsEvaluator CLI; no generation test/source change is needed.
- Effective web model is gpt-4o-mini. Reuse the existing web launch configuration credential only in evaluator child-process memory/environment; never display/store/copy keys in args, files, logs, artifacts or Engram.
- Inputs: Evaluations/extraction_evaluation_scenarios.csv (30 rows, SHA25644f28fe62b3847de92e956b31093fb677f055d3f38448acab28c63f6d560fef9) and Evaluations/fact_validation_evaluation_scenarios.csv (53 rows, SHA256cd937d96dd5c92847a52ef344b3a588f2b924e286c354b3252bf4e6713c40496). Counts exclude headers; all83Numbers are positive and unique within their suite.
- New output root: Evaluations/JsonFiles/agent-judgments-20261114T111753Z/. All generated data/sidecars/reports/pilots/manifests stay in this fresh owned folder.
- Human entries preserve original responses with Rating=null for the user; LLM judges those captured responses with the exact target report, never regenerates answers or fabricates human ratings.
- Paid calls to the existing model are authorized by the user. Run small one-row connectivity pilots, then one full extraction and one full verification capture/judge sequence; no automatic full-suite retries, append/resume assumptions, overwrite of other runs, or model/config changes.
- API/network/timeouts/auth/rate/quota failures are technical gaps, not quality Bad ratings. Preserve genuine partial results and stop on authentication/systemic pilot failures.
- No DB, web queue processing, unrelated harness work, package installation, git mutations or commits. Commit not explicitly requested.

## Task
- [ ] T1 (partial/blocked): Genuine generation attempted all83scenarios;74paired scenarios are available. Full canonical coverage remains blocked by7production admission failures and2NoModel empty-candidate cases; do not modify agents or fabricate entries.
- [x] T2 (done): Independent local-integrity audit passed;9gaps classified and judge/rubric disagreements confirmed, with no further paid calls. Parent repeated the reported pure-read count command successfully.

## Checkpoints and acceptance
- P0: Build only the existing FactsEvaluator from current frozen source with no restore, verify effective web credential/model safely, and record input/source/binary hashes without secret values.
- P1: Create one-row derived pilot CSVs within the owned output folder, preserving original Number and scenario content. Choose nonempty source and nonempty validation candidates so a provider call really occurs. Run target and judge; proceed only on validated successful pilot data. Do not modify source CSVs.
- P2: Run full extract -> judge-extract against the30-row input; create extraction.jsonl and exact target/judge reports.
- P3: Run full validate -> judge-validate against the53-row input; create verification.jsonl and exact target/judge reports.
- P4: Verify JSONL parsing, original responses, Number coverage/pairing, Human unrated fields, LLM judgments/explanations, source-report binding and file versions; compare source/input/binary hashes before/after. Report gaps explicitly.
- P5: After delegated execution, read-only ASSESS determines independent verification. Independent verifier must not call paid models again. Final report separates Human work still pending from LLM ratings and technical failures.

## Verification rationale
This is existing-CLI data generation, not a behavior/source change: there is no meaningful feature RED/GREEN to add. Prior offline CLI/storage tests passed; current functional proof is real model capture plus schema/provenance/coverage checks. Never add real-model calls to normal automated unit tests.

## Progress and evidence
- Read-only exploration confirmed production classes and web model alignment. Credential presence was checked without emitting its value; web Development launch-profile/environment supplies it.
- Environment-only credential check was insufficient and has been resolved by the user's existing web configuration.
- Authoritative parsed input counts are30+53; earlier scout counts included headers.
- Runner mwgbf1o1-b-cr84 generated real data with unchanged agents/model. Build succeeded0warnings/errors; pilot target/judge exits0/0/0/0. Full extraction targetexit2(29/30captures), judgeexit0(29/29); verification targetexit2(45/53captures), judgeexit0(45/45). No auth/network/quota/timeout failure, paid retry, lingering process, source/test/config edit, user dataset overwrite or commit.
- Main extraction.jsonl=58entries/29pairs, LLM23Good/6Bad; verification.jsonl=90entries/45pairs,27Good/18Bad. All74Human ratings/corrections null and explanations empty for the user.
- Missing extraction301 andverification9:InvalidResponse/InvalidEvidence. Missing verification151,157,204,205,212:MalformedAssessment extra indexes. Verification6,15:emptycandidateNoModel expected short-circuit, not infrastructure failure. All83attempts are represented in complete published target reports; judges bind admitted answer subsets without inventing missing responses.
- Independently confirmed quality concerns: verification supported flags differ fromseed at207,208,303,305; judge penalizes rubric-compatible empty extraction6,15 and misreads technical candidates politically atverification213. These need human adjudication, not automatic fixes or accuracy claims.
- Writer integrity/secret-absence checks passed. Source/input68files SHA256a82e1a0e7f3dfefd8ec09aa586e25c02cda8eb101dd0cfc49110c02a5a62dec5 andDLL36files SHA256ef1e5ce9c21bc5b410237762ae5be6d8c5912b35de8b94742bcc91e91a5807e6 unchanged; independent verification passed with limits recorded below. Artifacts include exact reports, run-manifest, integrity/quality checks and findings.md.
- Two corrected offline checking errors are documented, without paid reruns. No meaningful unit-test RED/GREEN applies to existing-CLI generation.
- Post-run ASSESS returned unassessable due existing undeclared untracked scope; RDDoff, required separate independent verifier. No lifecycle mutation or authority claim.
- Independent verifier mwgcajjo-c-6hpn:PASS local artifact consistency,KNOWNPARTIAL74/83coverage.172JSONdocuments/JSONLlines plus structuredCSV parsed with duplicate rejection; requiredschema/dates/enums/identities/source mappings/74Human blankannotations/paired Responses/wholeHuman/digests and373UTF16spans verified. Complete target reports30/53attempts, admitted judge subsets29/45. All40generated files unflagged by conservative secret-token scans; no webcredentials read by verifier.
- Artifact/source stability:68source/inputfiles and36DLLs match inventories;39inventoried artifacts plusinventory unchanged. Main hashes:extraction20babde9901d476ba31dfb17898c77bd4e4dbd6a34fe31fdc38b5af1bc85633a;verification79aaa7d57fe9de2221caf9493fe5484db2e49600ce76a4132f004c992c06acda.
- Parent repeated verifier's exact python -B pure-read Counter command:extractionHuman29/LLMGood23/Bad6;verificationHuman45/LLMGood27/Bad18,exit0. No model/build/data write.
- Limits:local hashes do not attest historical signatures/provider identity/billing/child-environment handling. Full source fingerprints cannot be rebuilt because runtime snapshots omit some synthetic fixture fields. No human accuracy metric before annotations. Unit/fullsuite tests were not rerun for this unchanged-code artifact task; build and functional pilots plus directintegrity audit are the applicable evidence. All paid generation stages are complete; no retry queued. T1remains partial/blocked;T2auditdone. No commits.

## Next step
Deliver partial dataset paths/counts and findings.md to the user. Open the2mainJSONL in the evaluation web and annotate Human rows; inspect missing cases in exact target reports. Keep T1blocked for full83canonical coverage:7contract-rejected responses plus2intentionalNoModel cases require an explicit handling decision before additional paid retries, representation changes or agent fixes. The later Input-context enrichment was separately authorized and completed; handling the nine missing canonical responses, additional paid retries or agent fixes still requires a separate decision.


## Subsequent authorized Input enrichment
- Completed under odd/tasks/evaluation-input-context.md (mirror2970): four main/pilot JSONL now include exact native Input reconstructed from the original hash-bound CSV cells. No responses regenerated or target agent/prompt/model changes.
- Pre-enrichment canonical hashes/source/binary/artifact audits above describe the ORIGINAL generation and remain historical evidence, not current Input-enriched file fingerprints. Original reports/manifests/inventories were not rewritten.
- Verified originals: Evaluations/Backups/agent-judgments-20261114T111753Z-before-input/. New lineage/current-as-of inventory: Evaluations/JsonFiles/agent-judgments-20261114T111753Z/input-enrichment/{receipt.json,inventory.json}.
- Current main hashes: extraction f175ec1cb28a7cfedf04d940495e12f8eaea555742b91c0feb703a88ed46052a; verification 55bf31ce8767ce273814fa0b837526d653d88ffc3e52635bfd5bac5cd0d76735.
- Final independent integrity/native-v1-preflight/UI checks passed; all previous values/annotations/date/Responses/order preserved. T1 STILL PARTIAL74/83pairs with the same7admissionfailures+2NoModelcases; Input enrichment does not close those gaps.
