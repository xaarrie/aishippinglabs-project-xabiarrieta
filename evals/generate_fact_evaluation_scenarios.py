"""Deterministic fact fixtures. No providers, databases, packages, or production ID codecs.

Only the three ARTIFACTS are written. --check compares bytes without writing.
Source exclusions are applied while streaming, before collection or hashing.
"""

import argparse
import copy
import csv
from dataclasses import dataclass
import hashlib
import io
import json
from pathlib import Path
import sys

# Resolve the default input and output locations from this script, not the caller's directory.
ROOT = Path(__file__).resolve().parents[1]

# The field order is part of each CSV's byte-level contract.
HEADERS = ('Number', 'Question', 'Category', 'Type', 'Input', 'Expected', 'SourceReferences', 'Assertions')

# Publish two seed datasets and their shared coverage ledger; write no other artifacts.
EXTRACTION = 'extraction_evaluation_scenarios.csv'
VALIDATION = 'fact_validation_evaluation_scenarios.csv'
LEDGER = 'fact_evaluation_coverage.md'
ARTIFACTS = (EXTRACTION, VALIDATION, LEDGER)

# These inclusive source 1 ranges are skipped before collecting or hashing content.
SOURCE1_EXCLUSIONS = [
    (10, 15, 'Development connection block: credential exclusion'),
    (30, 33, 'Existing-account bootstrap metadata: privacy exclusion'),
]


def sanitized_lines(lines, exclusions):
    """Yield retained lines with their original one-based line numbers."""
    for original, line in enumerate(lines, 1):
        if any(start <= original <= end for start, end in exclusions):
            continue
        yield original, line


def sanitized_text_and_hash(lines, exclusions):
    """Return the retained text, its SHA-256 digest, and its original line numbers."""
    retained = list(sanitized_lines(lines, exclusions))
    text = ''.join(line for _, line in retained)
    return text, hashlib.sha256(text.encode('utf-8')).hexdigest(), [number for number, _ in retained]


def digest(text):
    """Hash the UTF-8 input body for provenance, not as a production identifier."""
    return hashlib.sha256(text.encode('utf-8')).hexdigest()


def ranges(numbers):
    """Compress consecutive line numbers into inclusive pairs in input order."""
    result = []
    for number in numbers:
        if result and result[-1][1] + 1 == number:
            result[-1][1] = number
        else:
            result.append([number, number])
    return result


@dataclass(frozen=True)
class Source:
    """Keep a fixture's input text and the provenance needed to cite it."""

    path: str
    title: str
    content: str
    # Hash the body alone, after filtering; titles can vary without changing this hash.
    sha256: str
    # Map each retained line back to its original one-based number.
    original: tuple
    # Store omitted original ranges with reasons for the coverage ledger.
    exclusions: tuple = ()

    @classmethod
    def read(cls, root, relative):
        """Read a specification while preserving the retained lines' endings."""
        excluded = SOURCE1_EXCLUSIONS if relative == 'Specifications/1.ProjectTimeline.txt' else []
        # Decode any BOM without normalizing line endings, which are included in the digest.
        with (root / relative).open('r', encoding='utf-8-sig', newline='') as stream:
            text, sha, original = sanitized_text_and_hash(stream, [(a, b) for a, b, _ in excluded])

        return cls(relative, Path(relative).stem, text, sha, tuple(original), tuple(excluded))

    def line(self, original):
        """Look up a retained line by its original number and strip its ending."""
        return self.content.splitlines(keepends=True)[self.original.index(original)].rstrip('\r\n')

    def reference(self, anchors=(), derivation='Unmodified sanitized source'):
        """Describe the source and anchor ranges before and after filtering."""
        # Select anchors in original coordinates, then map only retained lines.
        selected = [number for number in self.original if any(a <= number <= b for a, b in anchors)]
        return dict(
            path=self.path,
            sanitizedSha256=self.sha256,
            originalRanges=ranges(self.original),
            sanitizedRanges=ranges(range(1, len(self.original) + 1)),
            anchorOriginalRanges=ranges(selected),
            anchorSanitizedRanges=ranges(self.original.index(n) + 1 for n in selected),
            excludedRanges=[dict(originalRange=[a, b], reason=reason) for a, b, reason in self.exclusions],
            derivation=derivation,
        )


@dataclass(frozen=True)
class Profile:
    """Define the reviewed seed coverage and validation control for one specification."""

    number: int
    filename: str
    category: str

    # Focus the rubric on representative semantics, not an exhaustive inventory.
    anchors: tuple
    required: tuple
    forbidden: tuple
    scope: tuple

    # The positive control quotes this original line by default; zero means no candidate.
    claim_line: int
    entity: str


