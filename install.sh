#!/usr/bin/env bash
# Pailbox installer for Linux x64. No sudo, no .NET needed: installs the latest release into ~/.local.
#
#   curl -fsSL https://raw.githubusercontent.com/rsmg10/pailbox/main/install.sh | bash
#   curl -fsSL https://raw.githubusercontent.com/rsmg10/pailbox/main/install.sh | bash -s -- --uninstall
#
# PAILBOX_VERSION=0.1.0 installs a specific release; PAILBOX_TARBALL=/path/to.tar.gz installs a local build.
set -euo pipefail

REPO="rsmg10/pailbox"

uninstall() {
  rm -rf ~/.local/lib/pailbox
  rm -f ~/.local/bin/pailbox ~/.local/bin/pail \
        ~/.local/share/applications/pailbox.desktop \
        ~/.local/share/icons/hicolor/256x256/apps/pailbox.png
  echo "Pailbox removed. Your connections are kept in ~/.config/pailbox (delete that folder to remove them too)."
}

if [ "${1:-}" = "--uninstall" ]; then uninstall; exit 0; fi

if [ "$(uname -s)" != "Linux" ] || [ "$(uname -m)" != "x86_64" ]; then
  echo "This installer is for 64-bit Intel/AMD Linux. For Windows or macOS, download from https://github.com/$REPO/releases" >&2
  exit 1
fi

tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT

if [ -n "${PAILBOX_TARBALL:-}" ]; then
  cp "$PAILBOX_TARBALL" "$tmp/pailbox.tar.gz"
else
  if [ -n "${PAILBOX_VERSION:-}" ]; then
    url="https://github.com/$REPO/releases/download/v$PAILBOX_VERSION/pailbox-$PAILBOX_VERSION-linux-x64.tar.gz"
  else
    url="$(curl -fsSL "https://api.github.com/repos/$REPO/releases/latest" \
      | grep -o '"browser_download_url": *"[^"]*linux-x64\.tar\.gz"' | head -n1 | cut -d'"' -f4 || true)"
    if [ -z "$url" ]; then
      echo "Couldn't find a Linux download at https://github.com/$REPO/releases" >&2
      exit 1
    fi
  fi
  echo "Downloading $url"
  curl -fL --progress-bar "$url" -o "$tmp/pailbox.tar.gz"
fi

tar -xzf "$tmp/pailbox.tar.gz" -C "$tmp"
"$tmp"/pailbox-*/install.sh

case ":$PATH:" in
  *":$HOME/.local/bin:"*) ;;
  *) echo
     echo "Note: ~/.local/bin isn't on your PATH, so the 'pailbox' and 'pail' commands won't be found yet."
     echo "Add it with:  echo 'export PATH=\"\$HOME/.local/bin:\$PATH\"' >> ~/.bashrc && source ~/.bashrc"
     echo "(Pailbox is also in your app menu.)" ;;
esac

if ! command -v secret-tool >/dev/null 2>&1; then
  echo
  echo "Tip: install 'libsecret-tools' to keep secret keys in your system keyring"
  echo "     (otherwise they're stored in ~/.config/pailbox/secrets.json, readable only by you)."
fi
