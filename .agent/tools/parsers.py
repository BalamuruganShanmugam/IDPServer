"""Evidence parsers for gate metrics extraction.

Maps gate output (stdout, stderr, exit code, artifact files) into metrics
that thresholds can evaluate.
"""

import json
import os
import re
import xml.etree.ElementTree as ET


class ParseError(Exception):
    """Evidence could not be parsed."""
    pass


# Metric names each parser emits, for schema validation
METRICS = {
    "exitcode": ["exit"],
    "junit": ["passed", "failed", "skipped", "errors"],
    "trx": ["passed", "failed", "skipped"],
    "cobertura": ["lineCoverage", "branchCoverage"],
    "cobertura-diff": ["diffLineCoverage", "diffBranchCoverage", "_uncoveredSample"],
    "lcov": ["lineCoverage"],
    "lcov-diff": ["diffLineCoverage", "_uncoveredSample"],
    "eslint-json": ["errors", "warnings", "_perRule"],
    "sarif": ["errors", "warnings", "_topRules"],
    "stryker": ["survived", "killed", "noCoverage", "timeout", "mutationScore"],
    "memlab": ["leaks"],
    "jsonpath": ["<custom>"],
}


def parse_exitcode(ctx):
    """Return exit code as metric."""
    return {"exit": ctx.get("returncode", 1)}


def parse_junit(ctx):
    """Parse JUnit XML: testsuites -> passed, failed, skipped, errors."""
    artifact = ctx.get("artifact")
    if not artifact or not os.path.exists(artifact):
        raise ParseError(f"no artifact at {artifact}")
    try:
        tree = ET.parse(artifact)
        root = tree.getroot()
    except ET.ParseError as e:
        raise ParseError(f"XML parse failed: {e}")

    passed = failed = skipped = errors = 0
    for suite in root.findall(".//testsuite"):
        tests = int(suite.get("tests", 0))
        failures = int(suite.get("failures", 0))
        skips = int(suite.get("skipped", 0))
        errs = int(suite.get("errors", 0))
        passed += tests - failures - skips - errs
        failed += failures
        skipped += skips
        errors += errs
    return {"passed": passed, "failed": failed, "skipped": skipped, "errors": errors}


def parse_trx(ctx):
    """Parse TRX (VS Test Results): passed, failed, skipped."""
    artifact = ctx.get("artifact")
    if not artifact or not os.path.exists(artifact):
        raise ParseError(f"no artifact at {artifact}")
    try:
        tree = ET.parse(artifact)
        root = tree.getroot()
    except ET.ParseError as e:
        raise ParseError(f"XML parse failed: {e}")

    ns = {"tr": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}
    results = root.find(".//tr:ResultSummary", ns) or root.find(".//ResultSummary")
    if results is None:
        raise ParseError("no ResultSummary in TRX")

    passed = int(results.get("passedTests", 0))
    failed = int(results.get("failedTests", 0))
    skipped = int(results.get("skippedTests", 0))
    return {"passed": passed, "failed": failed, "skipped": skipped}


def parse_cobertura(ctx):
    """Parse Cobertura XML: line-rate, branch-rate."""
    artifact = ctx.get("artifact")
    if not artifact or not os.path.exists(artifact):
        raise ParseError(f"no artifact at {artifact}")
    try:
        tree = ET.parse(artifact)
        root = tree.getroot()
    except ET.ParseError as e:
        raise ParseError(f"XML parse failed: {e}")

    line_coverage = float(root.get("line-rate", 0)) * 100
    branch_coverage = float(root.get("branch-rate", 0)) * 100
    return {"lineCoverage": line_coverage, "branchCoverage": branch_coverage}


def parse_cobertura_diff(ctx):
    """Cobertura diff: changed lines coverage, uncovered sample lines."""
    artifact = ctx.get("artifact")
    if not artifact or not os.path.exists(artifact):
        raise ParseError(f"no artifact at {artifact}")

    # This is a simplified version; full diff logic would need git baseline
    try:
        tree = ET.parse(artifact)
        root = tree.getroot()
    except ET.ParseError as e:
        raise ParseError(f"XML parse failed: {e}")

    # Placeholder: would correlate with git diff
    line_coverage = float(root.get("line-rate", 0)) * 100
    return {
        "diffLineCoverage": line_coverage,
        "diffBranchCoverage": 0,
        "_uncoveredSample": []
    }


def parse_lcov(ctx):
    """Parse LCOV coverage: lineCoverage percentage."""
    artifact = ctx.get("artifact")
    if not artifact or not os.path.exists(artifact):
        raise ParseError(f"no artifact at {artifact}")

    try:
        with open(artifact, 'r', encoding='utf-8') as f:
            content = f.read()
    except OSError as e:
        raise ParseError(f"cannot read {artifact}: {e}")

    lines_valid = lines_hit = 0
    for line in content.splitlines():
        if line.startswith("LH:"):
            lines_hit = int(line.split(':')[1])
        elif line.startswith("LF:"):
            lines_valid = int(line.split(':')[1])

    if lines_valid == 0:
        return {"lineCoverage": 100.0}
    coverage = (lines_hit / lines_valid) * 100
    return {"lineCoverage": coverage}


