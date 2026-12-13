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

import tempfile
import unittest
import xml.etree.ElementTree as ET
from pathlib import Path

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
    ET.SubElement(root, f"{{{TRX_NAMESPACE}}}ResultSummary", {"outcome": summary})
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


if __name__ == "__main__":
    unittest.main()
