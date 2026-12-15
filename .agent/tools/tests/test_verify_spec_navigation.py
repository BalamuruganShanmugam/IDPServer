"""R5.8, R7.4, R8.1, R8.2: harness.py verify spec-navigation section and lock coverage."""
import json
import os
import unittest

from harness_testlib import TempRepo, index_md, leaf, legacy, patch_context_gate, patch_harness, run

import harness

S = "openspec/specs/"
INDEX = S + "INDEX.md"


class SpecNavigationTest(unittest.TestCase):
    def setUp(self):
        r = self.repo = TempRepo()
        r.write(S + "harness/spec.md", leaf("Harness", "HARNESS"))
        r.write(S + "ops/spec.md", leaf("Ops", "OPS"))
        r.write(S + "legacy/spec.md", legacy())
        r.write(S + "prompt/a/spec.md", legacy())
        r.write(S + "prompt/README.md", "x\n")
        self.citable = [("harness", "HARNESS", S + "harness/spec.md", "Gates", "client"),
                        ("ops", "OPS", S + "ops/spec.md", "Ops", "client")]
        self.not_citable = [(S + "legacy/spec.md", "not leaf-v3 (TASK-0002)", "none until TASK-0002")]
        self.not_specs = [(S + "prompt/", "AI prompts")]
        self.write_index()

    def tearDown(self):
        self.repo.cleanup()

    def write_index(self):
        self.repo.write(INDEX, index_md(self.citable, self.not_citable, self.not_specs))

    def check(self):
        problems = []
        code, out = run(harness.verify_spec_navigation, self.repo.root, problems)
        self.assertEqual(code, 0, out)
        self.assertIn("-- spec navigation --", out)
        return problems, out

    def test_clean_tree(self):
        problems, out = self.check()
        self.assertEqual(problems, [])
        self.assertIn("OK    spec navigation: 2 citable, 1 not citable, 1 not specs", out)

    def test_index_missing(self):
        self.repo.remove(INDEX)
        problems, out = self.check()
        self.assertIn("openspec/specs/INDEX.md missing", problems)
        self.assertIn("FAIL  openspec/specs/INDEX.md missing", out)

    def test_index_path_does_not_exist(self):
        self.not_citable.append((S + "gone/spec.md", "x", "y"))
        self.write_index()
        problems, out = self.check()
        self.assertIn("INDEX path openspec/specs/gone/spec.md does not exist", problems)
        self.assertIn("FAIL  INDEX path openspec/specs/gone/spec.md does not exist", out)

    def test_citable_not_leaf_v3(self):
        self.citable.append(("legacy2", "L2", S + "legacy2/spec.md", "x", "client"))
        self.repo.write(S + "legacy2/spec.md", legacy())
        self.write_index()
        problems, _ = self.check()
        self.assertIn("citable spec openspec/specs/legacy2/spec.md is not leaf-v3", problems)

    def test_unlisted_spec(self):
        self.repo.write(S + "ops/extra/spec.md", leaf())
        problems, _ = self.check()
        self.assertIn("openspec/specs/ops/extra/spec.md is not listed in openspec/specs/INDEX.md", problems)

    def test_duplicate_spec_id(self):
        self.repo.write(S + "ops2/spec.md", leaf("Ops 2", "OPS"))
        self.citable.append(("ops", "OPS", S + "ops2/spec.md", "copy", "client"))
        self.write_index()
        problems, _ = self.check()
        self.assertIn("duplicate spec id OPS in openspec/specs/INDEX.md", problems)

    def test_task_spec_copy(self):
        self.repo.write(S + "ops/FEAT-0001/spec.md", legacy("copy"))
        self.repo.write(S + "ops/FEAT-0001/tasks.md", "tasks\n")
        problems, _ = self.check()
        self.assertIn("task-spec copy openspec/specs/ops/FEAT-0001/spec.md under openspec/specs/", problems)

    def test_task_spec_copy_even_when_listed(self):
        self.repo.write(S + "ops/TASK-7/spec.md", legacy("copy"))
        self.not_specs.append((S + "ops/TASK-7/", "copy"))
        self.write_index()
        problems, _ = self.check()
        self.assertIn("task-spec copy openspec/specs/ops/TASK-7/spec.md under openspec/specs/", problems)


class LockCoverageTest(unittest.TestCase):
    def setUp(self):
        r = self.repo = TempRepo()
        r.write(".agent/workflows/task-loop.md", "# loop\n")
        r.write(".agent/policies/p.md", "---\nid: p\nkind: policy\nversion: 1\n---\n# p\n")
        r.write(".agent/skills/INDEX.md", "# skills\n")
        r.write(".agent/skills/bug-isolation/SKILL.md", "---\nname: bug-isolation\ndescription: x\n---\n# skill\n")
        r.write(".agent/pr-templates/feature.md", "# PR\n")
        r.write(".agent/tools/x.py", "print(1)\n")
        r.write(".agent/tools/tests/test_y.py", "pass\n")
        r.write(".agent/tools/__pycache__/x.cpython-310.pyc", "bin\n")
        self.patches = [patch_harness(r), patch_context_gate(r)]
        for p in self.patches:
            p.start()

    def tearDown(self):
        for p in self.patches:
            p.stop()
        self.repo.cleanup()

    def test_cp_files_covers_tools_skills_and_pr_templates(self):
        files = [f.replace(os.sep, "/") for f in harness.cp_files()]
        for rel in ("tools/x.py", "skills/bug-isolation/SKILL.md", "pr-templates/feature.md",
                    "skills/INDEX.md", "workflows/task-loop.md"):
            self.assertIn(rel, files)
        self.assertNotIn("tools/tests/test_y.py", files)
        self.assertFalse(any("__pycache__" in f for f in files))

    def test_lock_counts_tools_and_pr_templates(self):
        run(harness.cmd_cp_lock, {}, None)
        lock = json.load(open(os.path.join(self.repo.agent, "HARNESS-LOCK.json"), encoding="utf-8"))
        self.assertEqual(lock["counts"]["tools"], 1)
        self.assertEqual(lock["counts"]["pr-templates"], 1)
        self.assertEqual(lock["counts"]["skills"], 2)

    def test_edit_after_lock_is_detected(self):
        run(harness.cmd_cp_lock, {}, None)
        self.repo.append(".agent/tools/x.py", "print(2)\n")
        self.repo.append(".agent/skills/bug-isolation/SKILL.md", "relaxed\n")
        code, out = run(harness.cmd_verify, {}, None)
        self.assertNotEqual(code, 0)
        self.assertIn("FAIL  tools/x.py modified since lock".replace("/", os.sep), out)
        self.assertIn("FAIL  skills/bug-isolation/SKILL.md modified since lock".replace("/", os.sep), out)
        self.assertNotIn("SKILL.md frontmatter missing id or kind", out)
        self.assertNotIn("x.py has no frontmatter", out)


if __name__ == "__main__":
    unittest.main()
