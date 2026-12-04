#!/bin/sh
set -eu

ollama serve &
server_pid=$!

terminate_server() {
    kill "$server_pid" 2>/dev/null || true
}
trap terminate_server TERM INT

until ollama list >/dev/null 2>&1; do
    if ! kill -0 "$server_pid" 2>/dev/null; then
        wait "$server_pid"
        exit $?
    fi
    sleep 2
done

if ! ollama list | awk 'NR > 1 { print $1 }' | grep -Fxq "$OLLAMA_MODEL"; then
    ollama pull "$OLLAMA_MODEL"
fi

wait "$server_pid"
