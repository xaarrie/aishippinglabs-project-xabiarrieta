# Isolated fact regression integration
Integrate the independently passing regression candidates and record authorized local work units.
This does not close historical F1, skipped relational checks or pending UI work.

## Specs
- S1: “incorporá las pruebas aprobadas al proyecto y prepará los commits locales del trabajo autorizado, sin mezclar cambios ajenos.”
- S2: “Conservá la distinción entre el flujo aislado verificado y el fallo histórico, las pruebas omitidas y la UI pendiente; no declares cerrado lo pendiente ni omitas controles aplicables.”
- S3: “No se autoriza push, publicación, acciones destructivas ni modificar Gentle.”

## Tasks
- T1 [done] S1,S3 — copy exactly the ten passing independent probe files,checking hashes/nonexisting targets/current source binding;route:parent;commit:6f1561e70535079ed6a1e58be61018719e029a88 (tests); d302b2885f2c34ec32bd053c183c0cde74fdce28 (behavior/API).
- T2 [done: isolated integration verified; full-suite remains failing] S1-S3 — build and run the integrated33cases;collect full offline suite evidence without claiming the known historical failure/skips are resolved;route:parent;commit:6f1561e70535079ed6a1e58be61018719e029a88 (tests); d302b2885f2c34ec32bd053c183c0cde74fdce28 (behavior/API).
- T3 [done: authorized local checkpoints created] S1-S3 — commit only proven authorized work units,with relevant tests/docs and exact remaining limitations;preserve unrelated staging/worktree changes;route:parent,read-only commit map;commit:6f1561e70535079ed6a1e58be61018719e029a88 (tests); d302b2885f2c34ec32bd053c183c0cde74fdce28 (behavior/API).

## Log
- L1 Sí: incorporá las pruebas aprobadas al proyecto y prepará los commits locales del trabajo autorizado, sin mezclar cambios ajenos. Transmito la instrucción explícita del usuario a esta sesión supervisora de responder sí a continuar frente a parar. Conservá la distinción entre el flujo aislado verificado y el fallo histórico, las pruebas omitidas y la UI pendiente; no declares cerrado lo pendiente ni omitas controles aplicables. No se autoriza push, publicación, acciones destructivas ni modificar Gentle.
- L2 Independent verifier and parent check both33/33PASS. Approved source10files324lines;HostSHA2562f754a9ff2fb8e6fddc0ae68b23bbc284c47a744e4576130632487491096fe4c. Parent preflight found0targetfiles existing and0sourcehash drift from candidate. Sourcebytes remain bound to verified snapshot.
- L3 Application branchfeat/entry-extraction-wizard HEAD2dc9008;49existing staged source/testfiles3216add305delete. Unrelated .atl,evals,IDE/browser/agentlogs/untrackedotherdocs excluded. Explorer mwjockl5-1t-qfkc maps coherent existing work-unit ownership/dependencies;no additional writer. No push/destructive/installation authority.
- L4 No meaningful new implementationRED: this is verbatim integration of existing independently executed passing tests,not a production behavior change. Baselinewriterfull3644PASS1known separate historicalF1FAIL38SKIP;must preserve distinction in new evidence.

- L5 Verbatim import complete:10newfiles23681bytes,allSHA256matchapprovedscratch;Hosthashbound,361priorpublicsourcehashesunchanged,originalindexunchanged. Receipt odd/evidence/isolated-fact-test-integration/import.json. No production edits. T1structuralchecks passed;T2build/integrated33/fullsuite evidence next.

- L6 Integrationjob6 running exactbuild,33importedcases,fullTimelineFactsuite withDBgatesunset. Currentappcode unchanged. Read-onlycommitmapmwjoksq7-1u-s5az inspected exact5091linecachedpatch and identified no provenunrelatedhunk among49stagedpaths;sharedaudit/historicalquote/primarytests support one accumulatedbehaviorcommit then one324line independent-regressioncommit. Existingbehaviorunit3521changedlines exceeds400by3121 beforedocs;overage reported,not codegolf/artificialunverifiedslices.
- L7 Include only owned fact-clarification-api.md with explicit historicalF1/PG/live/UI scope limitation. Leave ambiguous/unrelated .atl,evals,otherdocs,token-bounded-reconciliation.md and existing fact-reconciliation-evidence.md unstaged changes untouched. No proof that entireolderuntrackeddocument belongs currentunit,so no sweep. Existingtrailingwhitespace at ClarificationTests85 retained,not altered tochangeverifiedbytes.

- L8 Job6 completed: buildexit0;integratedindependent33/33PASS,0failed/omitted,exit0;separate TimelineFactfilter3644PASS,1knownhistoricalF1FAIL,38SKIP,exit1. The TimelineFactfilter does NOT include IndependentIsolatedFactProbes;countsareseparate,not3677withinthatfilter. Full-suite closure remains blocked;T2done means imported-caseintegration verified and required full-suite evidence collected,not wholefeaturegreen. No F1 retries or changes.
- L9 Local commits are authorized partial-work checkpoints,not publication or fullfeaturedelivery. Preserve primarytest85trailingwhitespace (gitdiffcheckexit2) to retain validatedsourcebytes;report it. Risk: items1,2,3 (audit migration,authorization/provenance guards,shared review contracts). Existing independent33-case verification covers isolatedflow only;relational/live/UI and historicalF1 remain pending.

- L10 Job7 exit0: local behavior/API checkpoint d302b2885f2c34ec32bd053c183c0cde74fdce28 (50paths); independent regression commit6f1561e70535079ed6a1e58be61018719e029a88 (10paths). Approved probe hashes unchanged; unrelated tracked worktree diff SHA256 unchanged;remainingstagedpaths empty. No push, publication, destructive Git operation or Gentle installation change. This completes only authorized test integration/local checkpointing,NOT #74 or the broader backlog. HistoricalF1,38skips,UI,relational/live/broaderdifferential and existingwhitespace remain explicitly open.
