#!/bin/sh
# Builds dist/powerglance_<version>_all.deb. Needs only dpkg-deb, which is part of Ubuntu and Debian.
set -eu
cd "$(dirname "$0")/../.."
version=$(tr -d '[:space:]' < VERSION)
id=io.github.mnasirayub.PowerGlance
root=$(mktemp -d)
trap 'rm -rf "$root"' EXIT
chmod 755 "$root"

for f in linux/powerglance/*.py; do install -Dm644 "$f" "$root/usr/share/powerglance/powerglance/$(basename "$f")"; done
install -Dm644 VERSION "$root/usr/share/powerglance/VERSION"
install -Dm644 "packaging/linux/$id.desktop" "$root/usr/share/applications/$id.desktop"
install -Dm644 assets/powerglance.svg "$root/usr/share/icons/hicolor/scalable/apps/$id.svg"
install -Dm644 assets/powerglance.png "$root/usr/share/icons/hicolor/256x256/apps/$id.png"
install -Dm644 packaging/linux/60-powerglance.rules "$root/usr/lib/udev/rules.d/60-powerglance.rules"

install -d "$root/usr/bin" "$root/usr/share/doc/powerglance" "$root/DEBIAN"
cat > "$root/usr/bin/powerglance" <<'EOF'
#!/bin/sh
PYTHONPATH=/usr/share/powerglance exec /usr/bin/python3 -m powerglance "$@"
EOF
chmod 755 "$root/usr/bin/powerglance"

cat > "$root/usr/share/doc/powerglance/copyright" <<'EOF'
Format: https://www.debian.org/doc/packaging-manuals/copyright-format/1.0/
Upstream-Name: PowerGlance
Source: https://github.com/mnasirayub/PowerGlance

Files: *
Copyright: 2026 Muhammad Nasir Ayub
License: GPL-3
 On Debian and Ubuntu, the full text is in /usr/share/common-licenses/GPL-3.

Files: usr/share/powerglance/powerglance/icons.py
Copyright: 480 Design
License: CC-BY-4.0
 Icons from the Solar set, https://creativecommons.org/licenses/by/4.0/
EOF

cat > "$root/DEBIAN/control" <<EOF
Package: powerglance
Version: $version
Section: utils
Priority: optional
Architecture: all
Depends: python3 (>= 3.8), python3-gi, python3-gi-cairo, gir1.2-gtk-3.0, gir1.2-ayatanaappindicator3-0.1, librsvg2-common, upower
Recommends: gnome-shell-extension-appindicator | plasma-workspace | xfce4-panel, bluez
Installed-Size: $(du -sk "$root/usr" | cut -f1)
Maintainer: Muhammad Nasir Ayub <49411017+mnasirayub@users.noreply.github.com>
Homepage: https://github.com/mnasirayub/PowerGlance
Description: battery levels of wireless devices in the system tray
 Shows the lowest battery of your wireless mice, keyboards, headsets and
 controllers in the tray, estimates how long it will last, and warns you
 before it runs out.
EOF

cat > "$root/DEBIAN/postinst" <<'EOF'
#!/bin/sh
set -e
# Give access to receivers that are already plugged in. There is no udev in containers.
if [ "$1" = configure ] && [ -d /run/udev ] && command -v udevadm >/dev/null; then
    udevadm control --reload-rules || true
    udevadm trigger --subsystem-match=hidraw || true
fi
EOF
cat > "$root/DEBIAN/prerm" <<'EOF'
#!/bin/sh
set -e
find /usr/share/powerglance -name __pycache__ -type d -prune -exec rm -rf {} +
EOF
chmod 755 "$root/DEBIAN/postinst" "$root/DEBIAN/prerm"

mkdir -p dist
dpkg-deb --build --root-owner-group -Zxz "$root" "dist/powerglance_${version}_all.deb"
