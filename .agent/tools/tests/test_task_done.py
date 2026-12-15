"""R9.1, R9.2, R9.6, R10.1-R10.5: task.py done refuses product changes without tests and spec
changes outside the linked spec."""
import argparse
import json
import os
import unittest

from harness_testlib import TempRepo, index_md, leaf, patch_context_gate, patch_task, run

import context_gate
import task

S = "openspec/specs/"
LINKED = S + "ops/spec.md"
OTHER = S + "harness/spec.md"
GATES = ["ORIENT", "ROUTE", "REQUIREMENT", "SPEC", "SCOPE", "LOCKED"]


class IsTestPathTest(unittest.TestCase):
    def test_server_and_client_test_paths(self):
        for p in ("tests/BoldIdp.UnitTests/X.cs", "tests/BoldIdp.IntegrationTests/Api/YTests.cs",
                  "src/a.test.tsx", "src/b.spec.ts", "src/c/__tests__/d.ts", "src/test/setup.ts",
                  "src/x/test-utils/render.tsx", ".agent/tools/tests/test_task_done.py"):
            self.assertTrue(context_gate.is_test_path(p), p)
            self.assertTrue(task._is_test_path(p), p)

    def test_product_paths(self):
        for p in ("src/BoldIdp.Api/Program.cs", "src/app/a.ts", "tests/README.md", "docs/tests/x.cs",
                  ".agent/tools/task.py"):
            self.assertFalse(context_gate.is_test_path(p), p)


