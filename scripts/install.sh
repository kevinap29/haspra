#!/usr/bin/env bash
set -euo pipefail

VERSION="${HASPRA_VERSION:-latest}"
REPO="${HASPRA_REPO:-kevinap29/haspra}"
if [ -n "${HASPRA_INSTALL_DIR:-}" ]; then
    INSTALL_DIR="$HASPRA_INSTALL_DIR"
elif [ "$(id -u)" -eq 0 ]; then
    INSTALL_DIR="/usr/local/bin"
else
    INSTALL_DIR="$HOME/.local/bin"
fi

resolve_github_token() {
    local candidate
    for candidate in "${HASPRA_GITHUB_TOKEN:-}" "${GITHUB_TOKEN:-}" "${GH_TOKEN:-}"; do
        if [ -z "$candidate" ]; then
            continue
        fi

        local raw_len sanitized_len
        raw_len="$(printf '%s' "$candidate" | wc -c)"
        sanitized_len="$(printf '%s' "$candidate" | LC_ALL=C tr -d '[:cntrl:]' | wc -c)"
        if [ "$sanitized_len" -ne "$raw_len" ]; then
            echo "Error: GitHub token contains invalid control characters." >&2
            return 1
        fi

        # Trim leading and trailing spaces without echoing token
        local trimmed="$candidate"
        trimmed="${trimmed#"${trimmed%%[! ]*}"}"
        trimmed="${trimmed%"${trimmed##*[! ]}"}"
        if [ -z "$trimmed" ]; then
            continue
        fi

        local invalid_chars
        invalid_chars="$(printf '%s' "$trimmed" | LC_ALL=C tr -d '[:graph:]')"
        if [ -n "$invalid_chars" ]; then
            echo "Error: GitHub token contains invalid whitespace or non-ASCII characters." >&2
            return 1
        fi

        printf '%s' "$trimmed"
        return 0
    done

    printf ''
}

escape_curl_config_value() {
    local val="$1"
    local bs='\' dq='"'
    val="${val//"$bs"/$bs$bs}"
    val="${val//"$dq"/$bs$dq}"
    printf '%s' "$val"
}

validate_https_host() {
    local url="$1"
    local mode="$2"

    case "$url" in
        https://*)
            ;;
        *)
            echo "Error: Untrusted URL scheme (HTTPS required): $url" >&2
            return 1
            ;;
    esac

    local rest="${url#https://}"
    local authority="${rest%%/*}"
    case "$authority" in
        ""|*@*|*:*)
            echo "Error: Untrusted URL authority: $url" >&2
            return 1
            ;;
    esac

    local host_lower
    host_lower="$(printf '%s' "$authority" | tr '[:upper:]' '[:lower:]')"
    case "${mode}:${host_lower}" in
        github:github.com|github:api.github.com|github:objects.githubusercontent.com|github:release-assets.githubusercontent.com)
            return 0
            ;;
        cdn:github.com|cdn:objects.githubusercontent.com|cdn:release-assets.githubusercontent.com)
            return 0
            ;;
        *)
            echo "Error: Untrusted download host '$authority' for URL: $url" >&2
            return 1
            ;;
    esac
}

validate_github_url() {
    validate_https_host "$1" "github"
}

validate_cdn_url() {
    validate_https_host "$1" "cdn"
}

