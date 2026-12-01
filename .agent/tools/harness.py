#!/usr/bin/env python3
"""Harness runner and verification system.

Commands:
  validate       Validate harness.yaml schema compliance
  lock           Lock/unlock contract version
  doctor         Check toolchain and environment
  gate list      Show configured gates
  gate run       Execute gates for a spec
  tier list      Show configured tiers
  explain        Explain gate contracts and thresholds
  context        Delegate to context_gate.py
  cp-lock        Copy lock file between branches

Usage:
  python harness.py <command> [--lane LANE] [--id ID] [--tier TIER] [args...]
"""

import argparse
import json
import os
import re
import subprocess
import sys
from pathlib import Path

try:
    import hyaml
except ImportError:
    sys.path.insert(0, os.path.dirname(__file__))
    import hyaml

try:
    import parsers
except ImportError:
    sys.path.insert(0, os.path.dirname(__file__))
    import parsers


CONTRACT_VERSION = "1.0"
TIERS = ["L0", "L1", "L2", "L3"]
LANES = ["inner", "outer"]


class HarnessError(Exception):
    """Harness validation/execution error."""
    pass


def load_config(config_path=".agent/harness.yaml"):
    """Load and parse harness.yaml."""
    if not os.path.exists(config_path):
        raise HarnessError(f"harness.yaml not found at {config_path}")
    try:
        with open(config_path, 'r') as f:
            return hyaml.loads(f.read())
    except hyaml.HYamlError as e:
        raise HarnessError(f"parse error in {config_path}: {e}")


def validate(config):
    """Check harness.yaml schema and contract compliance."""
    errors = []

    # Check contract version
    contract_ver = config.get("contract")
    if not contract_ver:
        errors.append("missing 'contract' version")
    elif contract_ver != CONTRACT_VERSION:
        errors.append(f"contract version {contract_ver} != {CONTRACT_VERSION}")

    # Check tiers
    tiers = config.get("tiers", {})
    if not isinstance(tiers, dict):
        errors.append("tiers must be a mapping")
    for tier in tiers:
        if tier not in TIERS:
            errors.append(f"unknown tier '{tier}' (expected {TIERS})")

    # Check lanes
    lanes = config.get("lanes", {})
    if not isinstance(lanes, dict):
        errors.append("lanes must be a mapping")
    for lane in lanes:
        if lane not in LANES:
            errors.append(f"unknown lane '{lane}' (expected {LANES})")

    # Check gates
    gates = config.get("gates", {})
    if not isinstance(gates, dict):
        errors.append("gates must be a mapping")
    for gate_id, gate_def in gates.items():
        if isinstance(gate_def, str):
            # pointer: expand and validate
            ref_gate = resolve_gate(gate_id, gates)
            if not ref_gate:
                errors.append(f"gate '{gate_id}' is pointer but target not found")
        else:
            # full gate definition
            if not isinstance(gate_def, dict):
                errors.append(f"gate '{gate_id}' must be string (pointer) or mapping (full)")
            elif not gate_def.get("run"):
                errors.append(f"gate '{gate_id}' missing 'run' command")
            elif not gate_def.get("threshold"):
                errors.append(f"gate '{gate_id}' missing 'threshold' expression")

    if errors:
        raise HarnessError("validation errors:\n  " + "\n  ".join(errors))


def resolve_gate(gate_id, gates):
    """Resolve a gate pointer to full definition."""
    if gate_id not in gates:
        return None
    gate_def = gates[gate_id]
    if isinstance(gate_def, str):
        # pointer: recurse
        return resolve_gate(gate_def, gates)
    return gate_def


def resolve_gates(gates):
    """Expand all pointer gates into full definitions."""
    expanded = {}
    for gate_id, gate_def in gates.items():
        expanded[gate_id] = resolve_gate(gate_id, gates) or gate_def
    return expanded


def parse_threshold(threshold_str):
    """Parse threshold expression into AST."""
    # Simple recursive descent parser for: metric > N, metric >= N, etc.
    # and logical operators: AND, OR
    return _parse_or(threshold_str.strip())


def _parse_or(s):
    """Parse OR expression."""
    parts = re.split(r'\bOR\b', s, flags=re.IGNORECASE)
    if len(parts) == 1:
        return _parse_and(parts[0])
    return ("OR", [_parse_and(p) for p in parts])


def _parse_and(s):
    """Parse AND expression."""
    parts = re.split(r'\bAND\b', s, flags=re.IGNORECASE)
    if len(parts) == 1:
        return _parse_comparison(parts[0])
    return ("AND", [_parse_comparison(p) for p in parts])


