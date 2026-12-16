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
curl -fsSL --proto '=https' --tlsv1.2 -H "User-Agent: haspra-installer" "$API_URL" -o "$RELEASE_JSON"

TAG_NAME="$(grep -oE '"tag_name"[[:space:]]*:[[:space:]]*"[^"]+"' "$RELEASE_JSON" | head -n1 | sed -E 's/.*"([^"]+)"$/\1/' || true)"
if [ -z "$TAG_NAME" ]; then
    echo "Error: Could not determine release tag_name from ${API_URL}." >&2
    exit 1
fi

URLS="$(grep -oE '"browser_download_url"[[:space:]]*:[[:space:]]*"https://[^"]+"' "$RELEASE_JSON" | sed -E 's/.*"([^"]+)"$/\1/' || true)"
ARCHIVE_URL="$(printf '%s\n' "$URLS" | grep -E "/haspra-${RID}\.tar\.gz$" | head -n1 || true)"
SUMS_URL="$(printf '%s\n' "$URLS" | grep -E "/SHA256SUMS\.txt$" | head -n1 || true)"

if [ -z "$ARCHIVE_URL" ]; then
    echo "Error: Release '${TAG_NAME}' does not contain '${ARCHIVE_NAME}'." >&2
    exit 1
fi
if [ -z "$SUMS_URL" ]; then
    echo "Error: Release '${TAG_NAME}' does not contain '${SUMS_NAME}'." >&2
    exit 1
fi

validate_github_url() {
    case "$1" in
        https://github.com/*|https://objects.githubusercontent.com/*|https://release-assets.githubusercontent.com/*)
            return 0
            ;;
        *)
            echo "Error: Untrusted download URL: $1" >&2
            return 1
            ;;
    esac
}

validate_github_url "$ARCHIVE_URL"
validate_github_url "$SUMS_URL"

echo "Downloading ${ARCHIVE_NAME} (${TAG_NAME})..."
curl -fsSL --proto '=https' --tlsv1.2 -H "User-Agent: haspra-installer" "$ARCHIVE_URL" -o "$WORK_DIR/$ARCHIVE_NAME"
curl -fsSL --proto '=https' --tlsv1.2 -H "User-Agent: haspra-installer" "$SUMS_URL" -o "$WORK_DIR/$SUMS_NAME"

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
