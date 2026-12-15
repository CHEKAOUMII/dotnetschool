#!/usr/bin/env python3
"""Self-tests for verify_required_tests.py (the TRX mandatory-test gate).

Builds synthetic TRX documents in a temp directory and proves the gate:
  * passes when every required test is present and Passed,
  * fails when a required test is missing,
  * fails when a required test was skipped (NotExecuted),
  * fails when a required test failed,
  * fails when no TRX file exists at all.

Run in CI before the real gate:
    python3 .github/scripts/test_verify_required_tests.py
"""

from __future__ import annotations

import json
import tempfile
import unittest
import xml.etree.ElementTree as ET
from pathlib import Path
from unittest.mock import patch

import verify_required_tests as gate

TRX_NAMESPACE = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"
ET.register_namespace("", TRX_NAMESPACE)


def write_trx(path: Path, results: list[tuple[str, str]], summary: str = "Completed") -> Path:
    root = ET.Element(f"{{{TRX_NAMESPACE}}}TestRun")
    results_element = ET.SubElement(root, f"{{{TRX_NAMESPACE}}}Results")
    for index, (name, outcome) in enumerate(results):
        ET.SubElement(
            results_element,
            f"{{{TRX_NAMESPACE}}}UnitTestResult",
            {
                "testId": f"{index:08d}",
                "testName": name,
                "outcome": outcome,
            },
        )
    status = ET.SubElement(root, f"{{{TRX_NAMESPACE}}}ResultSummary", {"outcome": summary})
    count = str(len(results))
    ET.SubElement(status, f"{{{TRX_NAMESPACE}}}Counters",
                  total=count, executed=count, passed=count, failed="0")
    ET.ElementTree(root).write(path, encoding="utf-8", xml_declaration=True)
    return path


def passing_results() -> list[tuple[str, str]]:
    results = []
    for name in gate.DEFAULT_REQUIRED_TESTS:
        if name in gate.MINIMUM_CASES:
            results.extend((f"{name}(row: {i})", "Passed") for i in range(gate.MINIMUM_CASES[name]))
        else:
            results.append((name, "Passed"))
    # An unrelated passing test must not disturb the gate.
    results.append(("Pencil2.Server.Tests.SomeOtherTest.UnrelatedPass", "Passed"))
    return results