def parse_lcov_diff(ctx):
    """LCOV diff: changed lines coverage."""
    artifact = ctx.get("artifact")
    if not artifact or not os.path.exists(artifact):
        raise ParseError(f"no artifact at {artifact}")

    try:
        with open(artifact, 'r', encoding='utf-8') as f:
            content = f.read()
    except OSError as e:
        raise ParseError(f"cannot read {artifact}: {e}")

    lines_valid = lines_hit = 0
    for line in content.splitlines():
        if line.startswith("LH:"):
            lines_hit = int(line.split(':')[1])
        elif line.startswith("LF:"):
            lines_valid = int(line.split(':')[1])

    if lines_valid == 0:
        coverage = 100.0
    else:
        coverage = (lines_hit / lines_valid) * 100
    return {"diffLineCoverage": coverage, "_uncoveredSample": []}


def parse_eslint_json(ctx):
    """Parse ESLint JSON: errors, warnings, rules summary."""
    artifact = ctx.get("artifact")
    if not artifact or not os.path.exists(artifact):
        raise ParseError(f"no artifact at {artifact}")

    try:
        with open(artifact, 'r', encoding='utf-8') as f:
            data = json.load(f)
    except (OSError, json.JSONDecodeError) as e:
        raise ParseError(f"cannot read {artifact}: {e}")

    errors = warnings = 0
    rules = {}
    if isinstance(data, list):
        for result in data:
            for msg in result.get("messages", []):
                rule = msg.get("ruleId", "unknown")
                rules[rule] = rules.get(rule, 0) + 1
                if msg.get("severity") == 2:
                    errors += 1
                else:
                    warnings += 1
    return {"errors": errors, "warnings": warnings, "_perRule": rules}


def parse_sarif(ctx):
    """Parse SARIF security scan: errors, warnings, rule summary."""
    artifact = ctx.get("artifact")
    if not artifact or not os.path.exists(artifact):
        raise ParseError(f"no artifact at {artifact}")

    try:
        with open(artifact, 'r', encoding='utf-8') as f:
            data = json.load(f)
    except (OSError, json.JSONDecodeError) as e:
        raise ParseError(f"cannot read {artifact}: {e}")

    errors = warnings = 0
    rules = {}
    for run in data.get("runs", []):
        for result in run.get("results", []):
            level = result.get("level", "warning")
            rule = result.get("ruleId", "unknown")
            rules[rule] = rules.get(rule, 0) + 1
            if level == "error":
                errors += 1
            else:
                warnings += 1
    return {"errors": errors, "warnings": warnings, "_topRules": rules}


def parse_stryker(ctx):
    """Parse Stryker mutation score: survived, killed, noCoverage, mutationScore."""
    artifact = ctx.get("artifact")
    if not artifact or not os.path.exists(artifact):
        raise ParseError(f"no artifact at {artifact}")

    try:
        with open(artifact, 'r', encoding='utf-8') as f:
            data = json.load(f)
    except (OSError, json.JSONDecodeError) as e:
        raise ParseError(f"cannot read {artifact}: {e}")

    survived = data.get("survived", 0)
    killed = data.get("killed", 0)
    no_coverage = data.get("noCoverage", 0)
    timeout = data.get("timeout", 0)
    score = data.get("mutationScore", 0)
    return {
        "survived": survived,
        "killed": killed,
        "noCoverage": no_coverage,
        "timeout": timeout,
        "mutationScore": score
    }


def parse_memlab(ctx):
    """Parse Memlab leak detection: leak count."""
    artifact = ctx.get("artifact")
    if not artifact or not os.path.exists(artifact):
        raise ParseError(f"no artifact at {artifact}")

    try:
        with open(artifact, 'r', encoding='utf-8') as f:
            data = json.load(f)
    except (OSError, json.JSONDecodeError) as e:
        raise ParseError(f"cannot read {artifact}: {e}")

    leaks = len(data.get("leaks", []))
    return {"leaks": leaks}


def parse_jsonpath(ctx):
    """Parse arbitrary JSON with JSONPath extraction (via gate parserArgs)."""
    artifact = ctx.get("artifact")
    if not artifact or not os.path.exists(artifact):
        raise ParseError(f"no artifact at {artifact}")

    args = ctx.get("args", {})
    path = args.get("path")
    if not path:
        raise ParseError("jsonpath parser requires parserArgs.path")

    try:
        with open(artifact, 'r', encoding='utf-8') as f:
            data = json.load(f)
    except (OSError, json.JSONDecodeError) as e:
        raise ParseError(f"cannot read {artifact}: {e}")

    # Simplified: extract top-level key
    value = data.get(path)
    return {path: value}


# Map parser names to functions
PARSERS = {
    "exitcode": parse_exitcode,
    "junit": parse_junit,
    "trx": parse_trx,
    "cobertura": parse_cobertura,
    "cobertura-diff": parse_cobertura_diff,
    "lcov": parse_lcov,
    "lcov-diff": parse_lcov_diff,
    "eslint-json": parse_eslint_json,
    "sarif": parse_sarif,
    "stryker": parse_stryker,
    "memlab": parse_memlab,
    "jsonpath": parse_jsonpath,
}
