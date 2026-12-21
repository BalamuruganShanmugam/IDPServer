#!/usr/bin/env python3
"""Fail when a credential is committed: private keys, cloud and API tokens, and secret values in appsettings/.env files.

Scans the files git tracks (or the working tree when git is not available). Prints one line per finding and a summary line
`secret_findings=N`. Exit 1 when N > 0.

A reviewed false positive goes in .secrets-allowlist (repository root), one entry per line: `path:regex`, where regex must match
the offending line. Lines starting with # are comments. Keep the list short and say why in a comment.
"""
import os
import re
import subprocess
import sys

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
SKIP_DIRS = {".git", "node_modules", "bin", "obj", "dist", "coverage", "coverage-report", "TestResults", ".vs", ".agent"}
SKIP_EXT = {".png", ".jpg", ".jpeg", ".gif", ".pdf", ".ico", ".woff", ".woff2", ".ttf", ".zip", ".dll", ".exe", ".lock", ".traineddata", ".svg"}
SKIP_FILES = {"package-lock.json", "check-secrets.py"}

ANY_FILE = [
    ("private key", re.compile(r"-----BEGIN (?:RSA |EC |DSA |OPENSSH |PGP )?PRIVATE KEY-----")),
    ("AWS access key", re.compile(r"\bAKIA[0-9A-Z]{16}\b")),
    ("GitHub token", re.compile(r"\b(?:ghp|gho|ghs|ghu)_[A-Za-z0-9]{36}\b|\bgithub_pat_[A-Za-z0-9_]{60,}\b")),
    ("Slack token", re.compile(r"\bxox[abprs]-[A-Za-z0-9-]{10,}")),
    ("OpenAI-style API key", re.compile(r"\bsk-(?:proj-)?[A-Za-z0-9_-]{32,}\b")),
    ("Google API key", re.compile(r"\bAIza[0-9A-Za-z_-]{35}\b")),
    ("Azure storage account key", re.compile(r"AccountKey=[A-Za-z0-9+/]{60,}={0,2}")),
    ("connection string password", re.compile(r"(?i)(?:host|server|data source)=[^\"'\n]*;\s*(?:password|pwd)=(?!\$\{|\{|<|\*{3})[^;\"'\s]{3,}")),
]
CONFIG_VALUE = re.compile(
    r"(?i)\"(?:[A-Za-z]*(?:password|secret|apikey|api_key|clientsecret|encryptionkey|licensekey|accesskey|privatekey|token))\"\s*:\s*\"([^\"]{8,})\"")
ENV_VALUE = re.compile(r"(?i)^\s*[A-Z0-9_]*(?:PASSWORD|SECRET|API_KEY|APIKEY|TOKEN|ENCRYPTION_KEY|LICENSE_KEY)[A-Z0-9_]*\s*=\s*(\S{8,})")
PLACEHOLDER = re.compile(r"(?i)^(?:\$\{.*\}|<.*>|\{\{.*\}\}|changeme|change-me|your[-_ ].*|example.*|placeholder|x{4,}|\*{4,}|dummy.*|test.*|fake.*|sample.*)$")


def tracked_files():
    try:
        out = subprocess.run(["git", "ls-files", "-z"], cwd=ROOT, capture_output=True, check=True).stdout
        return [p for p in out.decode("utf-8", "replace").split("\0") if p]
    except Exception:
        files = []
        for base, dirs, names in os.walk(ROOT):
            dirs[:] = [d for d in dirs if d not in SKIP_DIRS]
            files += [os.path.relpath(os.path.join(base, n), ROOT) for n in names]
        return files


def allowlist():
    path = os.path.join(ROOT, ".secrets-allowlist")
    entries = []
    if os.path.exists(path):
        for raw in open(path, encoding="utf-8"):
            raw = raw.strip()
            if raw and not raw.startswith("#") and ":" in raw:
                p, rx = raw.split(":", 1)
                entries.append((p.strip().replace("\\", "/"), re.compile(rx)))
    return entries


def main():
    allowed = allowlist()
    findings = []
    for rel in tracked_files():
        rel_n = rel.replace("\\", "/")
        parts = rel_n.split("/")
        if any(p in SKIP_DIRS for p in parts[:-1]) or parts[-1] in SKIP_FILES or os.path.splitext(rel_n)[1].lower() in SKIP_EXT:
            continue
        full = os.path.join(ROOT, rel)
        try:
            if os.path.getsize(full) > 2_000_000:
                continue
            text = open(full, encoding="utf-8", errors="ignore").read()
        except OSError:
            continue
        name = parts[-1].lower()
        is_config = name.startswith("appsettings") and name.endswith(".json")
        is_env = name == ".env" or name.startswith(".env.")
        for number, line in enumerate(text.splitlines(), 1):
            hits = [label for label, rx in ANY_FILE if rx.search(line)]
            if is_config:
                m = CONFIG_VALUE.search(line)
                if m and not PLACEHOLDER.match(m.group(1)):
                    hits.append("secret value in appsettings")
            if is_env:
                m = ENV_VALUE.search(line)
                if m and not PLACEHOLDER.match(m.group(1).strip("\"'")):
                    hits.append("secret value in .env file")
            if not hits:
                continue
            if any(p == rel_n and rx.search(line) for p, rx in allowed):
                continue
            for label in hits:
                findings.append(f"{rel_n}:{number}: {label}")
    for f in findings:
        print(f)
    print(f"secret_findings={len(findings)}")
    if findings:
        print("Remove the value (use configuration or a secret store), rotate it if it was ever pushed, or, if it is not a"
              " secret, add a reviewed entry to .secrets-allowlist.")
    return 1 if findings else 0


if __name__ == "__main__":
    sys.exit(main())
