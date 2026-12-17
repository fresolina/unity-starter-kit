#!/usr/bin/env bash
# Measures Procedural Materials on two commits in one session and prints a performance log entry for
# Docs/procedural-materials/performance.md: the current commit, the commit before, and the current one again, one after the
# other, because the GPU's clock drifts up to twice over a session. Run it from a Git Bash with the Editor open on
# project-demo, with no unsaved scene changes and a clean working tree:
#
#   scripts/compare-cost.sh <before-commit> ["<title of the entry>"]
#
# It checks out each commit in turn (detached), lets the Editor recompile, runs scripts/TextureCost.cs in an empty scene,
# and returns to the branch and the scene that were open. The cases are the ones the package has had since the commit
# before, so a type added by the change is not compared.
# Reference rows: URP Lit, which the package does not touch, and Red Brick.
set -euo pipefail

# Checking out the commit before changes or removes this file while bash reads it: run a copy.
if [ -z "${COMPARE_COST_COPY:-}" ]; then
  copy=$(mktemp); cp "$0" "$copy"
  COMPARE_COST_COPY=1 COMPARE_COST_ROOT=$(git rev-parse --show-toplevel) exec bash "$copy" "$@"
fi

before_ref=${1:?usage: compare-cost.sh <before-commit> [title]}
title=${2:-what changed}
root=${COMPARE_COST_ROOT:-$(git rev-parse --show-toplevel)}
cd "$root"
script_source="$root/scripts/TextureCost.cs"

[ -z "$(git status --porcelain)" ] || { echo "the working tree is not clean" >&2; exit 1; }
start=$(git symbolic-ref --short -q HEAD || git rev-parse HEAD)
after=$(git rev-parse --short HEAD)
before=$(git rev-parse --short "$before_ref")

gen='["Red Brick","Moss","Cellar Stone"'
frame='["URP Lit","Red Brick","Red Brick baked","Cellar Stone","Moss"'
# Cases of a type the change adds, as quoted names: EXTRA_GEN='"Hearth Ash"' EXTRA_FRAME='"Hearth Ash","Hearth Ash baked"'.
gen="$gen${EXTRA_GEN:+,$EXTRA_GEN}]"; frame="$frame${EXTRA_FRAME:+,$EXTRA_FRAME}]"
args="[$gen, $frame, 9, 15]"

ready() {
  for _ in $(seq 1 120); do
    unity command "script eval" --code 'return "READY";' 2>/dev/null | grep -q READY && return 0
    sleep 3
  done
  echo "the Editor is not ready" >&2; return 1
}
sync_editor() {
  ready
  unity command "script eval" --code 'UnityEditor.AssetDatabase.Refresh(); return "ok";' >/dev/null 2>&1
  sleep 3; ready
  unity command "script recompile" >/dev/null 2>&1 || true
  for _ in $(seq 1 120); do
    s=$(unity command "script recompile_status" 2>&1 || true)
    echo "$s" | grep -qE 'status: (completed|up_to_date|idle)|failed: true|compilationFailed: true' && break
    sleep 3
  done
  echo "$s" | grep -qE 'compilationFailed: true|failed: true' && { echo "compilation failed at $(git rev-parse --short HEAD)" >&2; return 1; }
  ready
}

dirty=$(unity command "script eval" --code 'var d = false; for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++) d |= UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty; return d ? "DIRTY" : "CLEAN";' 2>&1)
echo "$dirty" | grep -q CLEAN || { echo "a scene has unsaved changes" >&2; exit 1; }
scene=$(unity command "script eval" --code 'return UnityEngine.SceneManagement.SceneManager.GetActiveScene().path;' 2>&1 | grep -E "\.unity" | head -1 | tr -d ' \r' || true)

out=$(mktemp -d)
# A copy, since checking out the commit before replaces the one in scripts/.
script="$out/TextureCost.cs"; cp "$script_source" "$script"
restore() {
  git checkout -q "$start" 2>/dev/null || true
  sync_editor || true
  if [ -n "$scene" ]; then
    unity command "script eval" --code "UnityEditor.SceneManagement.EditorSceneManager.OpenScene(\"$scene\"); return \"ok\";" >/dev/null 2>&1 || true
  fi
}
trap restore EXIT

run() {  # label commit
  git checkout -q --detach "$2"
  sync_editor
  unity command "script eval" --code 'UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene); return "empty";' >/dev/null 2>&1
  unity command "script run" --file "$script" --entry TextureCost.Run --args "$args" --timeout 1800 2>&1 \
    | grep -o '@@.*' | tr -d '\r' > "$out/$1.txt"
  [ -s "$out/$1.txt" ] || { echo "no result for $1 at $2" >&2; exit 1; }
  echo "measured $1 ($2)" >&2
}

run after1 "$after"
run before "$before"
run after2 "$after"

setup=$(grep '^@@setup' "$out/after1.txt" | head -1 | cut -d'|' -f2-)
echo "## $(date +%Y-%m-%d) $(date +%H:%M): $title"
echo
echo "$setup, $(date +%Y-%m-%d), with \`scripts/compare-cost.sh\` (\`scripts/TextureCost.cs\`). Commits: after \`$after\`, before \`$before\`,"
echo "run in the order after, before, after again."
echo
echo "Method: *frame* is 4 and 24 wall-filling layers of the material, drawn back to front into 1920 x 1080: the time of"
echo "\`Camera.Render\` and a one pixel readback, the difference divided by 20, median of 15 rounds, cases in random order."
echo "*Generating* is a type's baked textures all at once to a one pixel readback, best / median of 9 rounds."
echo

table() {  # kind, header, column of the number (3 = frame median / gen best), second number column or 0
  kind=$1; head=$2; second=$3
  echo "| $head | $after | $before | $after again |"
  echo "| --- | --- | --- | --- |"
  grep "^@@$kind|" "$out/after1.txt" | cut -d'|' -f2 | while read -r name; do
    cell() { grep "^@@$kind|$name|" "$out/$1.txt" | head -1 | awk -F'|' -v s="$second" '{ if (s) printf "%.0f / %.0f", $3, $4; else printf "%.2f", $3 }'; }
    echo "| $name | $(cell after1) | $(cell before) | $(cell after2) |"
  done
  echo
}
echo "Frame, ms a screen:"; echo
table frame "case" 0
echo "Generating, ms (best / median):"; echo
table gen "type" 1

# The verdict is for a person: the reference row sets the noise.
ref1=$(grep '^@@frame|URP Lit|' "$out/after1.txt" | cut -d'|' -f3); ref0=$(grep '^@@frame|URP Lit|' "$out/before.txt" | cut -d'|' -f3)
awk -v a="$ref1" -v b="$ref0" 'BEGIN { printf "Drift in this session, from URP Lit, which the package does not touch: %+.0f %%. Verdict: (write it: a regression is a change beyond that and beyond the spread of the rounds).\n\nNot measured: Quest, the web.\n", (a / b - 1) * 100 }'
