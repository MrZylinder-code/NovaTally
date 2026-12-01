#!/usr/bin/env bash
# Stop-Check NovaTally: Syntax + Tests, sobald sich Code geändert hat.
IGNORE='\.md$|^docs/|^\.github/'
checks() {
  step syntax python3 -m compileall -q NovaTally.pyw novatally tests tools
  step tests python3 -m unittest discover -s tests -q
}

# ---- ab hier in allen Repos gleich ----------------------------------------
# Läuft als Stop-Hook. Hat sich der Code seit der letzten Prüfung geändert,
# laufen die Prüfungen oben. Rot → Exit 2: Claude bekommt die Ausgabe und
# arbeitet weiter. Unverändert → sofort Exit 0 (normale Fragen bremst das nicht).
# Für diesen Klon abschalten: touch "$(git rev-parse --git-dir)/claude-stop-check.off"
set -uo pipefail
cat >/dev/null
cd "${CLAUDE_PROJECT_DIR:-$(dirname "$0")/../..}" || exit 0
gitdir=$(git rev-parse --absolute-git-dir 2>/dev/null) || exit 0
[ -e "$gitdir/claude-stop-check.off" ] && exit 0
state="$gitdir/claude-stop-check"
log="$gitdir/claude-stop-check.log"

fingerprint() {
  { git rev-parse HEAD; git diff HEAD; git ls-files -o --exclude-standard -z | xargs -0 -r sha1sum; } 2>/dev/null \
    | sha1sum | cut -d' ' -f1
}
remember() { printf '%s %s\n' "$(fingerprint)" "$(git rev-parse HEAD 2>/dev/null)" >"$state"; }

now=$(fingerprint)
last_fp=""; last_head=""
[ -f "$state" ] && read -r last_fp last_head <"$state"
[ "$now" = "$last_fp" ] && exit 0

base=${last_head:-HEAD}
git cat-file -e "$base^{commit}" 2>/dev/null || base=HEAD
changed=$({ git diff --name-only "$base"; git ls-files -o --exclude-standard; } 2>/dev/null | sort -u | grep -vE "$IGNORE" || true)

failed=""
step() {
  local name=$1; shift
  [ -n "$failed" ] && return 1
  printf '\n### %s: %s\n' "$name" "$*" >>"$log"
  "$@" >>"$log" 2>&1 || { failed=$name; return 1; }
}

: >"$log"
[ -n "$changed" ] && checks "$changed"
remember

if [ -n "$failed" ]; then
  {
    echo "Stop-Check rot ($failed). Behebe das, bevor du fertig meldest. Letzte Zeilen:"
    tail -n 60 "$log"
    echo "(volles Protokoll: $log)"
  } >&2
  exit 2
fi
exit 0
