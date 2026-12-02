#!/usr/bin/env bash
# Stop-Check NovaTally: Syntax + Tests, sobald sich Code geändert hat.
IGNORE='\.md$|^docs/|^\.github/'
checks() {
  step syntax python3 -m compileall -q NovaTally.pyw novatally tests tools
  step tests python3 -m unittest discover -s tests -q
  # C# (NovaTally 2.0): nur mit lokalem .NET-SDK in ~/.dotnet und nur, wenn sich etwas unter dotnet/ geändert hat –
  # Klone ohne SDK bleiben so grün.
  if [ -x "$HOME/.dotnet/dotnet" ] && grep -q '^dotnet/' <<<"$1"; then
    export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
    step dotnet-build "$HOME/.dotnet/dotnet" build dotnet/NovaTally.sln -m:2 -v q
    step dotnet-test "$HOME/.dotnet/dotnet" test dotnet/NovaTally.sln --no-build -v q
  fi
}

# ---- ab hier in allen Repos gleich ----------------------------------------
# Läuft als Stop-Hook. Hat sich der Code seit dem letzten grünen Stand geändert,
# laufen die Prüfungen oben. Rot → Exit 2: Claude bekommt die Ausgabe und
# arbeitet weiter. Der rote Stand bleibt gespeichert: Jeder weitere Stop prüft
# neu (auch ohne Änderung, z. B. nach wackligem Test), bis es grün ist. Nach MAX_ROT
# roten Stops in Folge lässt der Hook durch und meldet das dem User
# (Schutz gegen Endlosschleifen). Unverändert grün → sofort Exit 0.
# Ohne gespeicherten Stand ist die Basis der Abzweig von main bzw. der letzte
# gepushte Commit, damit auch schon committete Änderungen geprüft werden.
# Für diesen Klon abschalten: touch "$(git rev-parse --git-dir)/claude-stop-check.off"
set -uo pipefail
MAX_ROT=5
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
# Zustand: <fingerprint> <letzter grüner Commit> <ok|rot|aufgegeben> <rote Stops in Folge> <Prüfung>
speichern() { printf '%s %s %s %s %s\n' "$(fingerprint)" "$1" "$2" "$3" "${4:--}" >"$state"; }

rot() {  # $1 = Prüfung, $2 = rote Stops in Folge
  if [ "$2" -gt "$MAX_ROT" ]; then
    speichern "$base" aufgegeben "$2" "$1"
    printf '{"systemMessage": "Stop-Check %s: %s nach %s Versuchen weiter rot, Claude darf trotzdem aufhören. Protokoll: %s"}\n' \
      "$(basename "$(git rev-parse --show-toplevel)")" "$1" "$MAX_ROT" "$log"
    exit 0
  fi
  speichern "$base" rot "$2" "$1"
  {
    echo "Stop-Check rot ($1, Versuch $2/$MAX_ROT). Behebe das, bevor du fertig meldest. Letzte Zeilen:"
    tail -n 60 "$log"
    echo "(volles Protokoll: $log)"
  } >&2
  exit 2
}

last_fp=""; base=""; status=ok; zahl=0; name=-
[ -f "$state" ] && read -r last_fp base status zahl name <"$state"
status=${status:-ok}; zahl=${zahl:-0}; name=${name:--}

if [ -z "$base" ] || ! git cat-file -e "$base^{commit}" 2>/dev/null; then
  base=""
  for b in main master; do
    git rev-parse -q --verify "$b^{commit}" >/dev/null || continue
    mb=$(git merge-base HEAD "$b" 2>/dev/null) && [ "$mb" != "$(git rev-parse HEAD)" ] && base=$mb
    break
  done
  [ -z "$base" ] && base=$(git merge-base HEAD '@{upstream}' 2>/dev/null)
  [ -z "$base" ] && base=$(git rev-parse HEAD 2>/dev/null)
  [ -z "$base" ] && exit 0
fi

[ "$(fingerprint)" = "$last_fp" ] && [ "$status" != rot ] && exit 0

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

if [ -n "$failed" ]; then
  [ "$status" != rot ] && zahl=0
  rot "$failed" $((zahl + 1))
fi
speichern "$(git rev-parse HEAD)" ok 0
exit 0
