#!/usr/bin/env python3
"""Context gating: read spec before accessing source files.

Enforces the workflow gate sequence before allowing src/** reads.
Gates: ORIENT → ROUTE → REQUIREMENT → SPEC → ISOLATION/SCOPE → LOCKED

State file: .agent/evidence/context/<task>.json
Policy: context-before-source (no src/** access until CONTEXT READY)

Commands:
  start <task_type>     Load workflow and open first gate
  pass <gate>           Record evidence for current gate, advance to next
  check                 Verify CONTEXT READY, unlock src/**
  status                Show current gate state
"""

import argparse
import json
import os
import re
import subprocess
import sys
from datetime import datetime
from pathlib import Path

try:
    import hyaml
except ImportError:
    sys.path.insert(0, os.path.dirname(__file__))
    import hyaml


class ContextGateError(Exception):
    """Context gating error."""
    pass


def load_workflow(task_type):
    """Load workflow from .agent/workflows/<task_type>-workflow.md."""
    workflow_file = f".agent/workflows/{task_type}-workflow.md"
    if not os.path.exists(workflow_file):
        raise ContextGateError(f"workflow not found: {workflow_file}")

    workflow = {
        "type": task_type,
        "gates": []
    }

    # Simple parser: extract gate definitions from workflow markdown
    # Expected format:
    # ## Gate: GATE_NAME
    # Policy: <description>
    # ...
    with open(workflow_file, 'r') as f:
        content = f.read()
        for match in re.finditer(r'## Gate: (\w+)', content):
            gate_name = match.group(1)
            workflow["gates"].append(gate_name)

    if not workflow["gates"]:
        # Default sequence for any task type
        if task_type == "bugfix":
            workflow["gates"] = ["ORIENT", "ROUTE", "REQUIREMENT", "SPEC", "ISOLATION", "LOCKED"]
        elif task_type == "feature":
            workflow["gates"] = ["ORIENT", "ROUTE", "REQUIREMENT", "SPEC", "SCOPE", "LOCKED"]
        else:
            workflow["gates"] = ["ORIENT", "ROUTE", "REQUIREMENT", "SPEC", "LOCKED"]

    return workflow


def get_context_state_file(task_id):
    """Path to context state file."""
    return f".agent/evidence/context/{task_id}.json"


def load_context_state(task_id):
    """Load context state from file."""
    state_file = get_context_state_file(task_id)
    if not os.path.exists(state_file):
        return None
    try:
        with open(state_file, 'r') as f:
            return json.load(f)
    except (IOError, json.JSONDecodeError):
        return None


def save_context_state(task_id, state):
    """Save context state to file."""
    state_file = get_context_state_file(task_id)
    os.makedirs(os.path.dirname(state_file), exist_ok=True)
    with open(state_file, 'w') as f:
        json.dump(state, f, indent=2)


def cmd_start(args, task_type, task_id):
    """Start context gating: load workflow, open first gate."""
    if not task_type:
        raise ContextGateError("task type required (bugfix|feature|refactor|api-change|performance|security|incident|test-backfill|dependency-upgrade|escalation)")

    workflow = load_workflow(task_type)

    state = {
        "task_id": task_id,
        "task_type": task_type,
        "workflow": workflow["gates"],
        "current_gate_index": 0,
        "started_at": datetime.now().isoformat(),
        "gates": {}
    }

    for gate_name in workflow["gates"]:
        state["gates"][gate_name] = {
            "status": "pending",
            "evidence": None,
            "passed_at": None
        }

    save_context_state(task_id, state)
    current_gate = workflow["gates"][0]
    print(f"✓ context gating started for task {task_id} ({task_type})")
    print(f"  Workflow: {' → '.join(workflow['gates'])}")
    print(f"  Current gate: {current_gate}")
    print()
    print(f"Please provide evidence for gate: {current_gate}")
    print(f"  Command: python .agent/tools/context_gate.py pass {current_gate} --task {task_id} --evidence \"...\"")