class DoneTest(unittest.TestCase):
    def setUp(self):
        r = self.repo = TempRepo()
        r.write("src/app/a.ts", "export const a = 1;\n")
        r.write("src/app/a.test.ts", "// test\n")
        r.write(LINKED, leaf("Ops", "OPS"))
        r.write(OTHER, leaf("Harness", "HARNESS"))
        r.write(S + "INDEX.md", index_md(
            citable=[("ops", "OPS", LINKED, "Ops", "client"),
                     ("harness", "HARNESS", OTHER, "Gates", "client"),
                     ("ops", "NEW", S + "ops/new/spec.md", "New", "client")]))
        r.write(".agent/harness.yaml", f"gates:\n  - id: {task.TEST_GATE_ID}\n")
        self.base = r.commit("base")
        self.patches = [patch_task(r), patch_context_gate(r)]
        for p in self.patches:
            p.start()
        self.task = {"id": "T-001", "title": "t", "status": "active", "type": "feature",
                     "baseSha": self.base}
        self.idx = {"schema": 2, "nextId": 2, "doneLedger": [], "tasks": [self.task]}
        self.cfg = {"requireEvidenceForDone": True, "requiresHumanApproval": []}
        self.context(LINKED)

    def tearDown(self):
        for p in self.patches:
            p.stop()
        self.repo.cleanup()

    # -- helpers ---------------------------------------------------------------
    def context(self, spec, wtype="feature"):
        st = {"task": "T-001", "type": wtype, "gates": GATES,
              "passed": {g: {"at": "now", "evidence": spec if g == "SPEC" else "x"} for g in GATES}}
        context_gate.save_state("T-001", st)

    def gates(self, tests_verdict="pass", verdict="pass"):
        d = os.path.join(self.repo.agent, "evidence", "T-001")
        os.makedirs(d, exist_ok=True)
        with open(os.path.join(d, "gate-summary.json"), "w", encoding="utf-8") as f:
            json.dump({"commit": self.repo.git("rev-parse", "HEAD"), "verdict": verdict,
                       "gates": [{"id": task.TEST_GATE_ID, "verdict": tests_verdict, "measured": "tests=3"}]}, f)

    def args(self, override=None, approved_by=None):
        return argparse.Namespace(override=override, approved_by=approved_by, id=None)

    def done(self, **kw):
        self.gates()
        return run(task._finish, self.idx, self.cfg, self.task, self.args(**kw), "active")

    def src_change(self, test=True, spec=True):
        self.repo.append("src/app/a.ts", "export const b = 2;\n")
        if test:
            self.repo.append("src/app/a.test.ts", "// more\n")
        if spec:
            self.repo.append(LINKED, "| 2026-01-01 | T-001 | - | feature | b | R1 |\n")

    def journal(self):
        with open(os.path.join(self.repo.agent, "tasks", "journal.jsonl"), encoding="utf-8") as f:
            return [json.loads(x) for x in f if x.strip()]

    def assertRefused(self, result, message):
        code, out = result
        self.assertEqual(code, 2, out)
        self.assertIn(message, out)

    # -- R9.2 ------------------------------------------------------------------
    NO_TEST = ("REFUSED: T-001 cannot be done - no test was added or changed for this feature "
               "(1 product file(s) under src/ changed).")

    def test_r9_2_src_change_without_test_refused(self):
        self.src_change(test=False)
        self.assertRefused(self.done(), self.NO_TEST)

    def test_r9_2_override_does_not_skip(self):
        self.src_change(test=False)
        self.assertRefused(self.done(override="because"), self.NO_TEST)

    def test_r9_2_approved_by_passes_and_is_journalled(self):
        self.src_change(test=False)
        code, out = self.done(approved_by="Jane Doe")
        self.assertEqual(code, 0, out)
        self.assertIn("WARNING: no test change for T-001 - human exception approved by Jane Doe", out)
        done = [e for e in self.journal() if e["event"] == "done"][-1]
        self.assertEqual(done["approvedBy"], "Jane Doe")
        self.assertIn("R9.2", done["reason"])

    def test_r9_2_server_test_counts(self):
        self.repo.append("src/app/a.ts", "export const b = 2;\n")
        self.repo.write("tests/BoldIdp.UnitTests/ATests.cs", "// test\n")
        self.repo.append(LINKED, "| 2026-01-01 | T-001 | - | feature | b | R1 |\n")
        code, out = self.done()
        self.assertEqual(code, 0, out)

    def test_r9_2_bugfix_without_test_refused(self):
        self.task["type"] = "bugfix"
        self.context(LINKED, "bugfix")
        self.src_change(test=False)
        self.assertRefused(self.done(), "no test was added or changed for this bugfix")

    def test_with_test_and_spec_update_is_done(self):
        self.src_change()
        code, out = self.done()
        self.assertEqual(code, 0, out)
        self.assertIn("DONE: T-001", out)

    # -- R9.6 ------------------------------------------------------------------
    def test_r9_6_failing_tests_not_skipped_by_override(self):
        self.src_change()
        self.gates(tests_verdict="fail", verdict="fail")
        code, out = run(task._finish, self.idx, self.cfg, self.task, self.args(override="x"), "active")
        self.assertEqual(code, 2, out)
        self.assertIn("the unit tests have not passed", out)

    # -- R10.1 -----------------------------------------------------------------
    def test_r10_1_linked_spec_not_updated(self):
        self.src_change(spec=False)
        self.assertRefused(self.done(), f"{LINKED} was not updated")

    def test_r10_1_no_log_row(self):
        self.src_change(spec=False)
        self.repo.append(LINKED, "\nmore text\n")
        self.assertRefused(self.done(), f"{LINKED} Implementation Log has no entry for T-001")

    def test_r10_1_lost_leaf_v3(self):
        self.src_change()
        text = open(self.repo.path(LINKED), encoding="utf-8").read().replace("Spec format: leaf-v3", "")
        self.repo.write(LINKED, text)
        self.assertRefused(self.done(), "lost its 'Spec format: leaf-v3' line")

    def test_r10_1_override_does_not_skip(self):
        self.src_change(spec=False)
        self.assertRefused(self.done(override="x"), f"{LINKED} was not updated")

    # -- R10.2 -----------------------------------------------------------------
    def test_r10_2_other_spec_changed(self):
        self.src_change()
        self.repo.append(OTHER, "\nedit\n")
        self.assertRefused(self.done(override="x"),
                           f"REFUSED: T-001 cannot be done - spec changes outside the linked spec {LINKED}: {OTHER}")

    def test_r10_2_other_spec_deleted(self):
        self.src_change()
        self.repo.remove(OTHER)
        self.assertRefused(self.done(), f"spec changes outside the linked spec {LINKED}: {OTHER}")

    def test_r10_2_index_does_not_count(self):
        self.src_change()
        self.repo.append(S + "INDEX.md", "\n")
        code, out = self.done()
        self.assertEqual(code, 0, out)

    def test_r10_2_approved_by_passes(self):
        self.src_change()
        self.repo.append(OTHER, "\nedit\n")
        code, out = self.done(approved_by="Jane Doe")
        self.assertEqual(code, 0, out)
        done = [e for e in self.journal() if e["event"] == "done"][-1]
        self.assertIn("R10.2", done["reason"])

    # -- R10.3 -----------------------------------------------------------------
    def test_r10_3_new_unlinked_spec(self):
        self.src_change()
        self.repo.write(S + "ops/new/spec.md", leaf("New", "NEW"))
        self.assertRefused(self.done(), f"REFUSED: T-001 cannot be done - new spec {S}ops/new/spec.md is not "
                                        'the linked spec or has no "Citable specs" row in openspec/specs/INDEX.md')

    def test_r10_3_new_linked_spec_not_indexed(self):
        new = S + "ops/brand-new/spec.md"
        self.context(new)
        self.repo.append("src/app/a.ts", "export const b = 2;\n")
        self.repo.append("src/app/a.test.ts", "// more\n")
        self.repo.write(new, leaf("Brand new", "BN") + "| 2026-01-01 | T-001 | - | feature | b | R1 |\n")
        self.assertRefused(self.done(), f"new spec {new} is not the linked spec or has no \"Citable specs\" row")

    def test_r10_3_new_linked_spec_indexed(self):
        new = S + "ops/new/spec.md"
        self.context(new)
        self.repo.append("src/app/a.ts", "export const b = 2;\n")
        self.repo.append("src/app/a.test.ts", "// more\n")
        self.repo.write(new, leaf("New", "NEW") + "| 2026-01-01 | T-001 | - | feature | b | R1 |\n")
        code, out = self.done()
        self.assertEqual(code, 0, out)

    # -- R10.5 -----------------------------------------------------------------
    def test_r10_5_test_only_change(self):
        self.repo.append("src/app/a.test.ts", "// more\n")
        self.repo.append(OTHER, "\nedit\n")
        code, out = self.done()
        self.assertEqual(code, 0, out)

    def test_r10_5_outside_src_change(self):
        self.repo.write(".agent/policies/x.md", "# x\n")
        self.repo.append(OTHER, "\nedit\n")
        code, out = self.done()
        self.assertEqual(code, 0, out)


if __name__ == "__main__":
    unittest.main()
