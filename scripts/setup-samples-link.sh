#!/usr/bin/env bash
#
# Links project-demo/Assets/_Samples to package/Samples~ so the demo project sees the package's
# samples while Unity still ignores the ~-suffixed folder inside the package.
#
# The link is not committed; run this once after cloning. On Windows use setup-samples-link.cmd.

set -eu

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
samples_link="$repo_root/project-demo/Assets/_Samples"
samples_target="../../package/Samples~"

if [ ! -d "$repo_root/project-demo/Assets" ]; then
    echo "error: $repo_root/project-demo/Assets not found." >&2
    exit 1
fi

if [ -e "$samples_link" ] || [ -L "$samples_link" ]; then
    rm -rf "$samples_link"
fi

ln -s "$samples_target" "$samples_link"
echo "Linked project-demo/Assets/_Samples -> $samples_target"
