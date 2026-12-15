"""Shared fixtures for the harness tool tests: a throw-away git repository with its own
.agent/ and openspec/, and helpers to run a CLI function and capture its output and exit code."""
import contextlib
import io
import os
import shutil
import subprocess
import sys
import tempfile
from unittest import mock

TOOLS_DIR = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
if TOOLS_DIR not in sys.path:
    sys.path.insert(0, TOOLS_DIR)

LEAF = "# {title}\n\nSpec format: leaf-v3\nSpecification ID: {sid}\n\n## Requirements\n\nR1.\n\n" \
       "# Implementation Log\n\n| Date | Task | Work item | Type | What changed | Sections updated |\n" \
       "|---|---|---|---|---|---|\n"
LEGACY = "# {title}\n\nNo header block.\n"


def leaf(title="Spec", sid="S-1"):
    return LEAF.format(title=title, sid=sid)


def legacy(title="Legacy"):
    return LEGACY.format(title=title)


def index_md(citable=(), not_citable=(), not_specs=(), headings=True):
    """Build an INDEX.md. citable: (domain, id, path, scope, repo); not_citable: (path, reason,
    use_instead); not_specs: (path, what)."""
    out = ["# Specification Index", ""]
    out += ["## Citable specs", "", "| Domain | Spec id | Path | Scope | Repository |",
            "|---|---|---|---|---|"]
    out += [f"| {d} | {i} | `{p}` | {s} | {r} |" for d, i, p, s, r in citable]
    if headings:
        out += ["", "## Not citable", "", "| Path | Reason | Use instead |", "|---|---|---|"]
        out += [f"| `{p}` | {r} | {u} |" for p, r, u in not_citable]
        out += ["", "## Not specs", "", "| Path | What it is |", "|---|---|"]
        out += [f"| `{p}` | {w} |" for p, w in not_specs]
    return "\n".join(out) + "\n"


class TempRepo:
    def __init__(self):
        self.root = tempfile.mkdtemp(prefix="harness-test-")
        self.agent = os.path.join(self.root, ".agent")
        self.git("init", "-q")
        self.git("config", "user.email", "test@example.com")
        self.git("config", "user.name", "harness test")
        self.git("config", "commit.gpgsign", "false")

    def path(self, rel):
        return os.path.join(self.root, rel)

    def write(self, rel, text):
        p = self.path(rel)
        os.makedirs(os.path.dirname(p), exist_ok=True)
        with open(p, "w", encoding="utf-8") as f:
            f.write(text)

    def append(self, rel, text):
        with open(self.path(rel), "a", encoding="utf-8") as f:
            f.write(text)

    def remove(self, rel):
        os.remove(self.path(rel))

    def git(self, *args):
        return subprocess.run(["git", "-C", self.root, *args], capture_output=True,
                              text=True, check=True).stdout.strip()

    def commit(self, msg="commit"):
        self.git("add", "-A")
        self.git("commit", "-q", "--allow-empty", "-m", msg)
        return self.git("rev-parse", "HEAD")

    def cleanup(self):
        shutil.rmtree(self.root, ignore_errors=True)


def patch_context_gate(repo):
    import context_gate
    return mock.patch.multiple(
        context_gate, REPO_ROOT=repo.root, AGENT_DIR=repo.agent,
        STATE_DIR=os.path.join(repo.agent, "evidence", "context"),
        INDEX_FILE=os.path.join(repo.agent, "tasks", "index.json"))


def patch_task(repo):
    import task
    tasks = os.path.join(repo.agent, "tasks")
    return mock.patch.multiple(
        task, REPO_ROOT=repo.root, AGENT_DIR=repo.agent, TASKS_DIR=tasks,
        INDEX_FILE=os.path.join(tasks, "index.json"),
        JOURNAL_FILE=os.path.join(tasks, "journal.jsonl"),
        EVIDENCE_DIR=os.path.join(repo.agent, "evidence"),
        CONFIG_FILE=os.path.join(repo.agent, "harness.yaml"))


def patch_harness(repo):
    import harness
    return mock.patch.multiple(
        harness, REPO_ROOT=repo.root, AGENT_DIR=repo.agent,
        CP_LOCK=os.path.join(repo.agent, "HARNESS-LOCK.json"))


def run(fn, *args):
    """Call fn(*args); return (exit code, stdout+stderr). A normal return is exit code 0."""
    buf = io.StringIO()
    code = 0
    with contextlib.redirect_stdout(buf), contextlib.redirect_stderr(buf):
        try:
            rv = fn(*args)
            if isinstance(rv, int):
                code = rv
        except SystemExit as e:
            code = e.code if isinstance(e.code, int) else (0 if e.code is None else 1)
    return code, buf.getvalue()