def cmd_pass(args, task_id):
    """Record evidence and advance to next gate."""
    if not args.gate:
        raise ContextGateError("gate name required")

    state = load_context_state(task_id)
    if not state:
        raise ContextGateError(f"no context for task {task_id}; run 'start' first")

    gate_name = args.gate.upper()
    if gate_name not in state["gates"]:
        raise ContextGateError(f"gate '{gate_name}' not in workflow")

    evidence = args.evidence or ""
    if not evidence:
        raise ContextGateError("--evidence required")

    # Validate evidence format per gate
    if gate_name == "ROUTE":
        if not evidence.startswith("ROUTED:"):
            raise ContextGateError("ROUTE evidence must start with 'ROUTED:'")
        if len(evidence) < 50:
            raise ContextGateError("ROUTE evidence too brief (min 50 chars)")

    if gate_name == "SPEC":
        # Expect reference to openspec/specs/**/spec.md
        if not re.search(r'openspec/.*spec\.md', evidence):
            raise ContextGateError("SPEC evidence must reference openspec/specs/**/spec.md")

    if gate_name in ("ISOLATION", "SCOPE"):
        # Require user confirmation
        if not args.user_confirmed:
            print(f"Gate {gate_name} requires user confirmation.")
            print("Please re-run with --user-confirmed \"<user's reply>\"")
            raise ContextGateError(f"{gate_name} requires user confirmation")
        evidence = args.user_confirmed

    # Record gate passage
    state["gates"][gate_name]["status"] = "passed"
    state["gates"][gate_name]["evidence"] = evidence
    state["gates"][gate_name]["passed_at"] = datetime.now().isoformat()

    # Find next pending gate
    current_idx = state["workflow"].index(gate_name)
    next_idx = current_idx + 1
    if next_idx < len(state["workflow"]):
        next_gate = state["workflow"][next_idx]
        state["current_gate_index"] = next_idx
        save_context_state(task_id, state)
        print(f"✓ {gate_name} passed")
        print(f"  Next gate: {next_gate}")
        print(f"  Command: python .agent/tools/context_gate.py pass {next_gate} --task {task_id} --evidence \"...\"")
    else:
        # All gates passed
        state["current_gate_index"] = len(state["workflow"])
        state["locked"] = True
        state["locked_at"] = datetime.now().isoformat()
        save_context_state(task_id, state)
        print(f"✓ {gate_name} passed")
        print(f"✓ CONTEXT READY - all gates locked")


def cmd_check(args, task_id):
    """Verify CONTEXT READY."""
    state = load_context_state(task_id)
    if not state:
        raise ContextGateError(f"no context for task {task_id}; run 'start' first")

    if not state.get("locked"):
        pending = [g for g, s in state["gates"].items() if s["status"] == "pending"]
        print(f"CONTEXT NOT READY", file=sys.stderr)
        print(f"  Pending gates: {', '.join(pending)}", file=sys.stderr)
        return 1

    print("✓ CONTEXT READY")
    print(f"  All {len(state['workflow'])} gates passed")
    print(f"  src/** is UNLOCKED for {task_id}")
    return 0


def cmd_status(args, task_id):
    """Show current gate state."""
    state = load_context_state(task_id)
    if not state:
        raise ContextGateError(f"no context for task {task_id}; run 'start' first")

    print(f"Task: {task_id} ({state['task_type']})")
    print(f"Started: {state['started_at']}")
    print()
    print(f"{'Gate':<12} {'Status':<12} {'Passed':<12} {'Evidence'}")
    print("-" * 80)
    for gate_name in state["workflow"]:
        gate_state = state["gates"][gate_name]
        status = gate_state["status"].upper()
        passed = gate_state["passed_at"] or "-"
        evidence_preview = gate_state["evidence"][:40] + "..." if gate_state["evidence"] else "-"
        print(f"{gate_name:<12} {status:<12} {str(passed)[:12]:<12} {evidence_preview}")

    if state.get("locked"):
        print()
        print("✓ CONTEXT LOCKED at", state.get("locked_at"))


def main(argv=None):
    """Main entry point."""
    parser = argparse.ArgumentParser(
        description="Context gating enforcement: read spec before source",
        add_help=False
    )
    parser.add_argument("command", nargs="?", default="help")
    parser.add_argument("gate", nargs="?", help="Gate name (for 'pass')")
    parser.add_argument("--task", required=True, help="Task ID")
    parser.add_argument("--type", help="Task type (bugfix|feature|...)")
    parser.add_argument("--evidence", help="Gate evidence")
    parser.add_argument("--user-confirmed", help="User confirmation for ISOLATION/SCOPE")

    if argv is None:
        argv = sys.argv[1:]

    if not argv or argv[0] == "help":
        print(__doc__)
        return 0

    args = parser.parse_args(argv)
    task_id = args.task

    try:
        if args.command == "start":
            cmd_start(args, args.type, task_id)
        elif args.command == "pass":
            cmd_pass(args, task_id)
        elif args.command == "check":
            return cmd_check(args, task_id)
        elif args.command == "status":
            cmd_status(args, task_id)
        else:
            print(f"unknown command: {args.command}", file=sys.stderr)
            return 1
    except ContextGateError as e:
        print(f"✗ {e}", file=sys.stderr)
        return 1

    return 0


if __name__ == "__main__":
    sys.exit(main())
