#!/usr/bin/env bash
# Run from the folder containing the Linux Mars executable.
set -eu
app=./GammonX.Mars.Training
if [[ ! -x "$app" ]]; then
    echo "Run this script from the directory containing $app." >&2
    exit 1
fi

logdir=$(mktemp -d "$HOME/mars-crash.XXXXXXXX")
printf 'Private diagnostics directory: %s\n' "$logdir"
export DOTNET_DbgEnableMiniDump=1
# The Linux single-file publish supports full dumps. Requesting a JSON crash
# report aborts createdump before it writes the dump.
export DOTNET_DbgMiniDumpType=4
export DOTNET_DbgMiniDumpName="$logdir/mars-%p-%t.dmp"
unset DOTNET_EnableCrashReport DOTNET_EnableCrashReportOnly
unset COMPlus_EnableCrashReport COMPlus_EnableCrashReportOnly
export DOTNET_CreateDumpDiagnostics=1
export DOTNET_CreateDumpLogToFile="$logdir/createdump.log"

pid=$$
cg=$(awk -F: '$1=="0" { print $3; exit }' /proc/self/cgroup 2>/dev/null || true)
memdir="/sys/fs/cgroup$cg"
{
    date -u
    uname -smr
    sha256sum "$app"
    printf 'PID %s\n' "$pid"
    if [[ -r /proc/sys/kernel/yama/ptrace_scope ]]; then
        printf 'ptrace_scope '
        cat /proc/sys/kernel/yama/ptrace_scope
    fi
    if [[ -r "$memdir/memory.max" ]]; then
        printf 'cgroup memory.max '
        cat "$memdir/memory.max"
    fi
} > "$logdir/host.txt"

# exec retains the PID and foreground terminal, including the app's Ctrl+C handling.
(
    set +e
    while [[ -r "/proc/$pid/status" ]]; do
        date -u +%FT%TZ
        awk '/^(VmRSS|VmHWM|RssAnon|RssFile|VmSwap|Threads):/' "/proc/$pid/status" || break
        awk '/^(MemAvailable|SwapFree):/' /proc/meminfo
        if [[ -r "$memdir/memory.current" ]]; then
            printf 'cgroup bytes '
            cat "$memdir/memory.current"
            cat "$memdir/memory.events"
        fi
        sleep 30
    done
    if [[ -r "$memdir/memory.events" ]]; then
        date -u +%FT%TZ
        cat "$memdir/memory.events"
    fi
) </dev/null >> "$logdir/memory.log" 2>&1 &
exec "$app" > >(tee "$logdir/stdout.log") 2> >(tee "$logdir/stderr.log" >&2)