extract_release_fields() {
    local json_file="$1"
    local archive_name="$2"
    local sums_name="$3"

    if command -v python3 >/dev/null 2>&1; then
        python3 - "$json_file" "$archive_name" "$sums_name" <<'PY'
import json
import sys

with open(sys.argv[1], "r", encoding="utf-8") as f:
    data = json.load(f)

archive_name = sys.argv[2]
sums_name = sys.argv[3]
tag_name = data.get("tag_name") or ""
assets = data.get("assets") or []

def find_asset(target):
    for item in assets:
        if isinstance(item, dict) and item.get("name") == target:
            return (item.get("url") or "", item.get("browser_download_url") or "")
    return ("", "")

a_url, a_burl = find_asset(archive_name)
s_url, s_burl = find_asset(sums_name)

print(tag_name)
print(a_url)
print(a_burl)
print(s_url)
print(s_burl)
PY
        return 0
    fi

    if command -v jq >/dev/null 2>&1; then
        jq -r --arg arch "$archive_name" --arg sums "$sums_name" '
            (.tag_name // ""),
            ((.assets // [] | map(select(.name == $arch)) | .[0].url) // ""),
            ((.assets // [] | map(select(.name == $arch)) | .[0].browser_download_url) // ""),
            ((.assets // [] | map(select(.name == $sums)) | .[0].url) // ""),
            ((.assets // [] | map(select(.name == $sums)) | .[0].browser_download_url) // "")
        ' "$json_file"
        return 0
    fi

    awk -v json_file="$json_file" -v archive_name="$archive_name" -v sums_name="$sums_name" '
        BEGIN {
            raw = ""
            while ((getline line < json_file) > 0) {
                raw = raw line "\n"
            }
            close(json_file)

            n = length(raw)
            i = 1
            obj_depth = 0
            arr_depth = 0
            in_assets = 0
            assets_arr_depth = 0
            asset_obj_depth = 0
            expect_val = 0
            pending_key = ""

            tag_name = ""
            a_url = ""; a_burl = ""
            s_url = ""; s_burl = ""
            cur_url = ""; cur_name = ""; cur_burl = ""

            while (i <= n) {
                ch = substr(raw, i, 1)
                if (ch == " " || ch == "\t" || ch == "\n" || ch == "\r") {
                    i++
                    continue
                }
                if (ch == "\"") {
                    i++
                    str = ""
                    while (i <= n) {
                        c = substr(raw, i, 1)
                        if (c == "\\") {
                            i++
                            if (i <= n) {
                                esc = substr(raw, i, 1)
                                if (esc == "\"" || esc == "\\" || esc == "/") str = str esc
                                else if (esc == "n") str = str "\n"
                                else if (esc == "r") str = str "\r"
                                else if (esc == "t") str = str "\t"
                                else str = str esc
                            }
                            i++
                            continue
                        }
                        if (c == "\"") {
                            i++
                            break
                        }
                        str = str c
                        i++
                    }
                    if (expect_val) {
                        if (obj_depth == 1 && arr_depth == 0 && pending_key == "tag_name" && tag_name == "") {
                            tag_name = str
                        } else if (in_assets && obj_depth == asset_obj_depth && arr_depth == assets_arr_depth) {
                            if (pending_key == "url") cur_url = str
                            else if (pending_key == "name") cur_name = str
                            else if (pending_key == "browser_download_url") cur_burl = str
                        }
                        expect_val = 0
                        pending_key = ""
                    } else {
                        pending_key = str
                    }
                    continue
                }
                if (ch == ":") {
                    expect_val = 1
                    i++
                    continue
                }
                if (ch == ",") {
                    expect_val = 0
                    pending_key = ""
                    i++
                    continue
                }
                if (ch == "{") {
                    obj_depth++
                    if (in_assets && arr_depth == assets_arr_depth && obj_depth == asset_obj_depth) {
                        cur_url = ""; cur_name = ""; cur_burl = ""
                    }
                    expect_val = 0
                    pending_key = ""
                    i++
                    continue
                }
                if (ch == "}") {
                    if (in_assets && arr_depth == assets_arr_depth && obj_depth == asset_obj_depth) {
                        if (cur_name == archive_name) {
                            a_url = cur_url
                            a_burl = cur_burl
                        } else if (cur_name == sums_name) {
                            s_url = cur_url
                            s_burl = cur_burl
                        }
                        cur_url = ""; cur_name = ""; cur_burl = ""
                    }
                    obj_depth--
                    expect_val = 0
                    pending_key = ""
                    i++
                    continue
                }
                if (ch == "[") {
                    arr_depth++
                    if (expect_val && obj_depth == 1 && arr_depth == 1 && pending_key == "assets") {
                        in_assets = 1
                        assets_arr_depth = 1
                        asset_obj_depth = 2
                    }
                    expect_val = 0
                    pending_key = ""
                    i++
                    continue
                }
                if (ch == "]") {
                    if (in_assets && arr_depth == assets_arr_depth && obj_depth == 1) {
                        in_assets = 0
                    }
                    arr_depth--
                    expect_val = 0
                    pending_key = ""
                    i++
                    continue
                }
                while (i <= n) {
                    c = substr(raw, i, 1)
                    if (c == "," || c == "}" || c == "]" || c == " " || c == "\t" || c == "\n" || c == "\r") break
                    i++
                }
                expect_val = 0
                pending_key = ""
            }

            print tag_name
            print a_url
            print a_burl
            print s_url
            print s_burl
        }
    '
}

download_release_asset() {
    local api_url="$1"
    local browser_url="$2"
    local out_file="$3"

    if [ -z "$GITHUB_TOKEN_VAL" ]; then
        validate_github_url "$browser_url"
        curl -fsSL --proto '=https' --tlsv1.2 -H "User-Agent: haspra-installer" "$browser_url" -o "$out_file"
        return 0
    fi

    if [ -z "$api_url" ]; then
        echo "Error: Release asset API URL is missing for authenticated download." >&2
        return 1
    fi
    validate_github_url "$api_url"
    case "$api_url" in
        https://api.github.com/*)
            ;;
        *)
            echo "Error: Expected api.github.com asset URL for authenticated download: $api_url" >&2
            return 1
            ;;
    esac

    local hdr_file body_file http_code
    hdr_file="$(mktemp "$WORK_DIR/hdr.XXXXXX")"
    body_file="$(mktemp "$WORK_DIR/body.XXXXXX")"

    http_code="$(
        {
            printf 'header = "User-Agent: haspra-installer"\n'
            printf 'header = "Accept: application/octet-stream"\n'
            printf 'header = "X-GitHub-Api-Version: 2022-11-28"\n'
            printf 'header = "Authorization: Bearer %s"\n' "$ESCAPED_TOKEN"
        } | curl -sS --proto '=https' --tlsv1.2 -K - -D "$hdr_file" -o "$body_file" -w '%{http_code}' "$api_url"
    )" || {
        rm -f "$hdr_file" "$body_file"
        echo "Error: Failed to request asset from GitHub API (${api_url})." >&2
        return 1
    }

    case "$http_code" in
        301|302|303|307|308)
            local redirect_url
            redirect_url="$(awk 'tolower($0) ~ /^location:[ \t]*/ { sub(/^[^:]*:[ \t]*/, ""); sub(/\r$/, ""); sub(/[ \t]+$/, ""); print; exit }' "$hdr_file" | tr -d '\r')"
            if [ -z "$redirect_url" ]; then
                rm -f "$hdr_file" "$body_file"
                echo "Error: GitHub API returned HTTP ${http_code} without a Location header." >&2
                return 1
            fi
            validate_cdn_url "$redirect_url"
            rm -f "$hdr_file" "$body_file"
            curl -fsSL --proto '=https' --tlsv1.2 -H "User-Agent: haspra-installer" "$redirect_url" -o "$out_file"
            ;;
        200)
            mv -f "$body_file" "$out_file"
            rm -f "$hdr_file"
            ;;
        404)
            rm -f "$hdr_file" "$body_file"
            echo "Error: Release asset not found (HTTP 404) at ${api_url}. Hint: Verify that your GitHub token has access to '${REPO}' with 'Contents: Read-only' permission and that a release is published." >&2
            return 1
            ;;
        401|403)
            rm -f "$hdr_file" "$body_file"
            echo "Error: GitHub API rejected authentication while downloading release asset (HTTP ${http_code}). Verify your HASPRA_GITHUB_TOKEN / GITHUB_TOKEN / GH_TOKEN is valid and has 'Contents: Read-only' permission on '${REPO}'." >&2
            return 1
            ;;
        *)
            rm -f "$hdr_file" "$body_file"
            echo "Error: Failed to download release asset from GitHub API (HTTP ${http_code})." >&2
            return 1
            ;;
    esac
}

GITHUB_TOKEN_VAL="$(resolve_github_token)"
ESCAPED_TOKEN=""
if [ -n "$GITHUB_TOKEN_VAL" ]; then
    ESCAPED_TOKEN="$(escape_curl_config_value "$GITHUB_TOKEN_VAL")"
fi

OS="$(uname -s)"
ARCH="$(uname -m)"

case "${OS}:${ARCH}" in
    Linux:x86_64|Linux:amd64)
        RID="linux-x64"
        ;;
    Darwin:arm64|Darwin:aarch64)
        RID="osx-arm64"
        ;;
    Darwin:x86_64|Darwin:amd64)
        RID="osx-x64"
        ;;
    *)
        echo "Error: Unsupported OS/architecture (${OS}/${ARCH}). Supported: Linux x86_64, macOS arm64/x86_64." >&2
        exit 1
        ;;
