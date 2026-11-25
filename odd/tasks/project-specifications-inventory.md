# Project specifications inventory

## Objective
Create plain-text specifications matching the existing `Specifications/` examples, grounded in current project code, and a separate set of deliberately contradictory inputs for reconciliation testing.

## Scope and constraints
- Preserve the eight existing, untracked user-provided specification files.
- Cover implemented product behavior across the project; distinguish incomplete behavior and uncertainty from verified behavior.
- Put deliberate contradiction fixtures in a separate directory and make their testing purpose clear without undermining the contradictions.
- Do not include credentials or secrets in new artifacts.
- No commits without explicit user authorization.

## Tasks
- [x] S1: Inventory source and create additional specifications grounded in implementation.
- [x] S2: Create distinct contradiction fixtures and document expected conflicts.
- [x] S3: Verify coverage, evidence, separation, and preserve existing files.

## Verification
Passive text artifacts: test-first is not applicable. Check specification content and source evidence, directory separation, and Git diff/status. Record limitations and any skipped checks.

## Progress
S1 completed: six specifications in `Specifications/9.*` through `14.*` cover project access, artifacts, facts, search, and merge review. Writer confirmed source reference paths; coverage is broad but not exhaustive. Application tests were not run for passive documentation. Native assessment was unassessable because untracked paths require explicit declaration; independent verification is required. No commit: user did not explicitly request one.

S2 completed: eight distinct nonempty synthetic inputs and an answer key in `SpecificationsWithContradictions/`; semantic reconciliation has not been executed. Assessment remains unassessable because of untracked files and requires independent verification. No commit: user did not explicitly request one.

S3 completed: independent verifier confirmed reference paths, spot-checked key claims and verified all four contradiction pairs, but did not establish exhaustive coverage. Corrected an identified Reviewer authorization exception and checked it against `Services.cs`. Synthetic reconciliation and application tests were not run. No commit: user did not explicitly request one.
