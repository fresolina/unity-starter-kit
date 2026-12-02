#!/usr/bin/env bash

# Copies the WebGL build into the Pages site under $PUBLISH_PATH and latest/, writes the release notes
# of every release build, then re-renders the index.

set -eu

resolve_build_output_path() {
    local candidate
    local nested_candidate

    for candidate in \
        "${BUILD_OUTPUT_PATH:-}" \
        "$PROJECT_PATH/build/WebGL" \
        "build/WebGL"
    do
        if [ -n "$candidate" ] && [ -d "$candidate" ]; then
            if [ -f "$candidate/index.html" ]; then
                printf '%s\n' "$candidate"
                return 0
            fi

            nested_candidate="$candidate/WebGL"
            if [ -f "$nested_candidate/index.html" ]; then
                printf '%s\n' "$nested_candidate"
                return 0
            fi
        fi
    done

    echo "Could not find a WebGL build output directory." >&2
    echo "Checked: '$PROJECT_PATH/build/WebGL', '$PROJECT_PATH/build/WebGL/WebGL', 'build/WebGL', and 'build/WebGL/WebGL'." >&2
    return 1
}

BUILD_OUTPUT_PATH="$(resolve_build_output_path)"

mkdir -p "$SITE_PATH"
rm -rf "$SITE_PATH/.git"
mkdir -p "$SITE_PATH/$PUBLISH_PATH"
mkdir -p "$SITE_PATH/versions"

rsync -a --delete "$BUILD_OUTPUT_PATH/" "$SITE_PATH/$PUBLISH_PATH/"
rsync -a --delete "$BUILD_OUTPUT_PATH/" "$SITE_PATH/latest/"

if [ -n "${VERSION_LABEL_FILE:-}" ] && [ -f "$VERSION_LABEL_FILE" ]; then
    cp "$VERSION_LABEL_FILE" "$SITE_PATH/$PUBLISH_PATH/.version-label"
fi

bash .github/scripts/write-pages-changelogs.sh
bash .github/scripts/render-pages-index.sh
