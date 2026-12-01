#!/usr/bin/env python3
"""Context-cost toolkit (token-saving). Same file lives in both Bold IDP repos.

  ctx.py report                  startup / on-demand context size (bytes, ~tokens)
  ctx.py index                   rebuild .agent/skills/INDEX.md and docs/INDEX.md
  ctx.py test [--cmd ...]        run tests quietly, print <=25 line summary (server: dotnet/TRX)
  ctx.py focus <scope>           list files in a focus scope (.agent/focus.yaml)
  ctx.py budget start|note|check --task T-xxx   per-task budget ledger
"""
import argparse, glob, json, os, re, subprocess, sys, time
import xml.etree.ElementTree as ET

ROOT = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", ".."))
TOK = 4  # ~bytes per token


def size(p):
    return os.path.getsize(p) if os.path.isfile(p) else 0


def tree_size(d):
    return sum(size(os.path.join(r, f)) for r, _, fs in os.walk(d) for f in fs)


def frontmatter(path):
    txt = open(path, encoding="utf-8", errors="ignore").read(6000)
    m = re.match(r"---\s*\n(.*?)\n---", txt, re.S)
    out = {}
    if m:
        for line in m.group(1).splitlines():
            k, _, v = line.partition(":")
            if k.strip() in ("name", "description", "category") and v.strip():
                out[k.strip()] = v.strip().strip('"')
    return out


def skill_dirs():
    """Skills in the discoverable dir (auto-injected) and in the on-demand library."""
    return (sorted(glob.glob(f"{ROOT}/.agents/skills/*/SKILL.md")),
            sorted(glob.glob(f"{ROOT}/.agent/skill-library/*/SKILL.md")))


def cmd_report(a):
    auto_skills, lib = skill_dirs()
    desc = sum(len(frontmatter(p).get("description", "")) + len(frontmatter(p).get("name", "")) + 60 for p in auto_skills)
    rows = [
        ("Skill descriptions injected in system prompt", desc, "ALWAYS"),
        ("Root AGENTS.md (+CLAUDE.md)", size(f"{ROOT}/AGENTS.md") + size(f"{ROOT}/CLAUDE.md"), "ALWAYS"),
        (".agent/ONBOARDING.md or AGENTS.md (read first)",
         size(f"{ROOT}/.agent/ONBOARDING.md") or size(f"{ROOT}/.agent/AGENTS.md"), "task start"),
        (".agent/task-loop.md", size(f"{ROOT}/.agent/task-loop.md"), "task start"),
        (".agent/PROJECT-STATE.md", size(f"{ROOT}/.agent/PROJECT-STATE.md"), "task start"),
    ]
    always = sum(r[1] for r in rows if r[2] == "ALWAYS")
    start = sum(r[1] for r in rows)
    print(f"{'item':58}{'bytes':>9}{'~tokens':>9}  when")
    for n, b, w in rows:
        print(f"{n:58}{b:>9}{b // TOK:>9}  {w}")
    print(f"{'AUTO-LOADED (every request)':58}{always:>9}{always // TOK:>9}")
    print(f"{'TASK-START TOTAL':58}{start:>9}{start // TOK:>9}")
    print("\non-demand (not loaded unless a task needs it):")
    for n, p in [("skill library (full SKILL.md bodies+refs)", ".agent/skill-library"),
                 ("docs/", "docs"), ("openspec/", "openspec"), (".agent/reference/", ".agent/reference"),
                 (".agent/runtime/", ".agent/runtime"), (".agent/evidence/", ".agent/evidence")]:
        s = tree_size(f"{ROOT}/{p}")
        if s:
            print(f"  {n:56}{s:>9}{s // TOK:>9}")
    print(f"\nskills auto-discoverable: {len(auto_skills)}   in on-demand library: {len(lib)}")


def cmd_index(a):
    _, lib = skill_dirs()
    lines = ["# Skill index (load a skill ONLY when the task needs it)", "",
             "Open the full file with read_file only for the skill you will use. Do not open others.", "",
             "| Skill | Purpose | Tags | Location |", "|---|---|---|---|"]
    for p in lib:
        fm = frontmatter(p)
        name = fm.get("name", os.path.basename(os.path.dirname(p)))
        purpose = re.split(r"(?<=[.])\s", fm.get("description", ""))[0][:140]
        tags = ",".join(sorted(set(re.findall(r"react|dotnet|flutter|javascript|java|pdf|excel|word|powerpoint|chart|grid|gauge|editor|scheduler|diagram|map|form|ai|markdown", name.lower()))))
        loc = os.path.relpath(p, ROOT).replace(os.sep, "/")
        lines.append(f"| {name} | {purpose} | {tags} | `{loc}` |")
    os.makedirs(f"{ROOT}/.agent/skills", exist_ok=True)
    open(f"{ROOT}/.agent/skills/INDEX.md", "w").write("\n".join(lines) + "\n")
    print(f"skills index: {len(lib)} entries, {size(ROOT + '/.agent/skills/INDEX.md')} bytes")
    # docs index
    out = ["# Documentation index (open a doc only when the task references it)", "",
           "| Path | KB | Title |", "|---|---:|---|"]
    for top in ("docs", "openspec"):
        for r, ds, fs in os.walk(f"{ROOT}/{top}"):
            ds.sort()
            for f in sorted(fs):
                if not f.lower().endswith(".md"):
                    continue
                p = os.path.join(r, f)
                title = next((l.lstrip("# ").strip() for l in open(p, encoding="utf-8", errors="ignore") if l.startswith("#")), f)
                out.append(f"| `{os.path.relpath(p, ROOT).replace(os.sep, '/')}` | {size(p) // 1024} | {title[:90]} |")
    open(f"{ROOT}/docs/INDEX.md", "w").write("\n".join(out) + "\n")
    print(f"docs index: {len(out) - 4} entries, {size(ROOT + '/docs/INDEX.md')} bytes")


