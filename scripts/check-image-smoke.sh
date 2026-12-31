#!/usr/bin/env bash
# Gate: 06-image-smoke (outer lane, runs after 05-docker-build)
#
# Starts bold-idp-server:harness with the in-memory database, local storage and a
# random encryption key made for this run (Production refuses to start without one;
# the audit key is derived from it), then requires /health/live and /health/ready to return 200.
# The runtime image has no curl, so the requests go through a published host port.
#
# Exit 0 = pass. Exit 1 = fail. Exit 127 = docker or curl not installed (NOT RUN).

set -uo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/.." || exit 1

IMAGE="${SMOKE_IMAGE:-bold-idp-server:harness}"
NAME="bold-idp-server-smoke-$$"

command -v docker >/dev/null 2>&1 || { echo "docker not found on PATH" >&2; exit 127; }
command -v curl >/dev/null 2>&1 || { echo "curl not found on PATH" >&2; exit 127; }

if ! docker image inspect "$IMAGE" >/dev/null 2>&1; then
  echo "FAIL: image $IMAGE does not exist. Run the 05-docker-build gate first." >&2
  exit 1
fi

cleanup() { docker rm -f "$NAME" >/dev/null 2>&1 || true; }
trap cleanup EXIT

if ! docker run -d --name "$NAME" -p 127.0.0.1::8080 \
     -e Database__Provider=InMemory -e Database__AllowInMemory=true -e Storage__Provider=Local \
     -e Integrations__SecretEncryptionKey="$(head -c 32 /dev/urandom | base64)" "$IMAGE" >/dev/null; then
  echo "FAIL: the container did not start." >&2
  exit 1
fi

port=$(docker port "$NAME" 8080/tcp | head -n1 | sed 's/.*://')
live=""; ready=""
for _ in $(seq 1 45); do
  if [ "$(docker inspect -f '{{.State.Running}}' "$NAME" 2>/dev/null)" != "true" ]; then
    echo "FAIL: the container exited during start-up. Container log:" >&2
    docker logs "$NAME" 2>&1 | tail -40 >&2
    exit 1
  fi
  live=$(curl -s -o /dev/null -m 5 -w '%{http_code}' "http://127.0.0.1:$port/health/live" 2>/dev/null)
  [ "$live" = "200" ] && break
  sleep 1
done
ready=$(curl -s -o /dev/null -m 10 -w '%{http_code}' "http://127.0.0.1:$port/health/ready" 2>/dev/null)

if [ "$live" != "200" ] || [ "$ready" != "200" ]; then
  echo "FAIL: /health/live returned '$live', /health/ready returned '$ready' (expected 200). Container log:" >&2
  docker logs "$NAME" 2>&1 | tail -40 >&2
  exit 1
fi

echo "PASS: $IMAGE answers /health/live and /health/ready with 200."
