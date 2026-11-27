#!/usr/bin/env bash
#
# Links the packages' samples into the demo project, so it sees them while Unity still ignores the ~-suffixed
# folders inside the packages:
#   project-demo/Assets/_Samples          -> package/Samples~           (Simple GI)
#   project-demo/Assets/_SamplesRadiosity -> radiosity/package/Samples~ (Precomputed Radiosity)
#   project-demo/Assets/_SamplesTracedGi  -> traced-surface-gi/package/Samples~ (Traced Surface GI)
#
# The links are not committed; run this once after cloning. On Windows use setup-samples-link.cmd.

set -eu

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

if [ ! -d "$repo_root/project-demo/Assets" ]; then
    echo "error: $repo_root/project-demo/Assets not found." >&2
    exit 1
fi

link() {
    local name="$1" target="$2"
    local path="$repo_root/project-demo/Assets/$name"
    if [ -e "$path" ] || [ -L "$path" ]; then
        rm -rf "$path"
    fi
    ln -s "$target" "$path"
    echo "Linked project-demo/Assets/$name -> $target"
}

link _Samples "../../package/Samples~"
link _SamplesRadiosity "../../radiosity/package/Samples~"
link _SamplesTracedGi "../../traced-surface-gi/package/Samples~"