esac

if [ "$VERSION" = "latest" ]; then
    API_URL="https://api.github.com/repos/${REPO}/releases/latest"
else
    API_URL="https://api.github.com/repos/${REPO}/releases/tags/${VERSION}"
fi

ARCHIVE_NAME="haspra-${RID}.tar.gz"
SUMS_NAME="SHA256SUMS.txt"

WORK_DIR="$(mktemp -d)"
STAGED_BIN=""
trap 'rm -rf "$WORK_DIR" "${STAGED_BIN:-}"' EXIT

echo "Fetching release metadata from ${API_URL}..."
RELEASE_JSON="$WORK_DIR/release.json"
META_HTTP_CODE="$(
    {
        printf 'header = "User-Agent: haspra-installer"\n'
        printf 'header = "Accept: application/vnd.github+json"\n'
        printf 'header = "X-GitHub-Api-Version: 2022-11-28"\n'
        if [ -n "$GITHUB_TOKEN_VAL" ]; then
            printf 'header = "Authorization: Bearer %s"\n' "$ESCAPED_TOKEN"
        fi
    } | curl -sSL --proto '=https' --tlsv1.2 -K - -o "$RELEASE_JSON" -w '%{http_code}' "$API_URL"
)" || {
    echo "Error: Failed to connect to GitHub API at ${API_URL}." >&2
    exit 1
}