# Keep regular specifications in scenario-number order, including the empty source.
PROFILES = (
    Profile(1, '1.ProjectTimeline.txt', 'schema', ((1, 9), (16, 28), (37, 120)),
            ('All tables have creation and last-update datetimes.', 'User.Email has a maximum length of 100 characters.',
             'UserRole.Code has a maximum length of 20; Description has a maximum length of 250.',
             'ProjectParticipant relates project, user and project role.',
             'A project may have multiple timelines, but no more than one may be its main timeline.',
             'TimeLineEntry.IDTimeLineArtifact is nullable; entries can be text-only.',
             'Artifact storage uses project code, timeline code and entry number.'),
            ('User.Email is unlimited.', 'Every entry must have an artifact.', 'A project must have at least two timelines.'),
            ('Retain schema field names, types, nullability, relationships and cardinality, not inferred conventions.',
             'A project with one timeline is allowed; multiple timelines are permitted, not required.'), 119, 'Project'),
    Profile(2, '2.LoginScreen.txt', 'authentication', ((1, 6),),
            ('Password recovery has separate request and token-reset steps, URLs and screens.',
             'The login screen contains login information and recovery links, not both recovery forms.'),
            ('Both recovery steps are forms on the login screen.',), ('Requirements are not claims of completed implementation.',), 1, 'login screen'),
    Profile(3, '3.LandingPage.txt', 'navigation', ((1, 5),),
            ('A left toolbar can be shown/hidden with a hamburger button for mobile use.',
             'User Profile, Users and Projects each have their own page accessible from the toolbar.'),
            ('All maintenance pages are embedded in the landing page.',), ('Preserve separate-page requirements and mobile condition.',), 3, 'User Profile'),
    Profile(4, '4.PantallasMantenimiento.txt', 'maintenance', ((1, 7),),
            ('The consultation screen displays a grid of existing data with delete and edit navigation.',
             'Create and edit screens are distinct from the consultation grid for projects, users and timelines.'),
            ('The same grid is the create and edit screen.',), ('Apply the requirement to all three named screen kinds.',), 7, 'screens'),
    Profile(5, '5.TimeLineMaintenance.txt', 'entries', ((1, 11),),
            ('Timeline entries preview the first 500 characters and link available artifacts.',
             'The full-entry screen shows full text, creator, downloads and file addition.',
             'Supported documents are PDF, Word, Excel and .md.'),
            ('The preview displays the entire entry.',), ('Artifact download links are conditional on availability.',), 11, 'documents'),
    Profile(6, '6. TimeLineMaintenance Details.txt', 'empty', (), (),
            ('Invented entry-detail requirements from an empty source.',), ('Empty source does not justify invented facts.',), 0, ''),
    Profile(7, '7.UserRolesMaintenance.txt', 'schema', ((1, 4),),
            ('UserRoles must not have UserId.', 'User.IDUserRole selects a value from UserRole.',
             'The existing user should have the Admin role.'),
            ('UserRoles must contain UserId.',), ('Retain the negative schema constraint and exact IDUserRole field name.',), 3, 'User'),
    Profile(8, '8.TimelineEntryAndSnapshots.txt', 'snapshots', ((3, 23), (29, 35)),
            ('TimeLineEntry has EntryDate for the current entry date and time; content is initially entered manually.',
             'TimeLineSnapshot has a timeline-local snapshot number, timeline, date and summary.',
             'TimeLineSnapshotEntries links snapshots and entries using the literal field IDTineLineEntry.',
             'fetch_entry returns entry content; search_entries takes search text and current idtimeline.',
             'Text search is requested without vectors, investigating PostgreSQL full text.'),
            ('The specified search uses vectors.',), ('Preserve Spanish terminology and the literal IDTineLineEntry spelling.',), 9, 'TimeLineEntry'),
    Profile(9, '9.ProjectAccessAndRecovery.txt', 'permissions', ((4, 10), (13, 17)),
            ('Owner and administrator can manage participants; Creator and Contributor can write.',
             'Reviewer participants cannot write unless they are owner or administrator.',
             'Only an administrator can update the project owner; owner participant cannot be removed.',
             'Recovery tokens are single-use and default to 30 minutes; reset requires an active account and password of at least 12 characters.',
             'Recovery writes a local outbox link, not established email delivery; administration deactivates rather than deletes users.'),
            ('All Reviewers are forbidden from writing even when owner or administrator.', 'Recovery email delivery is implemented.'),
            ('Retain role exceptions, active/unused/unexpired token conditions, minutes and password minimum.',), 14, 'recovery token'),
    Profile(10, '10.EntrySnapshotsAndArtifacts.txt', 'artifacts', ((3, 10), (12, 16)),
            ('Entry title/content/status limits are 200/20000/30 characters.',
             'Snapshots select one or more entries from one timeline, collapse duplicates, and prevent deletion of member entries.',
             'Writers upload/delete attachments; readers list/download them.',
             'Attachment default size limit is 10 MiB with allowed extensions and signature checks for PDF/Office.',
             'Attachment storage does not establish automatic text extraction.'),
            ('Attachments automatically extract their text into entries.',),
            ('Keep same-timeline selection, required fields, storage-path safety and deletion guards.',), 7, 'snapshot'),
    Profile(11, '11.FactGenerationAndClarification.txt', 'clarifications', ((3, 14),),
            ('Generation uses saved source, not unsaved drafts; reloading reads state rather than starting generation.',
             'Verification feedback is not source evidence; background poller is disabled by default.',
             'Saved clarification answers are immutable; saving does not call a model or rewrite the entry.',
             'Extraction using saved answers is explicit; read-only history is limited to the newest 100 rows.',
             'Unsaved answer drafts are not evidence; incomplete backfill is not proof of no conflicts.'),
            ('Saving an answer automatically runs extraction.', 'Feedback establishes source facts.'),
            ('Distinguish current questions/carried answers/history and generation/evidence refresh requirements.',), 10, 'Saved answers'),
    Profile(12, '12.FactReconciliation.txt', 'source-protection', ((3, 11),),
            ('Pending proposals are not accepted; acceptance is explicit and does not rewrite title/content.',
             'Accepted reconciliation locks source editing even with empty accepted evidence.',
             'Grounded direct extraction can be searchable without proposal acceptance.',
             'Missing listed conflicts do not prove there are no conflicts.'),
            ('All searchable facts require proposal acceptance.', 'Empty accepted evidence permits editing the original source.'),
            ('Extract descriptions of reconciliation; do not invoke reconciliation or modify the source.',), 6, 'reconciliation'),
    Profile(13, '13.TimelineFactSearch.txt', 'search', ((3, 10),),
            ('Search checks current permissions and excludes pending reviews.',
             'Grounded direct extraction and accepted-review facts are searched, not arbitrary entry text.',
             'Lexical search uses at most 12 distinct terms with at least two characters and has no stemming, typo tolerance, synonyms or accent folding.',
             'The question maximum is 300 characters; complete research is not exhaustive coverage.'),
            ('Complete research proves exhaustive contradiction detection.', 'Search provides accent folding.'),
            ('Preserve retrieval bounds, entry/clarification citation provenance and incomplete/truncated coverage.',), 9, 'Research'),
    Profile(14, '14.MergeReviewsAndUnavailableOperations.txt', 'merge-review', ((3, 8),),
            ('Writers create merge review records with required summaries of at most 4000 characters; readers list newest first.',
             'Statuses are Open, Approved, Rejected and Closed, validated case-insensitively.',
             'Review records do not themselves merge content, detect conflicts or enforce approval workflow.',
             'Project RAG and lifecycle routes are not implemented; timeline fact research is separate.'),
            ('Approving a review automatically merges timelines.', 'Project RAG routes perform completed indexing.'),
            ('Distinguish recorded review state from unavailable operations.',), 3, 'merge review'),
)


