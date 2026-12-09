#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/.."

version="${1:-}"
if [[ ! "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
    echo "Usage: bash macos/build-release.sh MAJOR.MINOR.PATCH" >&2
    exit 1
fi

sparkle_version=2.10.1
sparkle_digest=1a856d2a9edb8e628de88121d7be04cf0e2167f8641650b78fca00b14244cf27
sparkle_cache="$PWD/.build/Sparkle-$sparkle_version.tar.xz"
app_id=com.piyawatp.trickster-quest-sender
repo_url=https://github.com/piyawat-p/trickster-quest-sender
output="$PWD/build/macos-$version"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

mkdir -p "$PWD/.build" "$output" "$work/vendor" "$work/disk"
if [[ ! -f "$sparkle_cache" ]]; then
    curl --fail --silent --show-error --location \
        "https://github.com/sparkle-project/Sparkle/releases/download/$sparkle_version/Sparkle-$sparkle_version.tar.xz" \
        -o "$work/Sparkle.tar.xz"
    printf '%s  %s\n' "$sparkle_digest" "$work/Sparkle.tar.xz" | shasum -a 256 -c -
    mv "$work/Sparkle.tar.xz" "$sparkle_cache"
fi
printf '%s  %s\n' "$sparkle_digest" "$sparkle_cache" | shasum -a 256 -c -
tar -xf "$sparkle_cache" -C "$work/vendor"

public_key="$(cat macos/update-public-key.txt)"
if [[ "$("$work/vendor/bin/generate_keys" --account "$app_id" -p)" != "$public_key" ]]; then
    echo "This Mac's Sparkle key does not match macos/update-public-key.txt." >&2
    exit 1
fi

app="$work/disk/TricksterQuestSender.app"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Frameworks"
build_flags=(
    -c release
    -Xswiftc "-F$work/vendor"
    -Xlinker "-F$work/vendor"
    -Xlinker -rpath -Xlinker '@executable_path/../Frameworks'
)
binaries=()
for arch in arm64 x86_64; do
    triple="$arch-apple-macosx14.0"
    swift build --scratch-path "$PWD/.build/macos-release-$arch" --triple "$triple" "${build_flags[@]}"
    bin_path="$(swift build --scratch-path "$PWD/.build/macos-release-$arch" --triple "$triple" "${build_flags[@]}" --show-bin-path)"
    binaries+=("$bin_path/TricksterQuestSender")
done
lipo -create "${binaries[@]}" -output "$app/Contents/MacOS/TricksterQuestSender"
ditto "$work/vendor/Sparkle.framework" "$app/Contents/Frameworks/Sparkle.framework"

cat > "$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "https://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
    <key>CFBundleExecutable</key><string>TricksterQuestSender</string>
    <key>CFBundleIdentifier</key><string>$app_id</string>
    <key>CFBundleName</key><string>Trickster Quest Sender</string>
    <key>CFBundlePackageType</key><string>APPL</string>
    <key>CFBundleShortVersionString</key><string>$version</string>
    <key>CFBundleVersion</key><string>$version</string>
    <key>LSMinimumSystemVersion</key><string>14.0</string>
    <key>NSHighResolutionCapable</key><true/>
    <key>SUFeedURL</key><string>https://raw.githubusercontent.com/piyawat-p/trickster-quest-sender/main/macos/appcast.xml</string>
    <key>SUPublicEDKey</key><string>$public_key</string>
    <key>SURequireSignedFeed</key><true/>
    <key>SUVerifyUpdateBeforeExtraction</key><true/>
    <key>SUSignedFeedFailureExpirationInterval</key><integer>0</integer>
    <key>SUEnableAutomaticChecks</key><true/>
    <key>SUAllowsAutomaticUpdates</key><false/>
</dict></plist>
PLIST

plutil -lint "$app/Contents/Info.plist"
codesign --force --sign - "$app"
codesign --verify --deep --strict "$app"
ln -s /Applications "$work/disk/Applications"

asset="TricksterQuestSender-macOS-$version.dmg"
hdiutil create -srcfolder "$work/disk" -volname "Trickster Quest Sender" -format UDZO "$work/$asset"
hdiutil verify "$work/$asset"

# The key lives in Keychain. Export to this private temporary directory so the
# separate sign_update binary doesn't need its own persistent Keychain access.
key_file="$work/update-signing-key"
(umask 077; "$work/vendor/bin/generate_keys" --account "$app_id" -x "$key_file")
signer=("$work/vendor/bin/sign_update" --ed-key-file "$key_file")
signature="$("${signer[@]}" -p "$work/$asset")"
length="$(stat -f %z "$work/$asset")"
published="$(LC_ALL=C date -u '+%a, %d %b %Y %H:%M:%S +0000')"
cat > "$work/appcast.xml" <<XML
<?xml version="1.0" encoding="utf-8"?>
<rss version="2.0" xmlns:sparkle="http://www.andymatuschak.org/xml-namespaces/sparkle">
    <channel>
        <title>Trickster Quest Sender for macOS</title>
        <link>$repo_url/releases</link>
        <item>
            <title>Trickster Quest Sender $version</title>
            <pubDate>$published</pubDate>
            <sparkle:version>$version</sparkle:version>
            <sparkle:shortVersionString>$version</sparkle:shortVersionString>
            <sparkle:minimumSystemVersion>14.0</sparkle:minimumSystemVersion>
            <enclosure url="$repo_url/releases/download/macos-v$version/$asset" length="$length" type="application/octet-stream" sparkle:edSignature="$signature"/>
        </item>
    </channel>
</rss>
XML
"${signer[@]}" --verify "$work/$asset" "$signature"
"${signer[@]}" "$work/appcast.xml"
"${signer[@]}" --verify "$work/appcast.xml"
rm -f "$key_file"
mv -f "$work/$asset" "$work/appcast.xml" "$output/"
echo "Built: $output/$asset"
echo "Signed update feed: $output/appcast.xml"