if [ "$META_HTTP_CODE" = "404" ] && [ -z "$GITHUB_TOKEN_VAL" ]; then
    echo "Error: Release not found (HTTP 404) at ${API_URL}. If '${REPO}' is a private repository, set HASPRA_GITHUB_TOKEN, GITHUB_TOKEN, or GH_TOKEN (Fine-Grained PAT with Contents: Read-only)." >&2
    exit 1
fi
if [ "$META_HTTP_CODE" = "404" ] && [ -n "$GITHUB_TOKEN_VAL" ]; then
    echo "Error: Release not found (HTTP 404) at ${API_URL}. Hint: Verify that your GitHub token has access to '${REPO}' with 'Contents: Read-only' permission and that a release is published." >&2
    exit 1
fi
if [ \( "$META_HTTP_CODE" = "401" -o "$META_HTTP_CODE" = "403" \) ] && [ -n "$GITHUB_TOKEN_VAL" ]; then
    echo "Error: GitHub API rejected authentication (HTTP ${META_HTTP_CODE}). Verify your HASPRA_GITHUB_TOKEN / GITHUB_TOKEN / GH_TOKEN is valid and has 'Contents: Read-only' permission on '${REPO}'." >&2
    exit 1
fi
if [ "$META_HTTP_CODE" -lt 200 ] || [ "$META_HTTP_CODE" -ge 300 ]; then
    echo "Error: GitHub API returned HTTP ${META_HTTP_CODE} for ${API_URL}." >&2
    exit 1
fi

