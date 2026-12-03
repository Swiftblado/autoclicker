#!/usr/bin/env bash
# Wraps a published build into AutoClicker.app. Run on macOS (needs iconutil).
# usage: bundle.sh <publish-dir> <output-app-path> <version>
set -euo pipefail

publish_dir=$1
app_path=$2
version=$3
repo_root=$(cd "$(dirname "$0")/../.." && pwd)

rm -rf "$app_path"
mkdir -p "$app_path/Contents/MacOS" "$app_path/Contents/Resources"

# Single-file publish: the executable is the whole app. Leave the .pdb behind;
# a non-code file in Contents/MacOS breaks the bundle's signature.
cp "$publish_dir/AutoClicker" "$app_path/Contents/MacOS/"
chmod +x "$app_path/Contents/MacOS/AutoClicker"

iconutil -c icns "$repo_root/packaging/icons/AutoClicker.iconset" \
    -o "$app_path/Contents/Resources/AutoClicker.icns"

sed "s/__VERSION__/$version/g" "$repo_root/packaging/macos/Info.plist" \
    > "$app_path/Contents/Info.plist"

# Sign the whole bundle. Without a bundle signature, Apple silicon Macs report a
# downloaded app as "damaged" and offer no way to open it. Neither signature is
# Apple-notarized, so Gatekeeper still asks once, but users can approve it.
#
# SIGN_IDENTITY (the SHA-1 of the project's own certificate, imported by CI)
# matters for the Accessibility permission: macOS ties that permission to the
# signature. An ad-hoc signature is different for every build, so each new
# version looked like a stranger and the switch in System Settings no longer
# applied to it. One fixed certificate makes every version the same app.
identity=${SIGN_IDENTITY:--}
codesign --force --deep --sign "$identity" "$app_path"
codesign --verify --deep --strict --verbose=2 "$app_path"
codesign --display --requirements - "$app_path"

echo "Built $app_path"
