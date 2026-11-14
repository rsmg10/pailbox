#!/usr/bin/env bash
# Builds a self-contained Linux x64 release: dist/s3-explorer-<version>-linux-x64.tar.gz and .deb
set -euo pipefail
cd "$(dirname "$0")/.."

VERSION="${1:-0.1.0}"
RID="linux-x64"
OUT="dist/s3-explorer-$VERSION-$RID"
rm -rf "$OUT" "dist/deb"
mkdir -p dist

dotnet publish src/S3Explorer.Desktop/S3Explorer.Desktop.csproj -c Release -r "$RID" --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:Version="$VERSION" -o "$OUT/app"

cp packaging/s3-explorer.desktop src/S3Explorer.Desktop/Assets/icon.png "$OUT/"
cat > "$OUT/install.sh" <<'INSTALL'
#!/usr/bin/env bash
# Installs for the current user into ~/.local
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
mkdir -p ~/.local/lib/s3-explorer ~/.local/bin ~/.local/share/applications ~/.local/share/icons/hicolor/256x256/apps
cp -r "$here/app/." ~/.local/lib/s3-explorer/
ln -sf ~/.local/lib/s3-explorer/s3-explorer ~/.local/bin/s3-explorer
cp "$here/icon.png" ~/.local/share/icons/hicolor/256x256/apps/s3-explorer.png
sed "s|^Exec=.*|Exec=$HOME/.local/bin/s3-explorer %U|" "$here/s3-explorer.desktop" > ~/.local/share/applications/s3-explorer.desktop
echo "Installed. Run 's3-explorer' or find S3 Explorer in your app menu."
INSTALL
chmod +x "$OUT/install.sh"
tar -C dist -czf "$OUT.tar.gz" "$(basename "$OUT")"

if command -v dpkg-deb >/dev/null; then
  DEB=dist/deb
  mkdir -p "$DEB/DEBIAN" "$DEB/opt/s3-explorer" "$DEB/usr/bin" "$DEB/usr/share/applications" "$DEB/usr/share/icons/hicolor/256x256/apps"
  cp -r "$OUT/app/." "$DEB/opt/s3-explorer/"
  ln -sf /opt/s3-explorer/s3-explorer "$DEB/usr/bin/s3-explorer"
  cp packaging/s3-explorer.desktop "$DEB/usr/share/applications/"
  cp src/S3Explorer.Desktop/Assets/icon.png "$DEB/usr/share/icons/hicolor/256x256/apps/s3-explorer.png"
  cat > "$DEB/DEBIAN/control" <<CONTROL
Package: s3-explorer
Version: $VERSION
Section: net
Priority: optional
Architecture: amd64
Depends: libc6, libfontconfig1, libice6, libsm6, libx11-6
Recommends: libsecret-tools
Maintainer: S3 Explorer contributors
Description: Desktop explorer for S3 and S3-compatible storage
 Browse buckets, transfer files, presigned links, metadata, ACLs, bucket
 policies, versioning, lifecycle, CORS and folder sync, with custom endpoints.
CONTROL
  dpkg-deb --root-owner-group --build "$DEB" "dist/s3-explorer_${VERSION}_amd64.deb" >/dev/null
fi
ls -lh dist/*.tar.gz dist/*.deb 2>/dev/null