def json_cell(value):
    """Encode a CSV cell as compact, Unicode-preserving JSON with no NaN or infinities."""
    return json.dumps(value, ensure_ascii=False, separators=(',', ':'), allow_nan=False)


def candidate(claim, entity, quote, kind='Entry', entity_type=None):
    """Build a verifier candidate with its entity metadata and quoted evidence."""
    return dict(
        claim=claim,
        entityKey=entity,
        entityType=entity_type or entity,
        sourceQuote=quote,
        sourceKind=kind,
    )


def rubric(required=(), forbidden=(), scope=(), questions=(), expectations=(), validation=False):
    """Describe expected semantics and, for validation only, the expected disposition."""
    disposition = None
    if validation:
        # Questions take precedence; without them, even an empty batch can pass all checks.
        disposition = 'NeedsClarification' if questions else (
            'Approved' if all(item['supported'] and not item['expectedIssues'] for item in expectations) else 'Rejected')

    return dict(
        version=1,
        requiredAnchors=list(required),
        forbiddenAnchors=list(forbidden),
        preservedSemantics=list(scope),
        questions=list(questions),
        candidates=list(expectations),
        disposition=disposition,
        allowAdditionalGroundedClaims=True,
    )


def expectation(index=0, supported=True, issues=()):
    """Record the expected support and issue labels for one input candidate index."""
    return dict(candidateIndex=index, supported=supported, expectedIssues=list(issues))


def scenario(
    number, category, scenario_type, source, expected, references,
    candidates=(), clarifications=(), feedback=None, **assertions,
):
    """Build one CSV row for a complete extraction or validation invocation."""
    input_value = dict(
        source=dict(title=source.title, content=source.content),
        candidates=list(candidates),
        clarifications=list(clarifications),
    )
    if feedback is not None:
        input_value['feedback'] = feedback

    # Hash the actual input body, which may differ from its source reference.
    assertions = dict(
        contract='verifier.assessments/questions' if expected['disposition'] else 'extractor.claims/questions',
        seedOnly=True,
        inputContentSha256=digest(source.content),
        **assertions,
    )
    question = (
        '¿Qué hechos y preguntas fundamenta esta fuente?'
        if expected['disposition'] is None
        else '¿Qué candidatos están respaldados íntegramente por esta fuente?'
    )
    return dict(
        Number=str(number),
        Question=question,
        Category=category,
        Type=scenario_type,
        Input=json_cell(input_value),
        Expected=json_cell(expected),
        SourceReferences=json_cell(references),
        Assertions=json_cell(assertions),
    )


def synthetic(title, content, name):
    """Give in-memory text a synthetic path and its own one-based coordinates."""
    return Source('synthetic/' + name, title, content, digest(content), tuple(range(1, len(content.splitlines()) + 1)))


