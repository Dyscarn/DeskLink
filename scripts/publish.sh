#!/usr/bin/env sh
set -eu

if [ "${1:-}" = "-h" ] || [ "${1:-}" = "--help" ]; then
    echo "Usage: $0 [runtime] [configuration]"
    echo "  runtime        win-x64 (default) or win-arm64"
    echo "  configuration  Release (default) or Debug"
    exit 0
fi

runtime="${1:-win-x64}"
configuration="${2:-Release}"

case "$runtime" in
    win-x64|win-arm64) ;;
    *)
        echo "Unsupported runtime: $runtime (use win-x64 or win-arm64)" >&2
        exit 1
        ;;
esac

case "$configuration" in
    Debug|Release) ;;
    *)
        echo "Unsupported configuration: $configuration (use Debug or Release)" >&2
        exit 1
        ;;
esac

script_dir=$(CDPATH= cd "$(dirname "$0")" && pwd)
root=$(CDPATH= cd "$script_dir/.." && pwd)
dist="$root/dist"
output="$dist/DeskLink.Host-$runtime"
archive="$dist/DeskLink.Host-$runtime.zip"

if ! command -v dotnet >/dev/null 2>&1; then
    echo "dotnet is required but was not found." >&2
    exit 1
fi

if ! command -v zip >/dev/null 2>&1; then
    echo "zip is required but was not found." >&2
    exit 1
fi

rm -rf "$dist"
mkdir -p "$output"

if ! dotnet publish "$root/DeskLink.Host/DeskLink.Host.csproj" \
    --configuration "$configuration" \
    --runtime "$runtime" \
    --self-contained true \
    -p:PublishSingleFile=true \
    -p:IncludeNativeLibrariesForSelfExtract=true \
    -p:EnableCompressionInSingleFile=true \
    -p:DebugType=None \
    -p:DebugSymbols=false \
    --output "$output"; then
    echo "dotnet publish failed." >&2
    exit 1
fi

(cd "$output" && zip -qr "$archive" .)

echo
echo "Package:"
ls -lh "$archive"
