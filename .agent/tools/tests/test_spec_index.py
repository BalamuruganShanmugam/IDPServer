"""R5.1, R6.2: openspec/specs/INDEX.md parser (context_gate.load_spec_index)."""
import unittest

from harness_testlib import TempRepo, index_md

import context_gate

INDEX = "openspec/specs/INDEX.md"


class SpecIndexTest(unittest.TestCase):
    def setUp(self):
        self.repo = TempRepo()

    def tearDown(self):
        self.repo.cleanup()

    def load(self):
        return context_gate.load_spec_index(self.repo.root)

    def test_parses_the_three_tables(self):
        self.repo.write(INDEX, index_md(
            citable=[("harness", "HARNESS", "openspec/specs/harness/spec.md", "Gates", "server")],
            not_citable=[("openspec/specs/legacy/spec.md", "not leaf-v3 (TASK-0002)", "none until TASK-0002")],
            not_specs=[("openspec/specs/prompt/", "AI prompts")]))
        idx = self.load()
        self.assertEqual(idx["citable"], [{"domain": "harness", "id": "HARNESS",
                                           "path": "openspec/specs/harness/spec.md",
                                           "scope": "Gates", "repository": "server"}])
        self.assertEqual(idx["not_citable"], [{"path": "openspec/specs/legacy/spec.md",
                                               "reason": "not leaf-v3 (TASK-0002)",
                                               "use_instead": "none until TASK-0002"}])
        self.assertEqual(idx["not_specs"], [{"path": "openspec/specs/prompt/", "what": "AI prompts"}])

    def test_path_is_the_backticked_value(self):
        self.repo.write(INDEX, index_md(
            citable=[("ops", "S-1", "./openspec/specs/ops/spec.md", "x (see `docs/a.md`)", "client")]))
        self.assertEqual(self.load()["citable"][0]["path"], "openspec/specs/ops/spec.md")

    def test_not_specs_folder_row_covers_the_whole_folder(self):
        rows = [{"path": "openspec/specs/prompt/", "what": ""},
                {"path": "openspec/specs/ops/notes.md", "what": ""}]
        self.assertTrue(context_gate.not_specs_covers(rows, "openspec/specs/prompt/a/spec.md"))
        self.assertTrue(context_gate.not_specs_covers(rows, "openspec/specs/ops/notes.md"))
        self.assertFalse(context_gate.not_specs_covers(rows, "openspec/specs/promptx/spec.md"))
        self.assertFalse(context_gate.not_specs_covers(rows, "openspec/specs/ops/spec.md"))

    def test_missing_file_returns_none(self):
        self.assertIsNone(self.load())

    def test_missing_citable_table_returns_none(self):
        self.repo.write(INDEX, "# Specification Index\n\n## Not citable\n\n| Path | Reason | Use instead |\n|---|---|---|\n")
        self.assertIsNone(self.load())

    def test_wrong_citable_columns_returns_none(self):
        self.repo.write(INDEX, "## Citable specs\n\n| Domain | Spec | Path | Scope |\n|---|---|---|---|\n"
                               "| a | S | `openspec/specs/a/spec.md` | x |\n")
        self.assertIsNone(self.load())

    def test_row_without_backticked_path_returns_none(self):
        self.repo.write(INDEX, index_md(citable=[("a", "S", "openspec/specs/a/spec.md", "x", "client")])
                        .replace("`openspec/specs/a/spec.md`", "openspec/specs/a/spec.md"))
        self.assertIsNone(self.load())

    def test_row_with_wrong_cell_count_returns_none(self):
        self.repo.write(INDEX, index_md(not_specs=[("openspec/specs/p/", "x")])
                        .replace("| `openspec/specs/p/` | x |", "| `openspec/specs/p/` |"))
        self.assertIsNone(self.load())

    def test_empty_tables_are_valid(self):
        self.repo.write(INDEX, index_md())
        self.assertEqual(self.load(), {"citable": [], "not_citable": [], "not_specs": []})


if __name__ == "__main__":
    unittest.main()
