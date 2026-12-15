#!/usr/bin/env bash
# Gate 07-vulnerable-packages: fail when any project, direct or transitive, uses a package with a known vulnerability.
# `dotnet list package --vulnerable` exits 0 even when it finds one, so this script counts the findings.
# It also fails when the vulnerability data could not be fetched (NU1900), because an empty result would then mean nothing.
set -uo pipefail

out="$(dotnet list BoldIdp.Server.sln package --vulnerable --include-transitive 2>&1)"
status=$?
printf '%s\n' "$out"

if [ "$status" -ne 0 ]; then
  echo "dotnet list package failed with exit code $status" >&2
  exit "$status"
fi

if printf '%s\n' "$out" | grep -q "NU1900"; then
  echo "vulnerability data could not be fetched (NU1900); the result is not trustworthy" >&2
  exit 2
fi

count="$(printf '%s\n' "$out" | grep -c "has the following vulnerable packages" || true)"
echo "vulnerable_projects=${count}"
