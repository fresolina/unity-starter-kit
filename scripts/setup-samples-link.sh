#!/usr/bin/env bash
#
# Links project-demo/Assets/_Samples/<package> to packages/<package>/Samples~ for every package that has
# samples, so the demo project sees them while Unity still ignores the ~-suffixed folders inside the
# packages.
#
# The links are not committed; run this once after cloning, and again when a package gets its first
# samples. On Windows use setup-samples-link.cmd.

set -eu

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
samples_dir="$repo_root/project-demo/Assets/_Samples"

if [ ! -d "$repo_root/project-demo/Assets" ]; then
    echo "error: $repo_root/project-demo/Assets not found." >&2
    exit 1
fi

# _Samples used to be one link, to the only package.
if [ -L "$samples_dir" ]; then
    rm "$samples_dir"
fi
mkdir -p "$samples_dir"

for samples in "$repo_root"/packages/*/Samples~; do
    [ -d "$samples" ] || continue
    name="$(basename "$(dirname "$samples")")"
    link="$samples_dir/$name"
    if [ -L "$link" ]; then
        rm "$link"
    elif [ -e "$link" ]; then
        echo "error: $link is in the way and is not a link." >&2
        exit 1
    fi
    ln -s "../../../packages/$name/Samples~" "$link"
    echo "Linked project-demo/Assets/_Samples/$name -> packages/$name/Samples~"
done
