#!/usr/bin/env bash
# Builds a self-contained Linux x64 release: dist/pailbox-<version>-linux-x64.tar.gz and .deb
set -euo pipefail
cd "$(dirname "$0")/.."

VERSION="${1:-0.1.0}"
RID="linux-x64"
OUT="dist/pailbox-$VERSION-$RID"
rm -rf "$OUT" "dist/deb"
mkdir -p dist

dotnet publish src/Pailbox.Desktop/Pailbox.Desktop.csproj -c Release -r "$RID" --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:Version="$VERSION" -o "$OUT/app"

# The pail CLI ships next to the app (it shares connections and the keyring).
dotnet publish src/Pailbox.Cli/Pailbox.Cli.csproj -c Release -r "$RID" --self-contained true \
  -p:PublishSingleFile=true -p:Version="$VERSION" -o "$OUT/cli"
cp "$OUT/cli/pail" "$OUT/app/pail"
rm -rf "$OUT/cli" "$OUT"/app/*.pdb

cp packaging/pailbox.desktop src/Pailbox.Desktop/Assets/icon.png "$OUT/"
cat > "$OUT/install.sh" <<'INSTALL'
#!/usr/bin/env bash
# Installs for the current user into ~/.local
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
mkdir -p ~/.local/lib/pailbox ~/.local/bin ~/.local/share/applications ~/.local/share/icons/hicolor/256x256/apps
cp -r "$here/app/." ~/.local/lib/pailbox/
ln -sf ~/.local/lib/pailbox/pailbox ~/.local/bin/pailbox
ln -sf ~/.local/lib/pailbox/pail ~/.local/bin/pail
cp "$here/icon.png" ~/.local/share/icons/hicolor/256x256/apps/pailbox.png
sed "s|^Exec=.*|Exec=$HOME/.local/bin/pailbox %U|" "$here/pailbox.desktop" > ~/.local/share/applications/pailbox.desktop
echo "Installed. Run 'pailbox' (or find Pailbox in your app menu); 'pail' is the command-line tool."
INSTALL
chmod +x "$OUT/install.sh"
tar -C dist -czf "$OUT.tar.gz" "$(basename "$OUT")"

if command -v dpkg-deb >/dev/null; then
  DEB=dist/deb
  mkdir -p "$DEB/DEBIAN" "$DEB/opt/pailbox" "$DEB/usr/bin" "$DEB/usr/share/applications" "$DEB/usr/share/icons/hicolor/256x256/apps"
  cp -r "$OUT/app/." "$DEB/opt/pailbox/"
  ln -sf /opt/pailbox/pailbox "$DEB/usr/bin/pailbox"
  ln -sf /opt/pailbox/pail "$DEB/usr/bin/pail"
  cp packaging/pailbox.desktop "$DEB/usr/share/applications/"
  cp src/Pailbox.Desktop/Assets/icon.png "$DEB/usr/share/icons/hicolor/256x256/apps/pailbox.png"
  cat > "$DEB/DEBIAN/control" <<CONTROL
Package: pailbox
Version: $VERSION
Section: net
Priority: optional
Architecture: amd64
Depends: libc6, libfontconfig1, libice6, libsm6, libx11-6
Recommends: libsecret-tools
Maintainer: Pailbox contributors
Description: Desktop explorer for S3 and S3-compatible storage
 Browse buckets, transfer files, presigned links, metadata, ACLs, bucket
 policies, versioning, lifecycle, CORS and folder sync, with custom endpoints.
CONTROL
  dpkg-deb --root-owner-group --build "$DEB" "dist/pailbox_${VERSION}_amd64.deb" >/dev/null
fi
ls -lh dist/*.tar.gz dist/*.deb 2>/dev/null