def cmd_test(a):
    """Run tests, keep full output on disk, print only a summary (+ failures)."""
    ev = f"{ROOT}/.agent/evidence/tests"
    os.makedirs(ev, exist_ok=True)
    trx_dir = a.trx_dir or f"{ev}/trx"
    cmd = a.cmd or f'dotnet test "{ROOT}/BoldIdp.Server.sln" --nologo -v q --results-directory "{trx_dir}" --logger "trx;LogFileName=result.trx"'
    t = time.time()
    p = subprocess.run(cmd, shell=True, capture_output=True, text=True, cwd=ROOT)
    open(f"{ev}/full.log", "w").write(p.stdout + "\n" + p.stderr)  # never printed on success
    total = passed = failed = skipped = 0
    fails = []
    for f in glob.glob(f"{trx_dir}/**/*.trx", recursive=True):
        ns = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}
        root = ET.parse(f).getroot()
        for r in root.iterfind(".//t:UnitTestResult", ns):
            total += 1
            o = r.get("outcome")
            if o == "Passed": passed += 1
            elif o == "Failed":
                failed += 1
                msg = (r.findtext(".//t:Message", default="", namespaces=ns) or "").strip().splitlines()
                fails.append((r.get("testName"), (msg[0] if msg else "")[:160]))
            else: skipped += 1
    status = "PASS" if p.returncode == 0 and failed == 0 and total > 0 else ("NOT RUN" if total == 0 else "FAIL")
    summary = {"status": status, "total": total, "passed": passed, "failed": failed, "skipped": skipped,
               "exit": p.returncode, "seconds": round(time.time() - t, 1), "failed_tests": [n for n, _ in fails]}
    json.dump(summary, open(f"{ev}/summary.json", "w"), indent=1)
    print(f"TESTS {status}: {passed}/{total} passed, {failed} failed, {skipped} skipped, exit={p.returncode}, {summary['seconds']}s")
    for n, m in fails[:20]:
        print(f"  FAIL {n}: {m}")
    if len(fails) > 20:
        print(f"  ... {len(fails) - 20} more in .agent/evidence/tests/summary.json")
    if status != "PASS":
        print("  details: .agent/evidence/tests/full.log (read only the failing test's section)")
    return 0 if status == "PASS" else 1


def cmd_focus(a):
    cfg = open(f"{ROOT}/.agent/focus.yaml").read()
    scopes, cur = {}, None
    for l in cfg.splitlines():
        if re.match(r"^  [\w-]+:\s*$", l): cur = l.strip()[:-1]; scopes[cur] = []
        elif cur and l.strip().startswith("- "): scopes[cur].append(l.strip()[2:].strip().strip('"'))
    if a.scope not in scopes:
        print("scopes:", ", ".join(scopes)); return 2
    for pat in scopes[a.scope]:
        for f in sorted(glob.glob(f"{ROOT}/{pat}", recursive=True)):
            if os.path.isfile(f): print(os.path.relpath(f, ROOT))


def cmd_budget(a):
    cfg = {"max_retries": 3, "max_context_mb": 3, "warn_pct": 70}
    for l in open(f"{ROOT}/.agent/budget.yaml"):
        m = re.match(r"^(\w+):\s*(\d+)", l)
        if m: cfg[m.group(1)] = int(m.group(2))
    led = f"{ROOT}/.agent/evidence/{a.task}/budget.json"
    os.makedirs(os.path.dirname(led), exist_ok=True)
    d = json.load(open(led)) if os.path.exists(led) else {"retries": 0, "context_bytes": 0, "notes": []}
    if a.action == "note":
        d["retries"] += a.retry
        d["context_bytes"] += a.bytes
        d["notes"].append(a.msg or "")
        json.dump(d, open(led, "w"), indent=1)
    cap = cfg["max_context_mb"] * 1024 * 1024
    pct = 100 * d["context_bytes"] // cap
    print(f"budget {a.task}: retries {d['retries']}/{cfg['max_retries']}, context {d['context_bytes']}B ({pct}% of {cfg['max_context_mb']}MB)")
    if d["retries"] >= cfg["max_retries"] or pct >= 100:
        print("STOP: budget exhausted. Summarise state, ask the user how to proceed (do not retry)."); return 3
    if pct >= cfg["warn_pct"]:
        print("WARN: over warn threshold. Stop broad reads; narrow to focus scope."); return 0
    return 0


def main():
    ap = argparse.ArgumentParser(); sp = ap.add_subparsers(dest="c", required=True)
    sp.add_parser("report"); sp.add_parser("index")
    t = sp.add_parser("test"); t.add_argument("--cmd"); t.add_argument("--trx-dir")
    f = sp.add_parser("focus"); f.add_argument("scope")
    b = sp.add_parser("budget"); b.add_argument("action", choices=["start", "note", "check"]); b.add_argument("--task", required=True)
    b.add_argument("--retry", type=int, default=0); b.add_argument("--bytes", type=int, default=0); b.add_argument("--msg")
    a = ap.parse_args()
    sys.exit(globals()["cmd_" + a.c](a) or 0)


if __name__ == "__main__":
    main()
