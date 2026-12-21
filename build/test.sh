#!/usr/bin/env bash
# Builds once, then runs the independent groups of tests side by side.
cd "$(dirname "$0")/.." && . build/env.sh
result=$(dotnet build tests/Billing.Tests -v q 2>&1); built=$?
grep -E "error|warn|rror\(s\)" <<< "$result" | sort -u | cut -c1-260 | head -${LINES_SHOWN:-15}
[ $built = 0 ] || { echo "The build failed, so no tests were run."; exit 1; }
run() { USERPROFILE="$REAL_USERPROFILE" dotnet test tests/Billing.Tests --no-build --filter "$1" 2>&1 | grep -vE "^\s+at |Stack Trace|xUnit.net|Test run|matched|^\s*$" | cut -c1-500; }
N="FullyQualifiedName"
run "$N~InvoiceTests" & run "$N~BackupTests" & run "$N~DocumentTests|$N~ReportTests|$N~InsightTests" &
run "$N~LoadTests" &
run "$N!~LoadTests&$N!~InvoiceTests&$N!~BackupTests&$N!~DocumentTests&$N!~ReportTests&$N!~InsightTests" & wait
