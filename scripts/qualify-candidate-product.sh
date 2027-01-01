#!/usr/bin/env bash
# Linux CI/local diagnostic only. Actual app and Vite use isolated loopback
# ports, fresh invented queue state, no configured roots or media execution.
set -euo pipefail
ulimit -c 0
cd "$(dirname "$0")/.."
repo="$PWD"
mode="${1:-browser}"
[[ "$mode" == browser || "$mode" == api-only ]] || { echo 'Usage: qualify-candidate-product.sh [browser|api-only]' >&2; exit 2; }
[[ "$#" -le 1 ]] || exit 2
# Never reuse an existing listener. The standard Vite development proxy has
# fixed loopback ports; no configurable external URL is accepted here.
python3 - <<'PY'
import socket
for port in (5080,5173):
    with socket.socket() as sock: sock.bind(('127.0.0.1',port))
PY
scratch_root="${RUNNER_TEMP:-/tmp}"
[[ -d "$scratch_root" ]] || exit 2
umask 077
run_parent="$(mktemp -d "$scratch_root/library-candidate-product-run-XXXXXXXX")"
# These directories are intentionally retained only as generated qualification
# evidence. Artifacts contain logs/screenshots, not databases or private paths.
evidence="$run_parent/evidence"
mkdir "$evidence"
echo "EVIDENCE_DIR=$evidence"
if [[ -n "${GITHUB_OUTPUT:-}" ]]; then printf 'evidence=%s\n' "$evidence" >> "$GITHUB_OUTPUT"; fi
fresh_parent() {
    local name
    name="$(python3 -c 'import uuid; print(uuid.uuid4().hex)')"
    local path="$run_parent/library-candidate-product-qualification-$name"
    mkdir "$path"
    printf '%s\n' "$path"
}
# Refuse ambient app settings: the qualification uses only explicitly declared
# inventoried configuration and an isolated catalog. Preserve SDK/cache/PATH.
while IFS='=' read -r name _; do
    case "$name" in Library__*|LIBRARY_*|ASPNETCORE_ENVIRONMENT|DOTNET_ENVIRONMENT|ASPNETCORE_URLS) unset "$name";; esac
done < <(env)
export DOTNET_GENERATE_ASPNET_CERTIFICATE=false DOTNET_CLI_TELEMETRY_OPTOUT=1
DOTNET="${DOTNET:-dotnet}"
api_pid='' vite_pid=''
stop() {
    local pid
    for pid in "$api_pid" "$vite_pid"; do
        [[ -z "$pid" ]] || kill -TERM -- "-$pid" 2>/dev/null || true
    done
    for pid in "$api_pid" "$vite_pid"; do
        [[ -z "$pid" ]] || wait "$pid" 2>/dev/null || true
    done
    api_pid='' vite_pid=''
}
trap stop EXIT
trap 'exit 130' INT TERM
launch_api() {
    local label="$1" environment="$2" fixture="$3" parent="$4"
    ASPNETCORE_ENVIRONMENT="$environment" Library__CandidateQueueFixture="$fixture" Library__DataPath="$parent/catalog" Library__ExecutionBackend=windows-worker \
        setsid "$DOTNET" run --project "$repo/server/Library.Api" -c Release --no-build --no-launch-profile --urls http://127.0.0.1:5080 > "$evidence/$label-api.log" 2>&1 &
    api_pid=$!
}
wait_api() {
    local i
    for i in $(seq 1 100); do
        kill -0 "$api_pid" 2>/dev/null || { echo 'Actual app stopped before readiness' >&2; return 1; }
        if curl --silent --fail --max-time 1 http://127.0.0.1:5080/api/health >/dev/null; then return 0; fi
        sleep .25
    done
    echo 'Actual app did not start in time' >&2; return 1
}
launch_vite() {
    setsid npm --prefix "$repo/client" run dev > "$evidence/$1-vite.log" 2>&1 &
    vite_pid=$!
    local i
    for i in $(seq 1 100); do
        kill -0 "$vite_pid" 2>/dev/null || { echo 'Vite stopped before readiness' >&2; return 1; }
        if curl --silent --fail --max-time 1 http://127.0.0.1:5173/ >/dev/null; then return 0; fi
        sleep .25
    done
    echo 'Vite did not start in time' >&2; return 1
}
# A true fixture flag outside its dedicated environment must refuse startup,
# even with a valid fresh scratch path. Do not treat timeouts as a refusal.
bad_parent="$(fresh_parent)"
launch_api wrong-environment Production true "$bad_parent"
for i in $(seq 1 100); do
    kill -0 "$api_pid" 2>/dev/null || break
    sleep .25
done
if kill -0 "$api_pid" 2>/dev/null; then echo 'Fixture unexpectedly accepted outside qualification environment' >&2; exit 1; fi
set +e; wait "$api_pid"; status=$?; set -e
api_pid=''
[[ "$status" -ne 0 ]] || { echo 'Invalid fixture startup returned success' >&2; exit 1; }
# A generic process failure cannot prove the intended gate. Check exact
# fixture-specific diagnostic, and then require successful normal startup.
grep -Ei 'candidate.*qualification|qualification.*candidate' "$evidence/wrong-environment-api.log" >/dev/null
for label in disabled enabled; do
    parent="$(fresh_parent)"
    if [[ "$label" == enabled ]]; then launch_api "$label" CandidateQualification true "$parent"; else launch_api "$label" Production false "$parent"; fi
    wait_api
    launch_vite "$label"
    args=(candidate-product.spec.ts --output "$evidence/$label-browser-results")
    [[ "$mode" != api-only ]] || args+=(--grep 'actual product API')
    LIBRARY_CANDIDATE_PRODUCT_QUALIFICATION="$label" LIBRARY_BASE_URL=http://127.0.0.1:5173 \
        npm --prefix "$repo/client" run test:e2e -- "${args[@]}" | tee "$evidence/$label-results.log"
    if [[ "$label" == enabled ]]; then
        [[ -f "$parent/candidate-queue.sqlite" ]] || { echo 'Expected actual durable fixture queue missing' >&2; exit 1; }
    else
        [[ ! -e "$parent/candidate-queue.sqlite" ]] || { echo 'Disabled app created a candidate queue' >&2; exit 1; }
    fi
    stop
done
printf 'mode=%s\nbrowser=%s\n' "$mode" "$([[ "$mode" == browser ]] && echo true || echo false)" > "$evidence/qualification-mode.txt"