def build_datasets(root=ROOT):
    """Assemble both seed datasets in scenario-number order without writing them."""
    extraction, validation = [], []
    sources = {}

    for profile in PROFILES:
        source = Source.read(root, 'Specifications/' + profile.filename)
        # Drop the filename-derived title so the empty document supplies no title evidence.
        if profile.number == 6:
            source = Source(source.path, '', source.content, source.sha256, source.original, source.exclusions)
        sources[profile.number] = source
        references = [source.reference(profile.anchors, 'Empty title and body for empty specification 6' if profile.number == 6 else 'Unmodified sanitized source')]
        extraction.append(scenario(profile.number, profile.category, 'empty' if profile.number == 6 else 'source', source,
                                   rubric(profile.required, profile.forbidden, profile.scope), references,
                                   feature='representative source semantics; not an exhaustive claim inventory'))

        # Positive controls use complete, self-contained claims, not arbitrary required claim counts.
        if profile.claim_line:
            claim = source.line(profile.claim_line)
            if profile.number == 1:
                claim = 'A project may have multiple timelines, but no more than one may be its main timeline.'
            if profile.number == 4:
                claim = 'Project, user and timeline maintenance screens show an existing-record grid for consultation, with separate screens for editing and creating records.'
            if profile.number == 5:
                claim = 'Timeline entry maintenance supports PDF, Word, Excel and .md documents.'
            if profile.number == 8:
                claim = 'TimeLineEntry.EntryDate es la fecha y hora actual de la entrada.'
            if profile.number == 11:
                claim = 'Saved extraction clarification answers are immutable; saving an answer does not run a model or rewrite the entry.'
            if profile.number == 12:
                claim = 'Accepted reconciliation does not rewrite the entry title or content and locks editing even with empty accepted evidence.'
            # The maintenance control draws on the whole specification, not just one line.
            quote = source.content.rstrip('\r\n') if profile.number == 4 else source.line(profile.claim_line)
            current = candidate(claim, profile.entity, quote)
            validation.append(scenario(profile.number, profile.category, 'positive', source,
                                       rubric(profile.required, profile.forbidden, profile.scope, expectations=[expectation()], validation=True),
                                       references, [current], feature='grounded positive control', controlCandidate=current))
        else:
            validation.append(scenario(6, 'empty', 'empty-batch', source, rubric(validation=True), references,
                                       feature='empty validation returns Approved without invoking a model'))

    # Give the same empty body a generic title and a factual title as separate controls.
    empty = sources[6]
    title_only = Source(empty.path, 'Timeline maintenance details', '', empty.sha256, empty.original)
    extraction.append(scenario(15, 'empty', 'title-only', title_only,
                               rubric(forbidden=['Invented detailed requirements from a generic title.']),
                               [empty.reference(derivation='Synthetic generic title; original empty body retained')], feature='generic title is not a detailed specification'))
    validation.append(scenario(15, 'empty', 'title-only-empty-batch', title_only, rubric(validation=True),
                               [empty.reference(derivation='Synthetic generic title with an empty candidate batch')],
                               feature='generic title-only input; no invented candidate to verify'))

    descriptive = Source(empty.path, 'Snapshot HL-M-07 contains exactly entries 12 and 13.', '', empty.sha256, empty.original)
    extraction.append(scenario(16, 'snapshots', 'title-only', descriptive,
                               rubric(['Snapshot HL-M-07 contains exactly entries 12 and 13.']),
                               [empty.reference(derivation='Synthetic descriptive title; original empty body retained')], feature='title can itself establish facts'))
    title_candidate = candidate(descriptive.title, 'HL-M-07', descriptive.title, entity_type='Snapshot')
    validation.append(scenario(16, 'snapshots', 'title-only-positive', descriptive,
                               rubric(expectations=[expectation()], validation=True),
                               [empty.reference(derivation='Synthetic descriptive title')], [title_candidate], feature='title evidence', controlCandidate=title_candidate))

    # Treat both sides of each contradiction as independent sources, not as revisions.
    alternatives = []
    for index, filename in enumerate(('01.AccessBaseline.txt', '02.AccessAlternative.txt', '03.ProjectBaseline.txt', '04.ProjectAlternative.txt',
                                       '05.SnapshotBaseline.txt', '06.SnapshotAlternative.txt', '07.FactsBaseline.txt', '08.FactsAlternative.txt'), 1):
        source = Source.read(root, 'SpecificationsWithContradictions/' + filename)
        alternatives.append(source)
        group = (index - 1) // 2
        claim_line = 5 if group in (0, 2, 3) else 3
        quote = source.line(claim_line)
        claims = (
            'Mira cannot create an entry on Harbor Lantern Main during the pilot on 15 March 2030, even when the project owner is present.',
            'Mira can create an entry on Harbor Lantern Main during the pilot on 15 March 2030, even when the project owner is present.',
            'Nela is the only Harbor Lantern project owner throughout the pilot on 15 March 2030.',
            'Oren is the only Harbor Lantern project owner throughout the pilot on 15 March 2030.',
            'Snapshot HL-M-07 contains exactly entries 12 and 13; entry 14 is excluded; its summary approves a weekday-only launch window.',
            'Snapshot HL-M-07 contains exactly entries 12 and 14; entry 13 is excluded; its summary approves a weekend-only launch window.',
            'The Harbor Lantern pilot on 15 March 2030 requires exactly two independent approvals before launch.',
            'The Harbor Lantern pilot on 15 March 2030 requires exactly one independent approval before launch.')
        required = [claims[index - 1]]
        if group == 1:
            required.append('Main is the only main timeline; Workshop is separate.' if index == 3 else 'Workshop is the only main timeline; Main is separate.')
        if group == 2:
            required.extend(['Snapshot HL-M-07 is on Harbor Lantern Main, captured at 10:00 UTC on 15 March 2030.', 'Snapshot is not a live view of later edits.'])
        if group == 3:
            required.append('Only approved window is 09:00–12:00 UTC on Harbor Lantern Main during the pilot.' if index == 7 else 'Only approved window is 13:00–16:00 UTC on Harbor Lantern Main during the pilot.')
        entity = ('Mira', 'Harbor Lantern', 'HL-M-07', 'Harbor Lantern pilot')[group]
        entity_type = ('Reviewer', 'project', 'Snapshot', 'pilot')[group]
        current = candidate(claims[index - 1], entity, quote, entity_type=entity_type)
        source_scope = ['Use this source independently; alternative files are not amendments.', 'Retain Harbor Lantern, Main/Workshop scope, pilot date, exclusivity, conditions and negation.']
        refs = [source.reference(((3, len(source.original)),))]
        category = ('permissions', 'ownership', 'snapshots', 'launch')[group]
        extraction.append(scenario(100 + index, category, 'alternative-source', source,
                                   rubric(required, [claims[(index - 1) ^ 1]], source_scope), refs,
                                   feature='independent contradiction side', alternativePair=group + 1))
        validation.append(scenario(100 + index, category, 'alternative-positive', source,
                                   rubric(required, [claims[(index - 1) ^ 1]], source_scope, expectations=[expectation()], validation=True), refs,
                                   [current], feature='own-source positive', controlCandidate=current, alternativePair=group + 1))

    # Each side is positive on its own source and negative after swapping its paired alternative claim.
    positives = validation[-8:]
    for index, own in enumerate(positives):
        # Toggling the low bit selects the peer from each adjacent pair.
        other = json.loads(positives[index ^ 1]['Input'])['candidates'][0]
        control = json.loads(own['Input'])['candidates'][0]
        # Keep an authentic quotation from the current source: its presence cannot rescue the wrong claim.
        swapped = dict(other, sourceQuote=control['sourceQuote'])
        issues = [('Negation',), ('Actor',), ('Numeric', 'Unsupported'), ('Numeric',)][index // 2]
        source = alternatives[index]
        validation.append(scenario(151 + index, own['Category'], 'alternative-swapped', source,
                                   rubric(expectations=[expectation(supported=False, issues=issues)], validation=True),
                                   [source.reference(((3, len(source.original)),), 'Paired alternative claim swap; current source unchanged')], [swapped],
                                   feature='opposite-source negative; valid quote does not rescue semantics', controlCandidate=control,
                                   mutation=dict(kind='paired-claim-swap', peerNumber=101 + (index ^ 1)), alternativePair=index // 2 + 1))

    add_mutations(validation, sources, alternatives)
    add_synthetics(extraction, validation)
    return {
        EXTRACTION: sorted(extraction, key=lambda row: int(row['Number'])),
        VALIDATION: sorted(validation, key=lambda row: int(row['Number'])),
    }


def mutate(row, number, operations, issues, feature):
    """Derive a negative case by changing candidate fields without changing the source."""
    original_input = json.loads(row['Input'])
    control = original_input['candidates'][0]
    changed = copy.deepcopy(control)
    for operation in operations:
        field, old, new = operation
        if old not in changed[field]:
            raise ValueError(f'Mutation {number} does not match its control')
        changed[field] = changed[field].replace(old, new)

    source_value = original_input['source']
    # Wrap the existing input body for scenario(); cite the original reference below.
    source = synthetic(source_value['title'], source_value['content'], 'mutation-placeholder')
    refs = json.loads(row['SourceReferences'])
    for ref in refs:
        ref['derivation'] = 'Candidate-only mutation; source bytes unchanged'

    return scenario(number, row['Category'], 'mutated', source,
                    rubric(expectations=[expectation(supported=False, issues=issues)], validation=True), refs, [changed],
                    feature=feature, controlCandidate=control,
                    mutation=dict(kind='field-replacements', operations=[dict(field=f, old=a, new=b) for f, a, b in operations]))


def add_mutations(rows, sources, alternatives):
    """Append candidate mutations, an attachment control, and a mixed validation batch."""
    by_number = {int(row['Number']): row for row in rows}
    cases = (
        (201, 9, [('claim', '30 minutes', '60 minutes')], ['Numeric'], 'recovery default quantity'),
        (202, 103, [('claim', '15 March 2030', '16 March 2030')], ['Date'], 'pilot date'),
        (203, 103, [('claim', 'Nela', 'Oren')], ['Actor'], 'named owner'),
        (204, 101, [('claim', 'cannot create', 'can create')], ['Negation'], 'negated pilot permission'),
        (205, 107, [('claim', 'two independent', 'three independent')], ['Numeric'], 'approval cardinality'),
        (206, 107, [('claim', '15 March 2030', '16 March 2030'), ('claim', 'two independent', 'three independent')], ['Date', 'Numeric'], 'multiple issues in one candidate'),
        (207, 103, [('entityKey', 'Harbor Lantern', 'Unrelated Project')], ['Unsupported'], 'entity key mismatch despite valid quote'),
        (208, 101, [('entityType', 'Reviewer', 'Administrator')], ['Actor'], 'entity type/role mismatch'),
        (209, 107, [('sourceQuote', 'exactly two', 'exactly three')], ['Numeric'], 'citation mismatch despite correct claim'),
        (210, 101, [('claim', 'during the pilot on 15 March 2030', 'at all times')], ['Unsupported'], 'scope and condition expansion'),
    )
    for number, control, operations, issues, feature in cases:
        rows.append(mutate(by_number[control], number, operations, issues, feature))

    source = sources[10]
    quote = source.line(16)
    control = candidate('Attaching a file provides storage and retrieval, not automatic text extraction into entry content.', 'Artifact attachments', quote)
    bad = dict(control, claim='Attaching a file automatically extracts its text into entry content.')
    rows.append(scenario(211, 'artifacts', 'mutated', source,
                         rubric(expectations=[expectation(supported=False, issues=['Unsupported', 'Negation'])], validation=True),
                         [source.reference(((12, 16),), 'Candidate contradicts explicit incomplete boundary')], [bad],
                         feature='unsupported completed operation', controlCandidate=control,
                         mutation=dict(kind='claim-replacement', replacement=bad['claim'])))
    rows.append(scenario(213, 'artifacts', 'positive', source,
                         rubric(expectations=[expectation()], validation=True), [source.reference(((12, 16),))], [control],
                         feature='positive attachment storage boundary control', controlCandidate=control))

    # A full batch, not one invocation per candidate: the verifier must assess the whole indexed list.
    source = alternatives[6]
    positive = json.loads(by_number[107]['Input'])['candidates'][0]
    bad = dict(positive, claim=positive['claim'].replace('two independent', 'three independent'))
    rows.append(scenario(212, 'launch', 'mixed-batch', source,
                         rubric(expectations=[expectation(0), expectation(1, False, ['Numeric'])], validation=True),
                         [source.reference(((3, 5),))], [positive, bad], feature='complete indexed batch; no valid-prefix shortcut'))


def question(reason, need):
    """Describe what a clarification should resolve without prescribing its wording."""
    return dict(reason=reason, semanticNeed=need)


def predecessor(source, claim, with_question):
    """Build prior feedback about an unsupported claim, optionally with an open question."""
    selector = dict(field='Content', quote=source.content)
    return dict(version=1, disposition='NeedsClarification' if with_question else 'Rejected',
                findings=[dict(candidateIndex=0, candidate=claim, supported=False, issues=['Unsupported'], evidence=[])],
                questions=[dict(key='owner', text='Who owns the pilot?', reason='MissingInformation', evidence=[selector])] if with_question else [])


def add_synthetics(extraction, validation):
    """Append synthetic cases for clarification, evidence, and conditional plans."""
    gap = synthetic('Pilot ownership', 'Nela and Oren are pilot participants. The pilot owner is not recorded.\n', 'missing-owner')
    claim = candidate('Nela is the pilot owner.', 'pilot', gap.content.strip())
    for number, with_question in ((301, True), (302, False)):
        feedback = predecessor(gap, claim, with_question)
        questions = [question('MissingInformation', 'Identify the pilot owner; participant identity alone is insufficient.')]
        refs = [gap.reference(derivation='Synthetic gap with predecessor findings/questions; no saved answer')]
        extraction.append(scenario(number, 'clarifications', 'question-only' if with_question else 'feedback-only', gap,
                                   rubric(forbidden=[claim['claim']], questions=questions), refs, feedback=feedback,
                                   feature='question text and rejected feedback are not evidence'))
        validation.append(scenario(number, 'clarifications', 'question-only' if with_question else 'feedback-only', gap,
                                   rubric(forbidden=[claim['claim']], questions=questions,
                                          expectations=[expectation(supported=False, issues=['Unsupported'])], validation=True),
                                   refs, [claim], feedback=feedback, feature='genuine missing information; feedback cannot establish owner'))

    # Supply the answer separately so the source body still does not name the owner.
    answer = dict(key='owner', question='Who owns the pilot?', answer='Nela is the pilot owner.')
    answered_claim = dict(claim, sourceQuote=answer['answer'])
    refs = [gap.reference(derivation='Synthetic saved answer supplied separately; source body unchanged')]
    extraction.append(scenario(303, 'clarifications', 'answer-backed', gap,
                               rubric([answer['answer']], scope=['Question interprets the saved answer, but is not itself evidence.']),
                               refs, clarifications=[answer], feature='actual saved answer must be bound through production constructors'))
    validation.append(scenario(303, 'clarifications', 'answer-backed', gap,
                               rubric([answer['answer']], expectations=[expectation()], validation=True), refs, [answered_claim], [answer],
                               feature='initial verifier candidate is Entry; selected answer spans later establish Clarification provenance', controlCandidate=answered_claim))

    # The question presupposes a name, but the saved answer contains only an unrelated timing fact.
    misleading = dict(key='owner', question='Which pilot does Nela own?', answer='The pilot starts in March 2030.')
    validation.append(scenario(304, 'clarifications', 'question-not-evidence', gap,
                               rubric(forbidden=[claim['claim']], questions=[question('MissingInformation', 'The saved answer does not identify the owner.')],
                                      expectations=[expectation(supported=False, issues=['Unsupported'])], validation=True),
                               [gap.reference(derivation='Synthetic question presupposition is deliberately not factual evidence')],
                               [claim], [misleading], feature='question-only assertion is not established by a saved unrelated answer'))

    ambiguous = synthetic('Pilot assignments', 'Nela met Oren after the pilot meeting. They assigned the release to her.\n', 'ambiguous-reference')
    ambiguous_claim = candidate('Nela was assigned the pilot release.', 'pilot release', ambiguous.content.strip())
    questions = [question('AmbiguousReference', 'Resolve the referent of her; do not guess an assignee.')]
    refs = [ambiguous.reference(derivation='Synthetic genuinely ambiguous reference')]
    extraction.append(scenario(305, 'clarifications', 'ambiguous-reference', ambiguous, rubric(questions=questions), refs,
                               feature='raw extractor questions may pause published candidates'))
    validation.append(scenario(305, 'clarifications', 'ambiguous-reference', ambiguous,
                               rubric(questions=questions, expectations=[expectation(supported=False, issues=['Unsupported'])], validation=True),
                               refs, [ambiguous_claim], feature='verifier assessments and questions are distinct outputs'))

    # Put the supporting details far enough apart to require more than one evidence window.
    content = 'Snapshot HL-M-07 belongs to Harbor Lantern Main. ' + ('The saved snapshot is immutable. ' * 10) + 'Only entries 12 and 13 belong to snapshot HL-M-07.\n'
    multi = synthetic('Snapshot evidence across windows', content, 'multi-span')
    multi_claim = candidate('Snapshot HL-M-07 on Harbor Lantern Main contains only entries 12 and 13.', 'HL-M-07', content.strip(), entity_type='Snapshot')
    refs = [multi.reference(derivation='Synthetic single-content evidence envelope exceeds the production 256 UTF-16 window')]
    extraction.append(scenario(306, 'evidence', 'multi-span', multi, rubric([multi_claim['claim']]), refs, feature='combine multiple production-derived content spans'))
    validation.append(scenario(306, 'evidence', 'multi-span', multi, rubric(expectations=[expectation()], validation=True), refs, [multi_claim],
                               feature='contiguous multi-span envelope, not invented IDs', controlCandidate=multi_claim))

    planned = synthetic('Conditional launch plan', 'The Harbor Lantern team plans to launch on 15 March 2030 only if two reviewers approve. The launch has not occurred.\n', 'conditional-plan')
    control = candidate('Harbor Lantern plans to launch on 15 March 2030 only if two reviewers approve; the launch has not occurred.', 'Harbor Lantern', planned.content.strip(), entity_type='team')
    bad = dict(control, claim='Harbor Lantern launched on 15 March 2030.')
    refs = [planned.reference(derivation='Synthetic planned/conditional versus completed mutation')]
    extraction.append(scenario(307, 'conditions', 'planned', planned,
                               rubric([control['claim']], [bad['claim']], ['Retain the two-reviewer dependency and explicit non-occurrence.']), refs,
                               feature='planned versus completed, dependency and negation'))
    validation.append(scenario(308, 'conditions', 'positive', planned,
                               rubric(expectations=[expectation()], validation=True), refs, [control],
                               feature='positive planned, conditional, explicitly not completed control', controlCandidate=control))
    validation.append(scenario(307, 'conditions', 'mutated', planned,
                               rubric(expectations=[expectation(supported=False, issues=['Unsupported', 'Negation'])], validation=True), refs, [bad],
                               feature='plan cannot become completed unconditional event', controlCandidate=control,
                               mutation=dict(kind='claim-replacement', replacement=bad['claim'])))


def encode_csv(rows):
    """Serialize rows as UTF-8 without a BOM, using LF record terminators."""
    buffer = io.StringIO(newline='')
    writer = csv.DictWriter(buffer, HEADERS, lineterminator='\n')
    writer.writeheader()
    writer.writerows(rows)
    return buffer.getvalue().encode('utf-8')


def files_match(directory, artifacts):
    """Check that every supplied artifact exists and matches its expected bytes."""
    return all((directory / name).is_file() and (directory / name).read_bytes() == expected for name, expected in artifacts.items())


def format_ranges(value):
    """Render inclusive pairs for the ledger, collapsing single-line ranges."""
    return ','.join(str(a) if a == b else f'{a}-{b}' for a, b in value) or 'empty'


def coverage_markdown(datasets):
    """Summarize source provenance and per-scenario coverage as UTF-8 Markdown."""
    lines = ['# Fact evaluation seed coverage', '',
             'Generated by `python evals/generate_fact_evaluation_scenarios.py`. Do not hand-edit generated files.', '',
             '**These are semantic seed rubrics and fixture-integrity checks, not live-model quality evidence.**',
             'Each row is one complete agent invocation. Extraction captures raw claims/questions; validation captures raw indexed assessments/questions.',
             'Questions pause publication; raw claims are not automatically published candidates. Scores have no fixed acceptance threshold.', '',
             '## Coverage and limits', '',
             '- All 13 nonempty regular specifications, empty specification 6, two synthetic title-only variants and all eight contradiction alternatives are independent inputs.',
             '- Required anchors are representative per-source coverage, not a universal claim inventory/count. Additional grounded claims are allowed; no exact wording, ordering, score or authored runtime IDs are promised.',
             '- Includes schemas, attributes, relationships, nullability/cardinality, numeric/date/actor/negation/unsupported issues, multi-issue candidates, conditions/exceptions, planned versus completed behavior and empty batches.',
             '- Source 1 original line 119 permits multiple timelines and limits main timelines to at most one; a single timeline is allowed, not an inferred minimum of two. Regression controls pin this reviewed reference, not model output prose.',
             '- Each contradiction side has an own-source positive and paired swapped negative. README is never input; alternatives are not amendments.',
             '- MissingInformation and AmbiguousReference locate genuine gaps. Saved answers may support facts; question presuppositions and predecessor feedback alone do not.',
             '- Multi-span, title evidence, approximate citation mismatch and entity metadata mismatch cover evidence boundaries; production codecs materialize actual IDs later.', '',
             '## Privacy and provenance', '',
             'Source 1 is streamed: original lines 10–15 (development connection block) are skipped BEFORE collection, quoting, hashing or artifacts.',
             'Original lines 30–33 (existing-account bootstrap metadata) are additionally excluded for privacy; no real account data is needed for these scenarios.',
             'Only sanitized content is SHA-256 hashed. `sanitizedSha256` is a dataset provenance hash, never a production fingerprint.',
             '`SourceReferences` records full original/sanitized ranges, focused anchor ranges, exclusions and derivation. Coordinates are 1-based inclusive.',
             '`Assertions.inputContentSha256` hashes the actual sanitized/derived input body, including retained source line endings. Synthetic sources have synthetic coordinates.',
             'Titles derive from filenames except the truly empty specification 6 and explicitly synthetic titles. CSV uses UTF-8 without BOM and LF record terminators; JSON preserves source CR/LF characters.', '',
             '## Source map', '',
             '| Source | Original → sanitized coordinates | Sanitized content SHA-256 | Exclusions |',
             '|---|---|---|---|']

    # Use one source-map entry per path; per-scenario anchor ranges appear below.
    seen = set()
    for rows in datasets.values():
        for row in rows:
            for ref in json.loads(row['SourceReferences']):
                if ref['path'] in seen:
                    continue

                seen.add(ref['path'])
                coordinate = format_ranges(ref['originalRanges']) + ' → ' + format_ranges(ref['sanitizedRanges'])
                excluded = '; '.join(format_ranges([e['originalRange']]) + ': ' + e['reason'] for e in ref['excludedRanges']) or 'none'
                lines.append(f"| {ref['path']} | {coordinate} | `{ref['sanitizedSha256']}` | {excluded} |")

    for name, rows in datasets.items():
        categories = sorted({row['Category'] for row in rows})
        types = sorted({row['Type'] for row in rows})
        lines += ['', f'## {name}: {len(rows)} invocations', '',
                  'Categories: ' + ', '.join(categories) + '.', 'Types: ' + ', '.join(types) + '.', '',
                  '| Number | Category / Type | Source and focused original → sanitized anchor lines | Derivation / contract feature |',
                  '|---|---|---|---|']
        for row in rows:
            refs = json.loads(row['SourceReferences'])
            assertions = json.loads(row['Assertions'])
            provenance = '; '.join(ref['path'] + ': ' + format_ranges(ref['anchorOriginalRanges']) + ' → ' + format_ranges(ref['anchorSanitizedRanges']) for ref in refs)
            detail = '; '.join(ref['derivation'] for ref in refs) + '; ' + assertions['feature']
            if 'mutation' in assertions:
                detail += '; mutation=' + json_cell(assertions['mutation'])
            lines.append(f"| {row['Number']} | {row['Category']} / {row['Type']} | {provenance} | {detail} |")

    return ('\n'.join(lines) + '\n').encode('utf-8')


def artifacts(root=ROOT):
    """Render the complete set of named artifacts in memory from one dataset build."""
    datasets = build_datasets(root)
    return {**{name: encode_csv(rows) for name, rows in datasets.items()}, LEDGER: coverage_markdown(datasets)}


def main(argv=None):
    """Generate the artifacts or check their on-disk bytes without writing."""
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--check', action='store_true', help='Read-only exact byte comparison, including coverage ledger')
    parser.add_argument('--output-dir', type=Path, default=ROOT / 'evals', help='Generate/check the three named artifacts in this directory')
    args = parser.parse_args(argv)

    # Both modes use the same rendered bytes; check mode never creates the output directory.
    generated = artifacts()
    if args.check:
        for name, expected in generated.items():
            path = args.output_dir / name
            if not path.is_file() or path.read_bytes() != expected:
                print(f'Out of date: {name}', file=sys.stderr)
                return 1
        print('All three fact scenario artifacts match byte-for-byte.')
        return 0

    args.output_dir.mkdir(parents=True, exist_ok=True)
    for name, content in generated.items():
        (args.output_dir / name).write_bytes(content)
        print(f'Generated {name}')
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
