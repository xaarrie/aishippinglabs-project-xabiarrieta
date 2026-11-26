"""Offline integrity checks, not a model-quality evaluator."""

import contextlib
import copy
import csv
import hashlib
import io
import json
from pathlib import Path
import tempfile
import unittest

import generate_fact_evaluation_scenarios as generator


class GeneratorPrimitiveTests(unittest.TestCase):
    """Check the generator's filtering, CSV encoding, and file comparison in isolation."""

    # Altering only excluded lines must leave both the content and its digest unchanged.
    def test_sanitization_precedes_content_and_digest_and_retains_coordinates(self):
        lines = [f'line {i}\r\n' for i in range(1, 19)]
        for index in range(9, 15):
            lines[index] = f'SYNTHETIC-SECRET-{index}\r\n'

        text, digest, coordinates = generator.sanitized_text_and_hash(iter(lines), [(10, 15)])
        expected = ''.join(lines[:9] + lines[15:])
        self.assertNotIn('SYNTHETIC-SECRET', text)
        self.assertEqual(expected, text)
        self.assertEqual(hashlib.sha256(expected.encode()).hexdigest(), digest)
        self.assertEqual(list(range(1, 10)) + [16, 17, 18], coordinates)

        changed = [line.replace('SYNTHETIC-SECRET', 'DIFFERENT-SECRET') for line in lines]
        self.assertEqual((text, digest, coordinates), generator.sanitized_text_and_hash(iter(changed), [(10, 15)]))

    # Round-trip punctuation, Unicode, and a literal newline within a CSV field.
    def test_conventional_csv_escaping_unicode_and_fixed_newlines(self):
        row = dict(zip(generator.HEADERS, [
            '1', '¿Qué, "exactamente"?\nOtra línea', 'schema', 'positive',
            '{"source":"á\\r\\n"}', '{}', '[]', '{}',
        ]))
        encoded = generator.encode_csv([row])
        self.assertTrue(encoded.startswith(b'Number,Question,Category,Type,Input,Expected,SourceReferences,Assertions\n'))
        self.assertEqual([row], list(csv.DictReader(io.StringIO(encoded.decode(), newline=''))))
        self.assertEqual(encoded, generator.encode_csv([row]))

    # A different expected payload must report a mismatch, not repair the fixture.
    def test_readonly_byte_comparison_detects_bad_mutant_without_rewriting(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / 'synthetic.csv'
            path.write_bytes(b'positive')
            self.assertTrue(generator.files_match(Path(directory), {'synthetic.csv': b'positive'}))
            self.assertFalse(generator.files_match(Path(directory), {'synthetic.csv': b'mutant'}))
            self.assertEqual(b'positive', path.read_bytes())
            self.assertFalse(generator.files_match(Path(directory), {'missing.csv': b'positive'}))


class DatasetIntegrityTests(unittest.TestCase):
    """Check the generated seed contracts and their checked-in byte representation."""

    @classmethod
    def setUpClass(cls):
        """Build the shared baseline in memory; tests that mutate it make copies."""
        cls.datasets = generator.build_datasets()

    def verify_rows(self, datasets):
        """Check row shape, input digests, candidate indexes, and literal control quotes."""
        for name, rows in datasets.items():
            numbers = [int(row['Number']) for row in rows]
            self.assertEqual(len(numbers), len(set(numbers)))
            self.assertTrue(all(number > 0 for number in numbers))

            for row in rows:
                self.assertEqual(set(generator.HEADERS), set(row))
                input_value = json.loads(row['Input'])
                expected = json.loads(row['Expected'])
                assertions = json.loads(row['Assertions'])
                references = json.loads(row['SourceReferences'])

                self.assertEqual(1, expected['version'])
                self.assertTrue(expected['allowAdditionalGroundedClaims'])
                self.assertEqual(generator.digest(input_value['source']['content']), assertions['inputContentSha256'])
                self.assertTrue(row['Question'].startswith('¿'))
                self.assertTrue(references)

                # Validation describes every candidate in input order; extraction has none.
                if name == generator.VALIDATION:
                    self.assertEqual(
                        list(range(len(input_value['candidates']))),
                        [item['candidateIndex'] for item in expected['candidates']],
                    )
                    if 'mutation' in assertions:
                        self.assertFalse(expected['candidates'][0]['supported'])
                        self.assertTrue(expected['candidates'][0]['expectedIssues'])
                        self.assertNotEqual(assertions['controlCandidate'], input_value['candidates'][0])
                else:
                    self.assertEqual([], input_value['candidates'])
                    self.assertIsNone(expected['disposition'])

                # A control may quote a saved answer as well as the source title or body.
                if 'controlCandidate' in assertions:
                    quote = assertions['controlCandidate']['sourceQuote']
                    literal_sources = [input_value['source']['title'], input_value['source']['content']]
                    literal_sources += [answer['answer'] for answer in input_value['clarifications']]
                    self.assertTrue(any(quote in source for source in literal_sources), row['Number'])

    # Prove the checks reject both stale provenance and a falsely passing rubric.
    def test_fixture_integrity_and_bad_source_or_all_pass_rubric_mutants(self):
        self.verify_rows(self.datasets)

        changed = copy.deepcopy(self.datasets)
        row = changed[generator.VALIDATION][0]
        value = json.loads(row['Input'])
        value['source']['content'] = 'Unrelated replacement'
        row['Input'] = generator.json_cell(value)
        with self.assertRaises(AssertionError):
            self.verify_rows(changed)

        changed = copy.deepcopy(self.datasets)
        row = next(row for row in changed[generator.VALIDATION] if 'mutation' in json.loads(row['Assertions']))
        value = json.loads(row['Expected'])
        value['candidates'][0] = generator.expectation()
        row['Expected'] = generator.json_cell(value)
        with self.assertRaises(AssertionError):
            self.verify_rows(changed)

    # Each alternative must be a standalone extraction input, not merged with a baseline.
    def test_all_regular_sources_and_eight_independent_alternatives(self):
        for rows in self.datasets.values():
            paths = {ref['path'] for row in rows for ref in json.loads(row['SourceReferences'])}
            regular = {f'Specifications/{profile.filename}' for profile in generator.PROFILES}
            self.assertTrue(regular.issubset(paths))
            self.assertEqual(8, len([path for path in paths if path.startswith('SpecificationsWithContradictions/')]))
            self.assertFalse(any('README' in path for path in paths))

        for row in self.datasets[generator.EXTRACTION]:
            references = json.loads(row['SourceReferences'])
            if row['Type'] == 'alternative-source':
                self.assertEqual(1, len(references))
                self.assertNotIn('Specifications/', references[0]['path'])

    # Compare an empty source with a generic title and a title that supports a claim.
    def test_truly_empty_input_is_separate_from_both_title_only_cases(self):
        extraction = {int(row['Number']): row for row in self.datasets[generator.EXTRACTION]}
        validation = {int(row['Number']): row for row in self.datasets[generator.VALIDATION]}
        self.assertEqual({'title': '', 'content': ''}, json.loads(extraction[6]['Input'])['source'])

        for number in (15, 16):
            self.assertIn(number, extraction)
            self.assertIn(number, validation)
            self.assertEqual('', json.loads(validation[number]['Input'])['source']['content'])

        self.assertEqual([], json.loads(validation[15]['Input'])['candidates'])
        self.assertTrue(json.loads(validation[16]['Expected'])['candidates'][0]['supported'])

    # Pin a reviewed reading of line 119, not the wording of any future model response.
    def test_source1_multiplicity_permission_does_not_require_two_timelines(self):
        source = generator.Source.read(generator.ROOT, 'Specifications/1.ProjectTimeline.txt')
        quote = 'A Project can have multiple timelines but only one main timeline.'
        self.assertEqual(quote, source.line(119))
        permitted = 'A project may have multiple timelines, but no more than one may be its main timeline.'
        controls = (
            ('A project with one timeline is allowed; multiple timelines are permitted, not required.', True),
            ('A project must have at least two timelines.', False),
        )

        # The canonical CSV must preserve the same distinction as a fresh generation.
        for name, generated in self.datasets.items():
            with (generator.ROOT / 'evals' / name).open(encoding='utf-8', newline='') as stream:
                canonical = list(csv.DictReader(stream))
            for origin, rows in (('generated', generated), ('canonical', canonical)):
                with self.subTest(suite=name, origin=origin):
                    row = next(row for row in rows if row['Number'] == '1')
                    expected = json.loads(row['Expected'])
                    self.assertIn(permitted, expected['requiredAnchors'])
                    self.assertNotIn('A project has multiple timelines but exactly one main timeline.', expected['requiredAnchors'])
                    for claim, supported in controls:
                        location = 'preservedSemantics' if supported else 'forbiddenAnchors'
                        self.assertIn(claim, expected[location])
                        self.assertNotIn(claim, expected['requiredAnchors'])
                    if name == generator.VALIDATION:
                        candidate = json.loads(row['Input'])['candidates'][0]
                        self.assertEqual(permitted, candidate['claim'])
                        self.assertEqual(quote, candidate['sourceQuote'])
                        self.assertEqual(candidate, json.loads(row['Assertions'])['controlCandidate'])
                        self.assertTrue(expected['candidates'][0]['supported'])

    # Check that the same exclusions and sanitized digest reach every reference to source 1.
    def test_source1_coordinates_and_sanitized_hash_only(self):
        source = generator.Source.read(generator.ROOT, 'Specifications/1.ProjectTimeline.txt')
        ref = source.reference(((16, 28),))
        self.assertFalse(set(range(10, 16)) & set(source.original))
        self.assertFalse(set(range(30, 34)) & set(source.original))
        self.assertEqual([[1, 9], [16, 29], [34, source.original[-1]]], ref['originalRanges'])
        self.assertEqual([[10, 22]], ref['anchorSanitizedRanges'])
        self.assertEqual(hashlib.sha256(source.content.encode()).hexdigest(), ref['sanitizedSha256'])

        for row in self.datasets[generator.EXTRACTION] + self.datasets[generator.VALIDATION]:
            for reference in json.loads(row['SourceReferences']):
                if reference['path'] == source.path:
                    self.assertEqual(ref['sanitizedSha256'], reference['sanitizedSha256'])
                    self.assertEqual(ref['excludedRanges'], reference['excludedRanges'])

    # Swapping the claim must change the expected support without changing the quote or source.
    def test_contradiction_pairs_have_positive_controls_and_both_swapped_negatives(self):
        rows = {int(row['Number']): row for row in self.datasets[generator.VALIDATION]}
        for index in range(8):
            positive, negative = rows[101 + index], rows[151 + index]
            control = json.loads(positive['Input'])['candidates'][0]
            bad = json.loads(negative['Input'])['candidates'][0]
            # Toggling the low bit selects the other side of this adjacent pair.
            peer = json.loads(rows[101 + (index ^ 1)]['Input'])['candidates'][0]
            self.assertEqual(control['sourceQuote'], bad['sourceQuote'])
            self.assertEqual(peer['claim'], bad['claim'])
            self.assertNotEqual(control['claim'], bad['claim'])
            self.assertTrue(json.loads(positive['Expected'])['candidates'][0]['supported'])
            self.assertFalse(json.loads(negative['Expected'])['candidates'][0]['supported'])
            self.assertEqual(json.loads(positive['Input'])['source'], json.loads(negative['Input'])['source'])

    # Replay each recorded field replacement instead of trusting its mutation label.
    def test_mutations_apply_to_real_controls_and_cover_all_issue_names(self):
        issues = set()
        for row in self.datasets[generator.VALIDATION]:
            assertions = json.loads(row['Assertions'])
            expected = json.loads(row['Expected'])
            issues.update(issue for item in expected['candidates'] for issue in item['expectedIssues'])
            mutation = assertions.get('mutation', {})
            if mutation.get('kind') != 'field-replacements':
                continue

            control = copy.deepcopy(assertions['controlCandidate'])
            source = json.loads(row['Input'])['source']['content']
            for operation in mutation['operations']:
                self.assertIn(operation['old'], control[operation['field']])
                self.assertNotEqual(operation['old'], operation['new'])
                control[operation['field']] = control[operation['field']].replace(operation['old'], operation['new'])
                # Wrong dates, actors, quantities, roles, scope and citations are not source-backed.
                self.assertNotIn(operation['new'], source)
            self.assertEqual(control, json.loads(row['Input'])['candidates'][0])

        self.assertEqual({'Numeric', 'Date', 'Actor', 'Negation', 'Unsupported'}, issues)
        multi = next(row for row in self.datasets[generator.VALIDATION] if row['Number'] == '206')
        self.assertEqual({'Numeric', 'Date'}, set(json.loads(multi['Expected'])['candidates'][0]['expectedIssues']))

    # Only the saved answer establishes the missing owner; the question and feedback do not.
    def test_saved_answer_support_is_distinct_from_question_or_feedback(self):
        rows = {int(row['Number']): row for row in self.datasets[generator.VALIDATION]}
        for number in (301, 302, 304):
            expected = json.loads(rows[number]['Expected'])
            self.assertFalse(expected['candidates'][0]['supported'])
            self.assertEqual('NeedsClarification', expected['disposition'])

        answered = json.loads(rows[303]['Input'])
        self.assertEqual(answered['clarifications'][0]['answer'], answered['candidates'][0]['sourceQuote'])
        self.assertTrue(json.loads(rows[303]['Expected'])['candidates'][0]['supported'])
        self.assertNotIn('Nela is the pilot owner.', answered['source']['content'])

        ambiguity = json.loads(rows[305]['Expected'])
        self.assertEqual('AmbiguousReference', ambiguity['questions'][0]['reason'])
        self.assertEqual('MissingInformation', json.loads(rows[301]['Expected'])['questions'][0]['reason'])

    # Exercise both CLI branches against scratch artifacts, leaving canonical files untouched.
    def test_output_dir_regeneration_check_is_readonly_and_canonical_hashes_do_not_change(self):
        canonical = generator.ROOT / 'evals'
        before = {name: hashlib.sha256((canonical / name).read_bytes()).hexdigest() for name in generator.ARTIFACTS}

        with tempfile.TemporaryDirectory() as directory, \
                contextlib.redirect_stdout(io.StringIO()), \
                contextlib.redirect_stderr(io.StringIO()):
            self.assertEqual(0, generator.main(['--output-dir', directory]))
            for name in generator.ARTIFACTS:
                self.assertEqual((canonical / name).read_bytes(), (Path(directory) / name).read_bytes())
            self.assertEqual(0, generator.main(['--check', '--output-dir', directory]))

            # Corrupt one scratch artifact and show that --check leaves it untouched.
            target = Path(directory) / generator.EXTRACTION
            target.write_bytes(target.read_bytes() + b'bad mutant')
            bad = target.read_bytes()
            self.assertEqual(1, generator.main(['--check', '--output-dir', directory]))
            self.assertEqual(bad, target.read_bytes())
            self.assertEqual(set(generator.ARTIFACTS), {path.name for path in Path(directory).iterdir()})

        self.assertEqual(before, {name: hashlib.sha256((canonical / name).read_bytes()).hexdigest() for name in generator.ARTIFACTS})


if __name__ == '__main__':
    unittest.main()
