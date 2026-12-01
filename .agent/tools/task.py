#!/usr/bin/env python3
"""Task state machine and workflow management.

State model: backlog → todo → active → verifying → review → done → archived
Blocked state tracks dependencies until resolved.

State file: .agent/tasks/index.json
Journal: .agent/tasks/journal.jsonl

Commands:
  next              Pick next eligible task
  done              Mark task complete (requires gate evidence)
  approve           Approve task in review
  reject            Reject task back to active
  block             Block task on dependency
  unblock           Unblock task
  add               Create new task
  promote           Move task forward in state
  defer             Move task back to backlog
  rollback          Undo last state change
  status            Show task state
  list              List tasks
  info <task_id>    Show task details
  archive           Move completed tasks to archive
  doctor            Check task invariants

Invariants enforced:
  - At most 1 active task (configurable)
  - Dependencies resolved against done-ledger (persists across archive)
  - Task IDs monotonic, never reused
  - Done requires gate evidence unless --override
"""

import argparse
import json
import os
import sys
from datetime import datetime
from pathlib import Path

try:
    import hyaml
except ImportError:
    sys.path.insert(0, os.path.dirname(__file__))
    import hyaml


class TaskError(Exception):
    """Task state machine error."""
    pass


# Task states
STATES = ["backlog", "todo", "active", "verifying", "review", "done", "archived"]
TERMINAL_STATES = ["done", "archived"]
MAX_ACTIVE = 1  # Configurable from .agent/tasks/config.json


def load_index():
    """Load task index."""
    index_file = ".agent/tasks/index.json"
    if not os.path.exists(index_file):
        return {
            "max_active": MAX_ACTIVE,
            "next_id": 1,
            "tasks": {},
            "done_ledger": []  # Never cleared; persists across archive
        }
    try:
        with open(index_file, 'r') as f:
            return json.load(f)
    except (IOError, json.JSONDecodeError):
        return {
            "max_active": MAX_ACTIVE,
            "next_id": 1,
            "tasks": {},
            "done_ledger": []
        }


def save_index(index):
    """Save task index."""
    index_file = ".agent/tasks/index.json"
    os.makedirs(os.path.dirname(index_file), exist_ok=True)
    with open(index_file, 'w') as f:
        json.dump(index, f, indent=2)


def journal_event(event_type, task_id, details):
    """Append event to task journal."""
    journal_file = ".agent/tasks/journal.jsonl"
    os.makedirs(os.path.dirname(journal_file), exist_ok=True)
    event = {
        "timestamp": datetime.now().isoformat(),
        "event": event_type,
        "task_id": task_id,
        "details": details
    }
    with open(journal_file, 'a') as f:
        f.write(json.dumps(event) + '\n')


def unmet(task, index):
    """Return list of unmet dependencies (dependencies not in done_ledger)."""
    deps = task.get("depends_on", [])
    done = set(index.get("done_ledger", []))
    return [d for d in deps if d not in done]


def detect_cycle(task_id, task, index, visited=None):
    """Detect circular dependency."""
    if visited is None:
        visited = set()
    if task_id in visited:
        return True  # Cycle detected
    visited.add(task_id)
    for dep_id in task.get("depends_on", []):
        if dep_id not in index["tasks"]:
            continue
        dep_task = index["tasks"][dep_id]
        if detect_cycle(dep_id, dep_task, index, visited.copy()):
            return True
    return False


def cmd_next(args, index):
    """Pick next eligible task."""
    # Find oldest todo task with no unmet dependencies
    candidates = []
    for task_id, task in index["tasks"].items():
        if task.get("state") == "todo" and not unmet(task, index):
            candidates.append((task.get("created_at"), task_id, task))

    if not candidates:
        print("no eligible tasks")
        return

    candidates.sort()
    _, task_id, task = candidates[0]

    # Check active limit
    active_count = len([t for t in index["tasks"].values() if t.get("state") == "active"])
    if active_count >= index.get("max_active", MAX_ACTIVE):
        print(f"cannot activate: {active_count}/{index.get('max_active')} active limit reached")
        return 1

    # Transition to active
    task["state"] = "active"
    task["activated_at"] = datetime.now().isoformat()
    save_index(index)
    journal_event("activated", task_id, {"previous_state": "todo", "title": task.get("title")})
    print(f"✓ activated task {task_id}: {task.get('title')}")