def _parse_comparison(s):
    """Parse comparison: metric op value."""
    match = re.match(r'(\w+)\s*(>=|<=|>|<|==|!=)\s*(\d+(?:\.\d+)?)', s.strip())
    if not match:
        raise HarnessError(f"invalid threshold expression: {s}")
    metric, op, value = match.groups()
    try:
        value = float(value) if '.' in value else int(value)
    except ValueError:
        raise HarnessError(f"invalid threshold value: {value}")
    return ("CMP", metric, op, value)


def eval_threshold(ast, metrics):
    """Evaluate threshold AST against metrics dict."""
    if ast[0] == "OR":
        return any(eval_threshold(child, metrics) for child in ast[1])
    elif ast[0] == "AND":
        return all(eval_threshold(child, metrics) for child in ast[1])
    elif ast[0] == "CMP":
        _, metric, op, value = ast
        actual = metrics.get(metric)
        if actual is None:
            return False
        if op == ">":
            return actual > value
        elif op == ">=":
            return actual >= value
        elif op == "<":
            return actual < value
        elif op == "<=":
            return actual <= value
        elif op == "==":
            return actual == value
        elif op == "!=":
            return actual != value
    return False


def select_gates(config, lane=None, gate_id=None, tier=None):
    """Filter gates by lane, id, tier."""
    gates = config.get("gates", {})
    expanded = resolve_gates(gates)
    result = {}

    for gid, gdef in expanded.items():
        if gate_id and gid != gate_id:
            continue
        if lane and gdef.get("lane") != lane:
            continue
        if tier and gdef.get("tier") != tier:
            continue
        result[gid] = gdef

    return result


def cmd_validate(args, config):
    """Validate harness.yaml."""
    try:
        validate(config)
        print("✓ harness.yaml is valid")
    except HarnessError as e:
        print(f"✗ {e}", file=sys.stderr)
        return 1
    return 0


def cmd_lock(args, config):
    """Lock contract version."""
    lock_file = ".agent/harness.lock"
    lock_data = {
        "contract": CONTRACT_VERSION,
        "locked_at": Path(lock_file).stat().st_mtime if os.path.exists(lock_file) else None
    }
    os.makedirs(os.path.dirname(lock_file), exist_ok=True)
    with open(lock_file, 'w') as f:
        json.dump(lock_data, f, indent=2)
    print(f"✓ locked to contract {CONTRACT_VERSION}")
    return 0


def cmd_doctor(args, config):
    """Check environment and dependencies."""
    checks = {
        "python": ("python --version", "Python version"),
        "git": ("git --version", "Git available"),
        "dotnet": ("dotnet --version", "Dotnet SDK"),
    }
    passed = failed = 0
    for name, (cmd, desc) in checks.items():
        try:
            result = subprocess.run(cmd.split(), capture_output=True, timeout=5)
            if result.returncode == 0:
                print(f"✓ {desc}: {result.stdout.decode().strip()[:60]}")
                passed += 1
            else:
                print(f"✗ {desc}: failed")
                failed += 1
        except (subprocess.TimeoutExpired, FileNotFoundError):
            print(f"✗ {desc}: not found")
            failed += 1
    print(f"\n{passed} passed, {failed} failed")
    return 0 if failed == 0 else 1


def cmd_gate_list(args, config):
    """List configured gates."""
    lane = args.lane
    tier = args.tier
    gate_id = args.id
    gates = select_gates(config, lane=lane, gate_id=gate_id, tier=tier)
    if not gates:
        print("no gates matched")
        return 0
    print(f"{'ID':<20} {'Lane':<8} {'Tier':<4} {'Run':<40}")
    print("-" * 80)
    for gid, gdef in gates.items():
        run_cmd = gdef.get("run", "")[:37] + "..."
        print(f"{gid:<20} {gdef.get('lane', 'any'):<8} {gdef.get('tier', 'any'):<4} {run_cmd:<40}")
    return 0