class VerifyRequiredTestsGateTest(unittest.TestCase):
    def setUp(self) -> None:
        self._temp = tempfile.TemporaryDirectory()
        self.addCleanup(self._temp.cleanup)
        self._dir = Path(self._temp.name)

    def evaluate(self, results: list[tuple[str, str]]) -> list[str]:
        trx_path = write_trx(self._dir / "synthetic.trx", results)
        return gate.evaluate([str(trx_path)], list(gate.DEFAULT_REQUIRED_TESTS))

    def test_passing_trx_satisfies_gate(self) -> None:
        failures = self.evaluate(passing_results())
        self.assertEqual([], failures)

    def test_duplicate_theory_row_cannot_replace_a_missing_row(self) -> None:
        method = next(iter(gate.MINIMUM_CASES))
        results = passing_results()
        results.remove((f"{method}(row: 0)", "Passed"))
        results.append((f"{method}(row: 1)", "Passed"))
        self.assertTrue(any(method in failure for failure in self.evaluate(results)))

    def test_failed_teardown_rejects_passing_cases(self) -> None:
        path = write_trx(self._dir / "cleanup.trx", passing_results(), "Failed")
        failures = gate.evaluate([str(path)], gate.DEFAULT_REQUIRED_TESTS)
        self.assertTrue(any("run summary" in failure for failure in failures))

    def test_short_or_similarly_named_test_cannot_replace_required_test(self) -> None:
        required = gate.DEFAULT_REQUIRED_TESTS[0]
        for substitute in (required.split(".")[-1], "Other." + required):
            results = [(substitute if name == required else name, outcome)
                       for name, outcome in passing_results()]
            self.assertTrue(self.evaluate(results))

    def test_missing_required_test_fails_gate(self) -> None:
        missing = (
            "Pencil2.Server.Tests.MultiSchool.HostTests.T23ConcurrentRegistration"
        )
        results = [
            (name, outcome)
            for name, outcome in passing_results()
            if name != missing
        ]
        failures = self.evaluate(results)
        self.assertTrue(
            any(missing in failure for failure in failures),
            f"expected a missing-test failure naming {missing}, got: {failures}",
        )

    def test_skipped_required_test_fails_gate(self) -> None:
        skipped = "Pencil2.Server.Tests.MultiSchool.HostTests.ConcurrentSchools"
        results = [
            (name, "NotExecuted" if name == skipped else outcome)
            for name, outcome in passing_results()
        ]
        failures = self.evaluate(results)
        self.assertTrue(
            any(skipped in failure and "NotExecuted" in failure for failure in failures),
            f"expected a skipped-test failure naming {skipped}, got: {failures}",
        )

    def test_failed_required_test_fails_gate(self) -> None:
        failed = (
            "Pencil2.Server.Tests.MultiSchool.FixtureTests."
            "T29SupportCannotUpdateDeleteOrTruncateAuditEvents"
        )
        results = [
            (name, "Failed" if name == failed else outcome)
            for name, outcome in passing_results()
        ]
        failures = self.evaluate(results)
        self.assertTrue(
            any(failed in failure and "Failed" in failure for failure in failures),
            f"expected a failed-test failure naming {failed}, got: {failures}",
        )

    def test_recovery_tests_are_mandatory_in_the_same_run(self) -> None:
        # Review #7: the logical backup/restore cases run in the hosted
        # postgres19 job; deleting/skipping one must fail the TRX gate even
        # when every other required test passes.
        for missing in (
            "Pencil2.Server.Tests.MultiSchool.Batch11LocalCompletionTests."
            "AgeRoundTripRestoresNonEmptySchoolDatabaseAndPermanentFilesIntoSeparateEmptyDatabase",
            "Pencil2.Server.Tests.MultiSchool.Batch11HttpAfterWalRestoreTests."
            "HttpLoginReadWriteAfterPointInTimeRestoreOfSchoolBWhileSchoolAUnaffected",
            "Pencil2.Server.Tests.MultiSchool.Batch11O04EncryptedBackupTests."
            "O04OneFailingTargetIsIsolatedAndHealthyTargetsStayRecoverable",
            "Pencil2.Migrator.Tests.SchoolOperatorTests."
            "MissingBackupEvidenceBlocksActivationThenResumeAfterRepairDoesNotReplaceDirector",
        ):
            self.assertIn(missing, gate.DEFAULT_REQUIRED_TESTS)
            results = [
                (name, outcome)
                for name, outcome in passing_results()
                if name != missing
            ]
            failures = self.evaluate(results)
            self.assertTrue(
                any(missing in failure for failure in failures),
                f"expected a missing-test failure naming {missing}, got: {failures}",
            )

    def test_missing_trx_file_fails_gate(self) -> None:
        absent = self._dir / "does-not-exist.trx"
        failures = gate.evaluate(
            [str(absent)], list(gate.DEFAULT_REQUIRED_TESTS)
        )
        self.assertTrue(failures)
        self.assertTrue(
            any("ConcurrentSchools" in failure for failure in failures),
            f"expected missing-required-test failures, got: {failures}",
        )

    def acceptance(self, rows, timing=None, summary="Completed"):
        report = write_trx(self._dir / "tests.trx", rows, summary)
        isolated = write_trx(self._dir / "timing.trx",
                             [(gate.TIMING, "Passed")] if timing is None else timing)
        return gate.acceptance_failures(isolated, [str(report)])

    def acceptance_rows(self):
        matrix = json.loads(gate.MATRIX.read_text(encoding="utf-8"))
        return [(name, "Passed") for name in sorted(
            {name for names in matrix.values() for name in names} - {gate.TIMING})]

    def test_exact_acceptance_rows(self):
        rows = self.acceptance_rows()
        self.assertEqual([], self.acceptance(rows))
        index = next(i for i, (name, _) in enumerate(rows) if "(export: True)" in name)
        name, _ = rows.pop(index)
        for substitute in [(name.replace("True", "False"), "Passed"),
                           (name + "Extra", "Passed"), (name, "NotExecuted"), (name, "Failed")]:
            self.assertTrue(self.acceptance(rows + [substitute]))
        self.assertTrue(self.acceptance(rows + [(name, "Passed"), (name, "NotExecuted")]))

    def test_acceptance_requires_isolated_timing_and_successful_summaries(self):
        rows = self.acceptance_rows()
        timing = (gate.TIMING, "Passed")
        for invalid in [[], [rows[0]], [timing, rows[0]], [(gate.TIMING, "NotExecuted")]]:
            self.assertTrue(self.acceptance(rows, timing=invalid))
        self.assertTrue(self.acceptance(rows + [timing]))
        self.assertTrue(self.acceptance(rows, summary="Failed"))

    def test_missing_duplicate_or_contradictory_counters_fail(self):
        for defect in ("absent", "duplicate", "failed", "passed", "notExecuted", "total", "executed"):
            with self.subTest(defect=defect):
                path = write_trx(self._dir / "counts.trx", [(gate.TIMING, "Passed")])
                tree = ET.parse(path)
                summary = tree.find("{*}ResultSummary")
                counters = summary.find("{*}Counters")
                if defect == "absent":
                    summary.remove(counters)
                elif defect == "duplicate":
                    summary.append(counters)
                else:
                    counters.set(defect, "2")
                tree.write(path)
                self.assertTrue(gate.evaluate([str(path)], [gate.TIMING]))

    def test_acceptance_matrix_cannot_omit_a_scenario(self):
        matrix = json.loads(gate.MATRIX.read_text(encoding="utf-8"))
        rows = self.acceptance_rows()
        path = self._dir / "matrix.json"
        with patch.object(gate, "MATRIX", path):
            matrix["T22"] = []
            path.write_text(json.dumps(matrix), encoding="utf-8")
            self.assertTrue(self.acceptance(rows))
            del matrix["T22"]
            path.write_text(json.dumps(matrix), encoding="utf-8")
            self.assertTrue(self.acceptance(rows))


if __name__ == "__main__":
    unittest.main()
