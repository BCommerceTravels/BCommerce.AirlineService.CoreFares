#!/usr/bin/env bash
#
# Fails the build when the number of SILENTLY SWALLOWED exceptions goes UP.
#
# WHY A RATCHET AND NOT A RULE. There is no built-in .NET analyzer for "empty catch", and the
# nearest one (CA1031, do not catch general exception types) matches roughly 1,305 sites across
# this platform. Switched on as an error it fails every build on day one, so it gets suppressed
# within a week and then enforces nothing. A ratchet is enforceable from today: the existing
# violations are recorded as a baseline, and the build fails only if someone ADDS one.
#
# The number is meant to go DOWN. When it does, the script says so and tells you to commit the
# lower baseline, which is what stops it drifting back up.
#
# "Empty" means the catch body contains no STATEMENT — whitespace and comments only. A comment
# explaining why an exception is ignored is still an exception nobody will ever hear about; if
# the swallow is deliberate, log it at Debug or Warning and the catch is no longer empty.
#
# Usage:  build/check-silent-catches.sh [baseline-file]
#
set -uo pipefail

BASELINE_FILE="${1:-build/silent-catches.baseline}"

# ── Count ────────────────────────────────────────────────────────────────────
# Comments are stripped before matching. Counting them as code is how a scan reports work that
# does not exist: an audit of this platform once counted 31 `throw ex` of which 23 were commented
# out. Strings are not stripped — a `//` inside a string literal could in principle truncate a
# line, which can only ever HIDE a violation, never invent one. A check that under-reports is
# recoverable; one that cries wolf gets deleted.
count_silent_catches() {
    local total=0
    while IFS= read -r -d '' file; do
        local n
        n=$(perl -0777 -ne '
            s{/\*.*?\*/}{}gs;          # block comments
            s{//[^\n]*}{}g;            # line comments
            my $c = () = /catch\s*(?:\([^)]*\))?\s*\{\s*\}/gs;
            print $c;
        ' "$file")
        total=$(( total + ${n:-0} ))
    done < <(find . -name '*.cs' \
                  -not -path '*/bin/*' \
                  -not -path '*/obj/*' \
                  -not -path '*/.git/*' \
                  -print0)
    echo "$total"
}

# ── Locate ───────────────────────────────────────────────────────────────────
# Printed on failure so the author does not have to go looking. Same comment stripping, but
# reported per file with line numbers.
list_silent_catches() {
    while IFS= read -r -d '' file; do
        perl -0777 -ne '
            my @lines = split /\n/, $_;
            s{/\*.*?\*/}{}gs;
            s{//[^\n]*}{}g;
            while (/catch\s*(?:\([^)]*\))?\s*\{\s*\}/gs) {
                my $line = 1 + substr($_, 0, pos($_)) =~ tr/\n//;
                print "  $ARGV:$line\n";
            }
        ' "$file"
    done < <(find . -name '*.cs' \
                  -not -path '*/bin/*' \
                  -not -path '*/obj/*' \
                  -not -path '*/.git/*' \
                  -print0)
}

ACTUAL=$(count_silent_catches)

if [[ ! -f "$BASELINE_FILE" ]]; then
    echo "No baseline at '$BASELINE_FILE'. Current count is $ACTUAL."
    echo "Create it with:  echo $ACTUAL > $BASELINE_FILE"
    exit 1
fi

BASELINE=$(tr -cd '0-9' < "$BASELINE_FILE")
BASELINE=${BASELINE:-0}

echo "Silently swallowed exceptions: $ACTUAL (baseline $BASELINE)"

if (( ACTUAL > BASELINE )); then
    echo ""
    echo "FAILED: $(( ACTUAL - BASELINE )) new silent catch block(s)."
    echo ""
    echo "An empty catch is the one defect that cannot be investigated: there is no log line, no"
    echo "metric and no alert, so the failure is only ever visible as the wrong outcome much later."
    echo "If ignoring it really is correct, say so in code — log at Debug or Warning — and the"
    echo "catch is no longer empty."
    echo ""
    echo "All silent catches currently in this repository:"
    list_silent_catches
    exit 1
fi

if (( ACTUAL < BASELINE )); then
    echo ""
    echo "$(( BASELINE - ACTUAL )) fewer than the baseline. Lock it in so it cannot drift back:"
    echo "  echo $ACTUAL > $BASELINE_FILE"
fi

exit 0