def cmd_gate_run(args, config):
    """Execute gates and record evidence."""
    lane = args.lane or "inner"
    gates = select_gates(config, lane=lane)
    if not gates:
        print("no gates matched", file=sys.stderr)
        return 1

    evidence_dir = f".agent/evidence/{lane}"
    os.makedirs(evidence_dir, exist_ok=True)

    for gate_id, gate_def in gates.items():
        print(f"[{gate_id}] running: {gate_def.get('run', '')[:60]}")
        try:
            result = subprocess.run(
                gate_def['run'],
                shell=True,
                capture_output=True,
                timeout=gate_def.get("timeout", 300)
            )
            metrics = {}
            parser_name = gate_def.get("parser")
            if parser_name and parser_name in parsers.PARSERS:
                try:
                    ctx = {
                        "returncode": result.returncode,
                        "stdout": result.stdout.decode('utf-8', errors='ignore'),
                        "stderr": result.stderr.decode('utf-8', errors='ignore'),
                        "artifact": gate_def.get("artifact"),
                        "args": gate_def.get("parserArgs", {})
                    }
                    metrics = parsers.PARSERS[parser_name](ctx)
                except parsers.ParseError as e:
                    print(f"  ✗ parse error: {e}", file=sys.stderr)
                    continue
            threshold_ast = parse_threshold(gate_def.get("threshold", "exit >= 0"))
            passed = eval_threshold(threshold_ast, metrics)
            status = "PASS" if passed else "FAIL"
            print(f"  [{status}] {gate_def.get('threshold', '...')}")
            evidence_file = f"{evidence_dir}/{gate_id}.json"
            with open(evidence_file, 'w') as f:
                json.dump({
                    "gate": gate_id,
                    "status": status,
                    "metrics": metrics,
                    "threshold": gate_def.get("threshold"),
                    "returncode": result.returncode
                }, f, indent=2)
        except subprocess.TimeoutExpired:
            print(f"  ✗ timeout", file=sys.stderr)
        except Exception as e:
            print(f"  ✗ error: {e}", file=sys.stderr)

    return 0


def cmd_tier_list(args, config):
    """List configured tiers."""
    tiers = config.get("tiers", {})
    if not tiers:
        print("no tiers configured")
        return 0
    print(f"{'Tier':<6} {'Gates':<50}")
    print("-" * 60)
    for tier_id, tier_def in tiers.items():
        gates_str = ", ".join(tier_def.get("gates", []))[:47] + ("..." if len(tier_def.get("gates", [])) > 3 else "")
        print(f"{tier_id:<6} {gates_str:<50}")
    return 0


def cmd_explain(args, config):
    """Explain gate contracts."""
    gate_id = args.id
    gates = config.get("gates", {})
    if not gate_id:
        print("--id <gate_id> required", file=sys.stderr)
        return 1
    if gate_id not in gates:
        print(f"gate '{gate_id}' not found", file=sys.stderr)
        return 1
    gate_def = resolve_gate(gate_id, gates)
    print(f"Gate: {gate_id}")
    print(f"  Lane: {gate_def.get('lane', 'any')}")
    print(f"  Tier: {gate_def.get('tier', 'any')}")
    print(f"  Run: {gate_def.get('run', '')}")
    print(f"  Threshold: {gate_def.get('threshold', 'N/A')}")
    print(f"  Parser: {gate_def.get('parser', 'none')}")
    print(f"  Timeout: {gate_def.get('timeout', 300)}s")
    return 0


def cmd_context(args, config):
    """Delegate to context_gate.py."""
    # Import and invoke context_gate command
    try:
        import context_gate
        return context_gate.main(sys.argv[2:])
    except ImportError:
        print("context_gate.py not found", file=sys.stderr)
        return 1


def main(argv=None):
    """Main entry point."""
    parser = argparse.ArgumentParser(
        description="Bold IDP Harness runner and verification system",
        add_help=False
    )
    parser.add_argument("command", nargs="?", default="help")
    parser.add_argument("--lane", choices=LANES, help="Filter by lane")
    parser.add_argument("--id", help="Filter by gate ID")
    parser.add_argument("--tier", choices=TIERS, help="Filter by tier")
    parser.add_argument("--config", default=".agent/harness.yaml", help="Path to harness.yaml")

    if argv is None:
        argv = sys.argv[1:]

    if not argv or argv[0] == "help":
        print(__doc__)
        return 0

    args, remaining = parser.parse_known_args(argv)

    try:
        config = load_config(args.config)
    except HarnessError as e:
        print(f"Error: {e}", file=sys.stderr)
        return 1

    commands = {
        "validate": cmd_validate,
        "lock": cmd_lock,
        "doctor": cmd_doctor,
        "gate": {
            "list": cmd_gate_list,
            "run": cmd_gate_run,
        },
        "tier": {
            "list": cmd_tier_list,
        },
        "explain": cmd_explain,
        "context": cmd_context,
    }

    cmd = args.command
    if cmd not in commands:
        print(f"unknown command: {cmd}", file=sys.stderr)
        return 1

    target = commands[cmd]
    if isinstance(target, dict):
        subcommand = remaining[0] if remaining else "help"
        if subcommand not in target:
            print(f"unknown subcommand: {subcommand}", file=sys.stderr)
            return 1
        return target[subcommand](args, config)
    else:
        return target(args, config)


if __name__ == "__main__":
    sys.exit(main())