def cmd_done(args, index):
    """Mark task complete."""
    task_id = args.task_id
    if task_id not in index["tasks"]:
        raise TaskError(f"task {task_id} not found")

    task = index["tasks"][task_id]
    if task.get("state") not in ("verifying", "review"):
        raise TaskError(f"task {task_id} is {task['state']}, must be verifying or review")

    # Check for gate evidence unless --override
    if not args.override and not task.get("gate_evidence"):
        print("task requires gate evidence; use --override to skip")
        return 1

    task["state"] = "done"
    task["completed_at"] = datetime.now().isoformat()
    index["done_ledger"].append(task_id)
    save_index(index)
    journal_event("completed", task_id, {"title": task.get("title")})
    print(f"✓ task {task_id} completed")


def cmd_approve(args, index):
    """Approve task in review."""
    task_id = args.task_id
    if task_id not in index["tasks"]:
        raise TaskError(f"task {task_id} not found")

    task = index["tasks"][task_id]
    if task.get("state") != "review":
        raise TaskError(f"task {task_id} is {task['state']}, must be in review")

    task["state"] = "verifying"
    task["approved_at"] = datetime.now().isoformat()
    save_index(index)
    journal_event("approved", task_id, {"title": task.get("title")})
    print(f"✓ task {task_id} approved → verifying")


def cmd_reject(args, index):
    """Reject task back to active."""
    task_id = args.task_id
    if task_id not in index["tasks"]:
        raise TaskError(f"task {task_id} not found")

    task = index["tasks"][task_id]
    if task.get("state") != "review":
        raise TaskError(f"task {task_id} is {task['state']}, must be in review")

    task["state"] = "active"
    task["rejected_at"] = datetime.now().isoformat()
    save_index(index)
    journal_event("rejected", task_id, {"title": task.get("title")})
    print(f"✓ task {task_id} rejected → active")


def cmd_block(args, index):
    """Block task on dependency."""
    task_id = args.task_id
    dep_id = args.depends_on
    if task_id not in index["tasks"]:
        raise TaskError(f"task {task_id} not found")
    if dep_id not in index["tasks"] and dep_id not in index.get("done_ledger", []):
        raise TaskError(f"dependency {dep_id} not found")

    task = index["tasks"][task_id]
    if "depends_on" not in task:
        task["depends_on"] = []
    if dep_id not in task["depends_on"]:
        task["depends_on"].append(dep_id)

    # Check for cycles
    if detect_cycle(task_id, task, index):
        task["depends_on"].remove(dep_id)
        raise TaskError(f"circular dependency detected: {task_id} → {dep_id}")

    task["blocked"] = True
    save_index(index)
    journal_event("blocked", task_id, {"depends_on": dep_id})
    print(f"✓ task {task_id} blocked on {dep_id}")


def cmd_unblock(args, index):
    """Unblock task."""
    task_id = args.task_id
    if task_id not in index["tasks"]:
        raise TaskError(f"task {task_id} not found")

    task = index["tasks"][task_id]
    if unmet(task, index):
        raise TaskError(f"unmet dependencies: {unmet(task, index)}")

    task["blocked"] = False
    save_index(index)
    journal_event("unblocked", task_id, {})
    print(f"✓ task {task_id} unblocked")


