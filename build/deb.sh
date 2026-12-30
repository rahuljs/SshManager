#!/bin/bash
# Packs a published Linux build into a .deb. Runs on Linux, needs only dpkg-deb, no root.
# Usage: build/deb.sh <publish folder> <version> <output folder>
#   dotnet publish src/SshManager.Linux -c Release -r linux-x64 --self-contained -o artifacts/publish-linux
set -euo pipefail
publish=$1 version=$2 out=$3
here=$(cd "$(dirname "$0")/.." && pwd)
[[ $version =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "Version must look like 1.2.3" >&2; exit 1; }
root=$(mktemp -d); trap 'rm -rf "$root"' EXIT
chmod 755 "$root"
umask 022

install -d "$root/DEBIAN" "$root/usr/bin" "$root/usr/lib/sshmanager" "$root/usr/share/applications" \
    "$root/usr/share/icons/hicolor/256x256/apps" "$root/usr/share/doc/sshmanager"
cp -r "$publish/." "$root/usr/lib/sshmanager/"
find "$root/usr/lib/sshmanager" -name '*.pdb' -delete
find "$root/usr/lib/sshmanager" -type d -exec chmod 755 {} +
find "$root/usr/lib/sshmanager" -type f -exec chmod 644 {} +
chmod 755 "$root/usr/lib/sshmanager/sshmanager"
ln -s ../lib/sshmanager/sshmanager "$root/usr/bin/sshmanager"
install -m 644 "$here/installer/linux/sshmanager.desktop" "$root/usr/share/applications/"
install -m 644 "$here/src/SshManager.Linux/Assets/app.png" "$root/usr/share/icons/hicolor/256x256/apps/sshmanager.png"
install -m 644 "$here/LICENSE" "$root/usr/share/doc/sshmanager/copyright"
install -m 644 "$here/src/SshManager.Linux/Assets/FluentIcons-LICENSE.txt" "$root/usr/share/doc/sshmanager/"

cat > "$root/DEBIAN/control" <<CONTROL
Package: sshmanager
Version: $version
Section: net
Priority: optional
Architecture: amd64
Installed-Size: $(du -sk "$root/usr" | cut -f1)
Maintainer: rahuljs <6228808+rahuljs@users.noreply.github.com>
Homepage: https://github.com/rahuljs/SshManager
Depends: libc6, libgcc-s1, libstdc++6, libicu70 | libicu72 | libicu74 | libicu76 | libicu78, libssl3 | libssl3t64, libx11-6, libice6, libsm6, libfontconfig1, openssh-client
Recommends: libsecret-1-0, gnome-keyring | kwalletmanager, gnome-terminal | x-terminal-emulator, libglib2.0-bin
Description: Manage SSH hosts, keys, tunnels and servers
 Desktop app for your ssh config: add, edit, group and search hosts, connect
 in one click, set up key login, run tunnels, and see the state, updates,
 services, sites and logs of your servers. Nothing is installed on servers.
CONTROL
mkdir -p "$out"
dpkg-deb --root-owner-group -Zxz --build "$root" "$out/sshmanager_${version}_amd64.deb"
