#!/usr/bin/env bash
set -euo pipefail

IMAGE_TAG="${1:-haspra:smoke}"
VOL_NAME="haspra-smoke-vol-$$"
TMP_DIR="$(mktemp -d)"

cleanup() {
  rm -rf "$TMP_DIR" >/dev/null 2>&1 || true
  docker volume rm -f "$VOL_NAME" >/dev/null 2>&1 || true
}
trap cleanup EXIT

echo "==> [1/5] Verifying container non-root UID/GID (10001:10001) & minimal git"
ID_OUT="$(docker run --rm --entrypoint sh "$IMAGE_TAG" -c 'printf "%s:%s\n" "$(id -u)" "$(id -g)" && git --version')"
echo "$ID_OUT"
echo "$ID_OUT" | grep -q '^10001:10001$'
echo "$ID_OUT" | grep -q '^git version '

echo "==> [2/5] Preparing dummy Git repository (protected branch 'main') & named volume '$VOL_NAME'"
DUMMY_REPO="$TMP_DIR/repo"
mkdir -p "$DUMMY_REPO"
git -C "$DUMMY_REPO" init -b main >/dev/null
git -C "$DUMMY_REPO" config user.email "smoke@haspra.local"
git -C "$DUMMY_REPO" config user.name "Haspra Smoke"
printf 'hello-v1\n' > "$DUMMY_REPO/notes.txt"
git -C "$DUMMY_REPO" add notes.txt
git -C "$DUMMY_REPO" commit -m "init smoke repo" >/dev/null
printf 'hello-v2\n' >> "$DUMMY_REPO/notes.txt"
chmod -R a+rX "$DUMMY_REPO"

docker volume create "$VOL_NAME" >/dev/null
docker run --rm \
  -v "${VOL_NAME}:/home/haspra/.config/haspra" \
  --entrypoint sh "$IMAGE_TAG" -c 'cat <<EOF > /home/haspra/.config/haspra/config.json
{
  "workspaces": [
    {
      "alias": "dummy-repo",
      "rootPath": "/workspace",
      "policy": "AskApprove"
    }
  ]
}
EOF'

run_mcp_stdio() {
  local expected_lines="$1"
  local requests="$2"
  shift 2

  local in_fifo="$TMP_DIR/mcp_in_$$_${RANDOM}"
  local out_file="$TMP_DIR/mcp_out_$$_${RANDOM}"
  mkfifo "$in_fifo"
  : > "$out_file"

  "$@" < "$in_fifo" > "$out_file" &
  local docker_pid=$!

  exec 3> "$in_fifo"
  printf '%s\n' "$requests" >&3

  local waited=0
  while [ "$(wc -l < "$out_file" | tr -d ' ')" -lt "$expected_lines" ] && [ "$waited" -lt 200 ]; do
    if ! kill -0 "$docker_pid" 2>/dev/null; then
      break
    fi
    sleep 0.1
    waited=$((waited + 1))
  done

  exec 3>&-
  local docker_rc=0
  wait "$docker_pid" || docker_rc=$?

  cat "$out_file"
  rm -f "$in_fifo" "$out_file"
  return "$docker_rc"
}

echo "==> [3/5] Ephemeral Container #1: MCP --stdio initialize + list_workspaces + git_status_diff"
MCP_REQUESTS="$(cat <<'EOF'
{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26","capabilities":{},"clientInfo":{"name":"docker-smoke","version":"1.0.0"}}}
{"jsonrpc":"2.0","method":"notifications/initialized","params":{}}
{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"list_workspaces","arguments":{}}}
{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"git_status_diff","arguments":{"workspace":"dummy-repo","mode":"status"}}}
EOF
)"

RUN1_OUT="$(run_mcp_stdio 3 "$MCP_REQUESTS" docker run --rm -i \
  -v "${VOL_NAME}:/home/haspra/.config/haspra" \
  -v "${DUMMY_REPO}:/workspace:ro" \
  "$IMAGE_TAG")"

echo "$RUN1_OUT"
echo "$RUN1_OUT" | grep -q '"id":1'
echo "$RUN1_OUT" | grep -q '"dummy-repo"'
echo "$RUN1_OUT" | grep -q '"currentBranch":"main"'
echo "$RUN1_OUT" | grep -q '"isOnProtectedBranch":true'
echo "$RUN1_OUT" | grep -q 'notes.txt'

echo "==> [4/5] Recreated Container #2: Verifying volume persistence (config.json & haspra.db)"
PERSIST_OUT="$(docker run --rm \
  -v "${VOL_NAME}:/home/haspra/.config/haspra" \
  --entrypoint sh "$IMAGE_TAG" -c '
    set -eu
    test -f /home/haspra/.config/haspra/config.json
    test -s /home/haspra/.config/haspra/haspra.db
    DB_MODE="$(stat -c "%a" /home/haspra/.config/haspra/haspra.db)"
    echo "haspra.db mode=${DB_MODE}"
    test "$DB_MODE" = "600"
  ')"
echo "$PERSIST_OUT"

echo "==> [5/5] Recreated Container #2: Re-verifying MCP --stdio list_workspaces on persisted DB"
MCP_RECHECK="$(cat <<'EOF'
{"jsonrpc":"2.0","id":10,"method":"initialize","params":{"protocolVersion":"2025-03-26","capabilities":{},"clientInfo":{"name":"docker-smoke-recreate","version":"1.0.0"}}}
{"jsonrpc":"2.0","method":"notifications/initialized","params":{}}
{"jsonrpc":"2.0","id":11,"method":"tools/call","params":{"name":"list_workspaces","arguments":{}}}
EOF
)"

RUN2_OUT="$(run_mcp_stdio 2 "$MCP_RECHECK" docker run --rm -i \
  -v "${VOL_NAME}:/home/haspra/.config/haspra" \
  -v "${DUMMY_REPO}:/workspace:ro" \
  "$IMAGE_TAG")"

echo "$RUN2_OUT"
echo "$RUN2_OUT" | grep -q '"id":11'
echo "$RUN2_OUT" | grep -q '"dummy-repo"'
echo "$RUN2_OUT" | grep -q '"isOnProtectedBranch":true'

echo "Docker smoke test PASSED for ${IMAGE_TAG}."