RELEASE_FIELDS="$(extract_release_fields "$RELEASE_JSON" "$ARCHIVE_NAME" "$SUMS_NAME")"
{
    IFS= read -r TAG_NAME || true
    IFS= read -r ARCHIVE_API_URL || true
    IFS= read -r ARCHIVE_BROWSER_URL || true
    IFS= read -r SUMS_API_URL || true
    IFS= read -r SUMS_BROWSER_URL || true
} <<EOF
$RELEASE_FIELDS
EOF

if [ -z "$TAG_NAME" ]; then
    echo "Error: Could not determine release tag_name from ${API_URL}." >&2
    exit 1
fi

if [ -z "$ARCHIVE_API_URL" ] && [ -z "$ARCHIVE_BROWSER_URL" ]; then
    echo "Error: Release '${TAG_NAME}' does not contain '${ARCHIVE_NAME}'." >&2
    exit 1
fi
if [ -z "$SUMS_API_URL" ] && [ -z "$SUMS_BROWSER_URL" ]; then
    echo "Error: Release '${TAG_NAME}' does not contain '${SUMS_NAME}'." >&2
    exit 1
fi

echo "Downloading ${ARCHIVE_NAME} (${TAG_NAME})..."
download_release_asset "$ARCHIVE_API_URL" "$ARCHIVE_BROWSER_URL" "$WORK_DIR/$ARCHIVE_NAME"
download_release_asset "$SUMS_API_URL" "$SUMS_BROWSER_URL" "$WORK_DIR/$SUMS_NAME"

EXPECTED_HASH="$(grep -E "[[:space:]]+[\*]?(\./)?haspra-${RID}\.tar\.gz$" "$WORK_DIR/$SUMS_NAME" | awk '{print $1}' | tr '[:upper:]' '[:lower:]' | head -n1 || true)"
if [ -z "$EXPECTED_HASH" ] || [ "${#EXPECTED_HASH}" -ne 64 ]; then
    echo "Error: SHA-256 checksum for '${ARCHIVE_NAME}' not found in '${SUMS_NAME}'." >&2
    exit 1
fi

if command -v sha256sum >/dev/null 2>&1; then
    ACTUAL_HASH="$(sha256sum "$WORK_DIR/$ARCHIVE_NAME" | awk '{print $1}' | tr '[:upper:]' '[:lower:]')"
elif command -v shasum >/dev/null 2>&1; then
    ACTUAL_HASH="$(shasum -a 256 "$WORK_DIR/$ARCHIVE_NAME" | awk '{print $1}' | tr '[:upper:]' '[:lower:]')"
else
    echo "Error: Neither 'sha256sum' nor 'shasum' is available for SHA-256 verification." >&2
    exit 1
fi

if [ "$ACTUAL_HASH" != "$EXPECTED_HASH" ]; then
    echo "Error: SHA-256 mismatch for '${ARCHIVE_NAME}'! Expected '${EXPECTED_HASH}', got '${ACTUAL_HASH}'." >&2
    exit 1
fi
echo "SHA-256 verified: ${ACTUAL_HASH}"

tar -xzf "$WORK_DIR/$ARCHIVE_NAME" -C "$WORK_DIR" haspra

mkdir -p "$INSTALL_DIR"
STAGED_BIN="$INSTALL_DIR/.haspra.tmp.$$"
mv -f "$WORK_DIR/haspra" "$STAGED_BIN"
chmod 755 "$STAGED_BIN"

if [ "$OS" = "Darwin" ]; then
    xattr -dr com.apple.quarantine "$STAGED_BIN" 2>/dev/null || true
    codesign --force --sign - "$STAGED_BIN"
fi

mv -f "$STAGED_BIN" "$INSTALL_DIR/haspra"
STAGED_BIN=""

echo ""
echo "Installed Haspra ${TAG_NAME} to ${INSTALL_DIR}/haspra"

case ":${PATH}:" in
    *":${INSTALL_DIR}:"*)
        ;;
    *)
        echo "Note: '${INSTALL_DIR}' is not in your PATH. Add it with:"
        echo "  export PATH=\"${INSTALL_DIR}:\$PATH\""
        ;;
esac

echo "Next steps: haspra setup  (or: haspra service install)"
