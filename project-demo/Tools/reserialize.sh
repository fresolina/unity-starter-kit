#!/usr/bin/env bash
#
# Reserializes every asset under Assets/ and every file in ProjectSettings/ by running
# ReserializeAll.RunFromCommandLine in a headless Editor of the version this project pins.
#
# Usage: Tools/reserialize.sh [extra Unity arguments...]
#   UNITY_PATH=/path/to/Unity Tools/reserialize.sh   # to point at a specific Editor binary
#
set -euo pipefail

project_path="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
version_file="$project_path/ProjectSettings/ProjectVersion.txt"

if [[ ! -f "$version_file" ]]; then
    echo "error: $version_file not found; run this from inside the Unity project." >&2
    exit 2
fi

version="$(sed -n 's/^m_EditorVersion: *//p' "$version_file" | tr -d '\r')"

if [[ -z "$version" ]]; then
    echo "error: could not read m_EditorVersion from $version_file." >&2
    exit 2
fi

candidates=(
    "$HOME/Unity/Hub/Editor/$version/Editor/Unity"
    "/opt/unity/editors/$version/Editor/Unity"
    "/opt/Unity/Hub/Editor/$version/Editor/Unity"
    "/usr/share/unity3d/Editor/Unity"
    "/Applications/Unity/Hub/Editor/$version/Unity.app/Contents/MacOS/Unity"
    "/c/Program Files/Unity/Hub/Editor/$version/Editor/Unity.exe"
    "/c/Program Files/Unity/Editor/Unity.exe"
)

unity=""

if [[ -n "${UNITY_PATH:-}" ]]; then
    unity="$UNITY_PATH"
elif command -v unity-editor >/dev/null 2>&1; then
    unity="$(command -v unity-editor)"
else
    for candidate in "${candidates[@]}"; do
        if [[ -x "$candidate" ]]; then
            unity="$candidate"
            break
        fi
    done
fi

if [[ -z "$unity" || ! -x "$unity" ]]; then
    {
        echo "error: no Unity $version Editor found. Install it through the Unity Hub, or set"
        echo "       UNITY_PATH to the Editor binary. Looked at:"
        printf '         %s\n' "${candidates[@]}"
    } >&2
    exit 2
fi

mkdir -p "$project_path/Logs"
log_file="$project_path/Logs/reserialize-$(date +%Y%m%d-%H%M%S).log"

echo "Using Unity: $unity"
echo "Project:     $project_path"
echo "Log:         $log_file"

# -logFile - streams the Editor log to stdout; tee keeps a copy under the gitignored Logs/.
# No -quit: ReserializeAll.RunFromCommandLine exits the Editor with its own status code.
status=0
"$unity" \
    -batchmode \
    -nographics \
    -projectPath "$project_path" \
    -executeMethod ReserializeAll.RunFromCommandLine \
    -logFile - \
    "$@" | tee "$log_file" || status=$?

if [[ $status -ne 0 ]]; then
    echo "error: Unity exited with status $status; see $log_file." >&2
    exit "$status"
fi

echo "Reserialization finished. Review the result with: git -C \"$project_path\" status"
