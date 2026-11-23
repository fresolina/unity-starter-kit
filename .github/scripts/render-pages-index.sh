#!/usr/bin/env bash

# Writes the Pages index: a button to the latest build and every published build, newest first, each
# with its release notes (.changelog.html, from write-pages-changelogs.sh) when it has them.

set -eu

html_escape() {
    sed -e 's/&/\&amp;/g' -e 's/</\&lt;/g' -e 's/>/\&gt;/g' -e 's/"/\&quot;/g' -e "s/'/\&#39;/g"
}

# The workflow resolves SITE_TITLE from the repository name, or from the SITE_TITLE repository
# variable; the fallback keeps the script runnable on its own.
site_title="$(printf '%s' "${SITE_TITLE:-WebGL}" | html_escape)"

mkdir -p "$SITE_PATH"
rm -rf "$SITE_PATH/.git"
mkdir -p "$SITE_PATH/versions"
touch "$SITE_PATH/.nojekyll"

# Folder names start with the merge date, so a reverse version sort lists the newest first.
mapfile -t versions < <(find "$SITE_PATH/versions" -mindepth 1 -maxdepth 1 -type d -printf '%f\n' | sort -rV)

{
    echo '<!doctype html>'
    echo '<html lang="en">'
    echo '<head>'
    echo '  <meta charset="utf-8">'
    echo '  <meta name="viewport" content="width=device-width, initial-scale=1">'
    echo "  <title>${site_title} WebGL Builds</title>"
    echo '  <style>'
    echo '    :root { color-scheme: dark; }'
    echo '    body { margin: 0; font-family: "Segoe UI", Roboto, Helvetica, Arial, sans-serif; background: linear-gradient(180deg, #11151f 0%, #1c2233 100%); color: #eef1f6; }'
    echo '    main { max-width: 760px; margin: 0 auto; padding: 48px 24px 80px; }'
    echo '    h1 { font-size: 2.5rem; margin: 0 0 12px; color: #e8b04b; letter-spacing: 0.04em; }'
    echo '    h2 { margin-top: 0; }'
    echo '    p { font-size: 1.05rem; line-height: 1.6; max-width: 60ch; color: #97a0af; }'
    echo '    .card { margin-top: 28px; padding: 24px; border-radius: 14px; background: rgba(30, 36, 50, 0.9); border: 1px solid rgba(255, 255, 255, 0.08); }'
    echo '    .latest { display: inline-block; margin: 8px 0 24px; padding: 12px 20px; border-radius: 8px; background: #e8b04b; color: #1c1406; font-weight: 700; text-decoration: none; }'
    echo '    ul { list-style: none; padding: 0; margin: 0; }'
    echo '    a.version-link { color: #86aeff; text-decoration: none; font-weight: 600; }'
    echo '    a.version-link:hover { text-decoration: underline; }'
    echo '    li + li { margin-top: 20px; }'
    echo '    details { margin-top: 6px; }'
    echo '    summary { cursor: pointer; color: #97a0af; font-size: 0.95rem; }'
    echo '    .notes { padding: 4px 0 0 18px; color: #c9d0dc; font-size: 0.95rem; line-height: 1.5; }'
    echo '    .notes h3 { margin: 12px 0 4px; font-size: 0.8rem; text-transform: uppercase; letter-spacing: 0.08em; color: #e8b04b; }'
    echo '    .notes ul { list-style: disc; padding-left: 20px; }'
    echo '    .notes li + li { margin-top: 2px; }'
    echo '  </style>'
    echo '</head>'
    echo '<body>'
    echo '  <main>'
    echo "    <h1>${site_title}</h1>"
    echo '    <p>WebGL builds of the game. A new build is published for every release; each one keeps its own link, and the button below always opens the newest.</p>'
    if [ -d "$SITE_PATH/latest" ]; then
        echo '    <a class="latest" href="latest/">Play the latest build</a>'
    fi
    echo '    <section class="card">'
    echo '      <h2>Builds</h2>'
    echo '      <ul>'
    for version in "${versions[@]}"; do
        label="$version"
        if [ -f "$SITE_PATH/versions/$version/.version-label" ]; then
            label="$(head -n 1 "$SITE_PATH/versions/$version/.version-label")"
        fi
        safe_label="$(printf '%s' "$label" | html_escape)"
        echo "        <li><a class=\"version-link\" href=\"versions/${version}/\">${safe_label}</a>"
        notes="$SITE_PATH/versions/$version/.changelog.html"
        if [ -f "$notes" ]; then
            # Only the newest release's notes start open.
            open=""
            if [ -z "${notes_shown:-}" ]; then
                open=" open"
                notes_shown=1
            fi
            echo "          <details${open}><summary>What's new</summary><div class=\"notes\">"
            cat "$notes"
            echo '          </div></details>'
        fi
        echo '        </li>'
    done
    echo '      </ul>'
    echo '    </section>'
    echo '  </main>'
    echo '</body>'
    echo '</html>'
} > "$SITE_PATH/index.html"
