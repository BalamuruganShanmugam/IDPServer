"""R3.2, R6.1-R6.9, R9.3, R9.4: Context Gate start lines, SPEC, ISOLATION and SCOPE rules."""
import argparse
import os
import unittest

from harness_testlib import TempRepo, index_md, leaf, legacy, patch_context_gate, run

import context_gate

S = "openspec/specs/"
INDEX = S + "INDEX.md"
DONE = "the actual content of this step, long enough for the minimum length check"


class ContextGateTest(unittest.TestCase):
    def setUp(self):
        r = self.repo = TempRepo()
        r.write(".agent/workflows/feature-workflow.md",
                "---\nid: feature\nkind: workflow\nbinding: [p-exists, p-missing]\n---\n# Feature\n")
        r.write(".agent/workflows/bugfix-workflow.md", "---\nid: bugfix\nkind: workflow\n---\n# Bugfix\n")
        r.write(".agent/workflows/refactor.md", "# Refactor\n")
        r.write(".agent/policies/p-exists.md", "# p\n")
        r.write(".agent/policies/context-before-source.md", "# cbs\n")
        r.write(".agent/skills/bug-isolation/SKILL.md", "# Bug isolation\n")
        r.write(S + "harness/spec.md", leaf("Harness", "HARNESS"))
        r.write(S + "ops/spec.md", leaf("Ops", "OPS"))
        r.write(S + "ops/FEAT-0001/spec.md", legacy("task copy"))
        r.write(S + "ops/extra/spec.md", leaf("Extra", "EXTRA"))
        r.write(S + "harness/sub/BUG-12/spec.md", legacy("task copy"))
        r.write(S + "legacy/spec.md", legacy())
        r.write(S + "prompt/x/spec.md", leaf("Prompt", "P"))
        r.write(S + "zzz/spec.md", leaf("Z", "Z"))
        r.write(S + "nolf/spec.md", legacy("not leaf"))
        r.write(S + "README.md", "readme\n")
        r.write(INDEX, index_md(
            citable=[("harness", "HARNESS", S + "harness/spec.md", "Gates", "client"),
                     ("ops", "OPS", S + "ops/spec.md", "Ops", "client"),
                     ("nolf", "NOLF", S + "nolf/spec.md", "x", "client"),
                     ("newleaf", "NEW", S + "newleaf/spec.md", "x", "client")],
            not_citable=[(S + "legacy/spec.md", "not leaf-v3 (TASK-0002)", "none until TASK-0002")],
            not_specs=[(S + "prompt/", "AI prompts")]))
        r.commit()
        r.write(S + "newleaf/spec.md", leaf("New", "NEW"))  # untracked: a new leaf
        self.patch = patch_context_gate(r)
        self.patch.start()

    def tearDown(self):
        self.patch.stop()
        self.repo.cleanup()

    # -- helpers ---------------------------------------------------------------
    def start(self, wtype="feature", task="T-1"):
        return run(context_gate.cmd_start, argparse.Namespace(type=wtype, task=task))

    def pass_(self, gate, evidence, user_confirmed=None, task="T-1"):
        return run(context_gate.cmd_pass, argparse.Namespace(
            gate=gate, evidence=evidence, user_confirmed=user_confirmed, task=task))

    def to_spec(self, wtype="feature"):
        self.start(wtype)
        for gate, ev in (("ORIENT", "x"), ("ROUTE", f"ROUTED: {wtype} -> harness"),
                         ("REQUIREMENT", DONE)):
            code, out = self.pass_(gate, ev)
            self.assertEqual(code, 0, out)

    def spec(self, path, user_confirmed=None):
        self.to_spec()
        return self.pass_("SPEC", path, user_confirmed)

    def assertRefused(self, result, message):
        code, out = result
        self.assertEqual(code, 2, out)
        self.assertIn(message, out)

    # -- R3.2 ------------------------------------------------------------------
    def test_start_lists_index_line_and_binding_policies(self):
        code, out = self.start()
        self.assertEqual(code, 0, out)
        self.assertIn("  openspec/specs/INDEX.md  (choose the one leaf spec for this task here)", out)
        self.assertIn("  .agent/policies/context-before-source.md\n", out)
        self.assertIn("  .agent/policies/p-exists.md\n", out)
        self.assertIn("  .agent/policies/p-missing.md  (MISSING)", out)

    def test_bugfix_start_prints_bug_isolation_in_full(self):
        code, out = self.start("bugfix")
        self.assertIn("REQUIRED REFERENCE (full): skills/bug-isolation/SKILL.md", out)
        self.assertIn("ORIENT", out)
        st = context_gate.load_state("T-1")
        self.assertEqual(st["gates"], ["ORIENT", "ROUTE", "REQUIREMENT", "SPEC", "ISOLATION", "LOCKED"])

    # -- R6 ----------------------------------------------------------------------
    def test_r6_1_path_must_be_an_existing_spec_md(self):
        msg = "REFUSED: --evidence must be an existing openspec/specs/**/spec.md path"
        self.assertRefused(self.spec(S + "README.md"), msg)

    def test_r6_1_missing_file(self):
        self.assertRefused(self.spec(S + "gone/spec.md"),
                           "REFUSED: --evidence must be an existing openspec/specs/**/spec.md path")

    def test_r6_1_outside_openspec_specs(self):
        self.repo.write("docs/spec.md", leaf())
        self.assertRefused(self.spec("docs/spec.md"),
                           "REFUSED: --evidence must be an existing openspec/specs/**/spec.md path")

    def test_r6_2_index_missing(self):
        self.repo.remove(INDEX)
        self.assertRefused(self.spec(S + "harness/spec.md"),
                           'REFUSED: openspec/specs/INDEX.md is missing or has no "## Citable specs" table')

    def test_r6_2_index_without_citable_table(self):
        self.repo.write(INDEX, "# Index\n\n## Not specs\n")
        self.assertRefused(self.spec(S + "harness/spec.md"),
                           'REFUSED: openspec/specs/INDEX.md is missing or has no "## Citable specs" table')

    def test_r6_3_task_copy_names_the_parent_leaf(self):
        self.assertRefused(self.spec(S + "ops/FEAT-0001/spec.md"),
                           "REFUSED: openspec/specs/ops/FEAT-0001/spec.md is a task-spec copy (FEAT-0001). "
                           "Use the parent leaf: openspec/specs/ops/spec.md")

    def test_r6_3_task_copy_without_citable_parent_lists_the_domain(self):
        self.assertRefused(self.spec(S + "harness/sub/BUG-12/spec.md"),
                           "REFUSED: openspec/specs/harness/sub/BUG-12/spec.md is a task-spec copy (BUG-12). "
                           "Use the parent leaf: openspec/specs/harness/spec.md")

    def test_r6_4_not_specs(self):
        self.assertRefused(self.spec(S + "prompt/x/spec.md"),
                           'REFUSED: openspec/specs/prompt/x/spec.md is supporting material '
                           '("Not specs" in openspec/specs/INDEX.md), not a spec')

    def test_r6_5_not_citable(self):
        self.assertRefused(self.spec(S + "legacy/spec.md"),
                           "REFUSED: openspec/specs/legacy/spec.md is not citable (not leaf-v3 (TASK-0002)). "
                           "Use instead: none until TASK-0002")

    def test_r6_6_unlisted_lists_the_domain(self):
        self.assertRefused(self.spec(S + "ops/extra/spec.md"),
                           "REFUSED: openspec/specs/ops/extra/spec.md is not a citable spec in "
                           "openspec/specs/INDEX.md. Citable specs in ops: openspec/specs/ops/spec.md")

    def test_r6_6_unlisted_domain_without_citable_specs(self):
        self.assertRefused(self.spec(S + "zzz/spec.md"),
                           "REFUSED: openspec/specs/zzz/spec.md is not a citable spec in "
                           "openspec/specs/INDEX.md. Citable specs in zzz: none")

    def test_r6_7_citable_but_not_leaf_v3(self):
        self.assertRefused(self.spec(S + "nolf/spec.md"),
                           "REFUSED: openspec/specs/nolf/spec.md is not leaf-v3. Add the header block from "
                           ".agent/templates/spec.md, or choose another spec from openspec/specs/INDEX.md")

    def test_r6_8_new_spec_needs_user_confirmation(self):
        self.assertRefused(self.spec(S + "newleaf/spec.md"),
                           'REFUSED: openspec/specs/newleaf/spec.md is a new spec. Ask the user to confirm the '
                           'new leaf and its INDEX row, then pass --user-confirmed "<reply>"')

    def test_r6_8_new_spec_with_user_confirmation(self):
        code, out = self.spec(S + "newleaf/spec.md", user_confirmed="yes, create it")
        self.assertEqual(code, 0, out)
        self.assertIn("GATE SPEC: ok", out)

    def test_r6_9_stores_the_normalised_path(self):
        code, out = self.spec(os.path.join(self.repo.root, "openspec", "specs", "harness", "spec.md"))
        self.assertEqual(code, 0, out)
        self.assertIn("GATE SPEC: ok", out)
        st = context_gate.load_state("T-1")
        self.assertEqual(st["passed"]["SPEC"]["evidence"], "openspec/specs/harness/spec.md")

    def test_r6_9_relative_dot_path(self):
        code, out = self.spec("./openspec/specs/ops/spec.md")
        self.assertEqual(code, 0, out)
        self.assertEqual(context_gate.load_state("T-1")["passed"]["SPEC"]["evidence"],
                         "openspec/specs/ops/spec.md")

    # -- R9.3 ISOLATION ------------------------------------------------------------
    def to_isolation(self):
        self.start("bugfix")
        for gate, ev in (("ORIENT", "x"), ("ROUTE", "ROUTED: bugfix -> harness"),
                         ("REQUIREMENT", DONE), ("SPEC", S + "harness/spec.md")):
            code, out = self.pass_(gate, ev)
            self.assertEqual(code, 0, out)

    def test_r9_3_isolation_needs_regression_line(self):
        self.to_isolation()
        self.assertRefused(self.pass_("ISOLATION", DONE, "the user's reply"),
                           'REFUSED: ISOLATION evidence needs "REGRESSION: <test path>::<test name>"')

    def test_r9_3_isolation_regression_must_be_a_test_path(self):
        self.to_isolation()
        self.assertRefused(self.pass_("ISOLATION", DONE + "\nREGRESSION: src/app/a.ts::works", "reply"),
                           'REFUSED: ISOLATION evidence needs "REGRESSION: <test path>::<test name>"')

    def test_r9_3_isolation_with_regression_line(self):
        self.to_isolation()
        code, out = self.pass_("ISOLATION", DONE + "\nREGRESSION: tests/A.UnitTests/FooTests.cs::Foo_rejects_x",
                               "the user's reply")
        self.assertEqual(code, 0, out)

    def test_r9_3_isolation_client_test_path(self):
        self.to_isolation()
        code, out = self.pass_("ISOLATION", DONE + " REGRESSION: src/app/a.test.tsx::renders", "reply")
        self.assertEqual(code, 0, out)

    # -- R9.4 SCOPE ----------------------------------------------------------------
    def to_scope(self, wtype):
        self.start(wtype)
        for gate, ev in (("ORIENT", "x"), ("ROUTE", f"ROUTED: {wtype} -> harness"),
                         ("REQUIREMENT", DONE), ("SPEC", S + "harness/spec.md")):
            code, out = self.pass_(gate, ev)
            self.assertEqual(code, 0, out)

    SCOPE_MSG = 'REFUSED: SCOPE evidence needs "TESTS: <test path>[, ...]"'

    def test_r9_4_scope_needs_tests_line(self):
        self.to_scope("feature")
        self.assertRefused(self.pass_("SCOPE", DONE, "ok"), self.SCOPE_MSG)

    def test_r9_4_scope_existing_refused_for_feature(self):
        self.to_scope("feature")
        self.assertRefused(self.pass_("SCOPE", DONE + "\nTESTS: existing", "ok"), self.SCOPE_MSG)

    def test_r9_4_scope_existing_allowed_for_refactor(self):
        self.to_scope("refactor")
        code, out = self.pass_("SCOPE", DONE + "\nTESTS: existing", "ok")
        self.assertEqual(code, 0, out)

    def test_r9_4_scope_non_test_path_refused(self):
        self.to_scope("feature")
        self.assertRefused(self.pass_("SCOPE", DONE + "\nTESTS: src/app/a.ts", "ok"), self.SCOPE_MSG)

    def test_r9_4_scope_with_test_paths(self):
        self.to_scope("feature")
        code, out = self.pass_("SCOPE", DONE + "\nTESTS: src/app/a.test.ts, tests/X.Tests/YTests.cs", "ok")
        self.assertEqual(code, 0, out)

    def test_scope_still_needs_user_reply(self):
        self.to_scope("feature")
        code, out = self.pass_("SCOPE", DONE + "\nTESTS: src/app/a.test.ts")
        self.assertEqual(code, 2, out)
        self.assertIn("--user-confirmed", out)


if __name__ == "__main__":
    unittest.main()
