#!/usr/bin/env bash

# Writes each release's section of CHANGELOG.md into its build folder as .changelog.html, for the
# index page to show. Every versions/X.Y.Z folder whose section is in this checkout's CHANGELOG.md
# gets one, so releases published before this script existed are filled in too; a folder whose
# section is missing (a build from an older ref) keeps the file it already has.
#
# The source repository is private, so the issue and commit links release-please adds would lead
# nowhere for a player: they are dropped, and any other link is reduced to its text.

set -eu

changelog="${CHANGELOG_PATH:-$PROJECT_PATH/CHANGELOG.md}"
if [ ! -f "$changelog" ]; then
    echo "No $changelog; skipping release notes." >&2
    exit 0
fi

html_escape() {
    sed -e 's/&/\&amp;/g' -e 's/</\&lt;/g' -e 's/>/\&gt;/g' -e 's/"/\&quot;/g' -e "s/'/\&#39;/g"
}

# Prints the lines under the version's heading, up to the next release heading. release-please writes
# "## [<version>](compare link) (date)", but "## <version> (date)" for the first release, which has
# nothing to compare with. Carriage returns are dropped, for a CHANGELOG.md checked out with CRLF.
extract_section() {
    tr -d '\r' < "$changelog" | awk -v version="$1" '
        /^## / {
            if (found) exit
            if (index($0, "## [" version "]") == 1 || index($0, "## " version " ") == 1 || $0 == "## " version) found = 1
            next
        }
        found
    '
}

# Turns the section's "### Heading" and "* item" lines into HTML.
section_to_html() {
    html_escape \
        | sed -E \
            -e 's/ \(\[[^]]*\]\([^)]*\)\)//g' \
            -e 's/\[([^]]*)\]\([^)]*\)/\1/g' \
            -e 's/\*\*([^*]+)\*\*/<strong>\1<\/strong>/g' \
        | awk '
            /^### / { if (open) print "</ul>"; open = 0; print "<h3>" substr($0, 5) "</h3>"; next }
            /^[*-] / { if (!open) print "<ul>"; open = 1; print "<li>" substr($0, 3) "</li>"; next }
            END { if (open) print "</ul>" }
        '
}

for dir in "$SITE_PATH"/versions/*/; do
    [ -d "$dir" ] || continue
    folder="$(basename "$dir")"
    # Tags are bare versions here (include-v-in-tag is off); a v prefix is accepted too.
    version="${folder#v}"
    printf '%s' "$version" | grep -Eq '^[0-9]+\.[0-9]+\.[0-9]+$' || continue

    section="$(extract_section "$version")"
    if [ -z "$(printf '%s' "$section" | tr -d '[:space:]')" ]; then
        continue
    fi
    printf '%s\n' "$section" | section_to_html > "$dir/.changelog.html"
done