def cmd_add(args, index):
    """Create new task."""
    title = args.title
    deps = args.depends_on or []

    task_id = str(index["next_id"])
    index["next_id"] += 1

    task = {
        "id": task_id,
        "title": title,
        "state": "backlog",
        "created_at": datetime.now().isoformat(),
        "depends_on": deps,
        "blocked": len(deps) > 0
    }

    # Check for cycles
    if detect_cycle(task_id, task, index):
        index["next_id"] -= 1
        raise TaskError("circular dependency detected")

    index["tasks"][task_id] = task
    save_index(index)
    journal_event("created", task_id, {"title": title, "depends_on": deps})
    print(f"✓ created task {task_id}: {title}")


def cmd_promote(args, index):
    """Move task forward in state."""
    task_id = args.task_id
    if task_id not in index["tasks"]:
        raise TaskError(f"task {task_id} not found")

    task = index["tasks"][task_id]
    current_idx = STATES.index(task["state"])
    if current_idx >= len(STATES) - 1:
        raise TaskError(f"task {task_id} is in terminal state {task['state']}")

    next_state = STATES[current_idx + 1]
    task["state"] = next_state
    save_index(index)
    journal_event("promoted", task_id, {"from": task["state"], "to": next_state})
    print(f"✓ task {task_id} → {next_state}")


def cmd_defer(args, index):
    """Move task back to backlog."""
    task_id = args.task_id
    if task_id not in index["tasks"]:
        raise TaskError(f"task {task_id} not found")

    task = index["tasks"][task_id]
    if task["state"] == "backlog":
        raise TaskError(f"task {task_id} is already in backlog")

    task["state"] = "backlog"
    save_index(index)
    journal_event("deferred", task_id, {"from": task["state"]})
    print(f"✓ task {task_id} deferred → backlog")


def cmd_rollback(args, index):
    """Undo last state change (read from journal)."""
    journal_file = ".agent/tasks/journal.jsonl"
    if not os.path.exists(journal_file):
        raise TaskError("no journal to rollback")

    # Read journal in reverse to find last event for task
    with open(journal_file, 'r') as f:
        events = [json.loads(line) for line in f if line.strip()]

    if not events:
        raise TaskError("no events to rollback")

    # Find most recent state-changing event
    for event in reversed(events):
        if event.get("event") in ("activated", "promoted", "deferred", "approved", "rejected", "completed"):
            # Would need to restore previous state from event details
            # Simplified: just acknowledge
            print(f"ℹ would rollback {event['event']} of task {event['task_id']}")
            print("Note: full rollback not implemented; manual fix recommended")
            return


def cmd_status(args, index):
    """Show task state."""
    print(f"{'ID':<6} {'State':<12} {'Title':<40} {'Deps':<10}")
    print("-" * 80)
    for task_id, task in sorted(index["tasks"].items(), key=lambda x: int(x[0])):
        deps_str = f"[{len(task.get('depends_on', []))}]" if task.get("depends_on") else "-"
        state = task.get("state", "unknown")
        title = task.get("title", "")[:37]
        print(f"{task_id:<6} {state:<12} {title:<40} {deps_str:<10}")

    print()
    print(f"Done ledger: {len(index.get('done_ledger', []))} tasks")
    active = len([t for t in index["tasks"].values() if t.get("state") == "active"])
    print(f"Active: {active}/{index.get('max_active', MAX_ACTIVE)}")


def cmd_list(args, index):
    """List tasks."""
    state_filter = args.state
    tasks = [t for t in index["tasks"].values() if not state_filter or t.get("state") == state_filter]
    if not tasks:
        print("no tasks")
        return
    print(f"{'ID':<6} {'State':<12} {'Title':<50}")
    print("-" * 80)
    for task in sorted(tasks, key=lambda t: int(t.get("id", "0"))):
        print(f"{task['id']:<6} {task.get('state', 'unknown'):<12} {task.get('title', ''):<50}")


def cmd_info(args, index):
    """Show task details."""
    task_id = args.task_id
    if task_id not in index["tasks"]:
        raise TaskError(f"task {task_id} not found")

    task = index["tasks"][task_id]
    print(f"Task: {task_id}")
    print(f"  Title: {task.get('title')}")
    print(f"  State: {task.get('state')}")
    print(f"  Created: {task.get('created_at')}")
    print(f"  Activated: {task.get('activated_at', '-')}")
    print(f"  Completed: {task.get('completed_at', '-')}")
    if task.get("depends_on"):
        print(f"  Dependencies: {', '.join(task['depends_on'])}")
    if task.get("blocked"):
        print(f"  Blocked: yes")
        unmet_deps = unmet(task, index)
        if unmet_deps:
            print(f"  Unmet: {', '.join(unmet_deps)}")
    if task.get("gate_evidence"):
        print(f"  Gate Evidence: yes")


def cmd_archive(args, index):
    """Move completed tasks to archive."""
    done_tasks = [t for t in index["tasks"].values() if t.get("state") == "done"]
    for task in done_tasks:
        task["state"] = "archived"
        task["archived_at"] = datetime.now().isoformat()
    save_index(index)
    print(f"✓ archived {len(done_tasks)} task(s)")


def cmd_doctor(args, index):
    """Check task invariants."""
    errors = []

    # Check max_active
    active = [t for t in index["tasks"].values() if t.get("state") == "active"]
    if len(active) > index.get("max_active", MAX_ACTIVE):
        errors.append(f"too many active tasks: {len(active)} > {index.get('max_active')}")

    # Check dependencies
    for task_id, task in index["tasks"].items():
        for dep_id in task.get("depends_on", []):
            if dep_id not in index["tasks"] and dep_id not in index.get("done_ledger", []):
                errors.append(f"task {task_id} has missing dependency {dep_id}")

    # Check cycles
    for task_id, task in index["tasks"].items():
        if detect_cycle(task_id, task, index):
            errors.append(f"task {task_id} has circular dependency")

    # Check unmet → blocked correlation
    for task_id, task in index["tasks"].items():
        unmet_deps = unmet(task, index)
        if unmet_deps and not task.get("blocked"):
            errors.append(f"task {task_id} has unmet deps but not blocked")

    if errors:
        print("✗ invariant violations:")
        for err in errors:
            print(f"  {err}")
        return 1

    print("✓ all invariants satisfied")


def main(argv=None):
    """Main entry point."""
    parser = argparse.ArgumentParser(
        description="Task state machine and workflow",
        add_help=False
    )
    parser.add_argument("command", nargs="?", default="help")
    parser.add_argument("--task-id", help="Task ID")
    parser.add_argument("--title", help="Task title")
    parser.add_argument("--depends-on", nargs="*", default=[], help="Dependency task IDs")
    parser.add_argument("--state", help="Filter by state")
    parser.add_argument("--override", action="store_true", help="Override requirements (for done)")

    if argv is None:
        argv = sys.argv[1:]

    if not argv or argv[0] == "help":
        print(__doc__)
        return 0

    args = parser.parse_args(argv)

    try:
        index = load_index()

        if args.command == "next":
            cmd_next(args, index)
        elif args.command == "done":
            cmd_done(args, index)
        elif args.command == "approve":
            cmd_approve(args, index)
        elif args.command == "reject":
            cmd_reject(args, index)
        elif args.command == "block":
            cmd_block(args, index)
        elif args.command == "unblock":
            cmd_unblock(args, index)
        elif args.command == "add":
            cmd_add(args, index)
        elif args.command == "promote":
            cmd_promote(args, index)
        elif args.command == "defer":
            cmd_defer(args, index)
        elif args.command == "rollback":
            cmd_rollback(args, index)
        elif args.command == "status":
            cmd_status(args, index)
        elif args.command == "list":
            cmd_list(args, index)
        elif args.command == "info":
            cmd_info(args, index)
        elif args.command == "archive":
            cmd_archive(args, index)
        elif args.command == "doctor":
            return cmd_doctor(args, index)
        else:
            print(f"unknown command: {args.command}", file=sys.stderr)
            return 1

    except TaskError as e:
        print(f"✗ {e}", file=sys.stderr)
        return 1

    return 0


if __name__ == "__main__":
    sys.exit(main())
