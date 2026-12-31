#!/bin/bash
# Crea el .deb y la AppImage en la carpeta indicada.  Uso: ./empaquetar.sh [carpeta de salida]
# Requisitos: SDK de .NET 10, curl, dpkg-deb y mksquashfs (paquete squashfs-tools).
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
out=$(realpath -m "${1:-$here/bin/paquetes}")
id=io.github.cerealkillerjs.CentauriLens
version=$(sed -n 's/.*<Version>\(.*\)<\/Version>.*/\1/p' "$here/Linux.csproj")
work=$(mktemp -d); trap 'rm -rf "$work"' EXIT
mkdir -p "$out"

dotnet publish "$here/Linux.csproj" -c Release -o "$work/app"
cp "$here/../LICENSE" "$work/app/"

entry() { # programa
  cat <<X
[Desktop Entry]
Type=Application
Name=CentauriLens
GenericName=Screen search and translation
GenericName[es]=Búsqueda y traducción de pantalla
Comment=Snip any part of the screen to search it or translate it
Comment[es]=Recorta la pantalla para buscar o traducir
Exec=$1
Icon=$id
Terminal=false
Categories=Utility;
Keywords=lens;ocr;translate;screenshot;traducir;captura;
StartupNotify=false
StartupWMClass=$id
X
}

# ---------- .deb (Debian, Ubuntu, Mint…) ----------
deb=$work/deb
mkdir -p "$deb"/{DEBIAN,opt,usr/bin,usr/share/applications,usr/share/icons/hicolor/256x256/apps,usr/share/doc/centaurilens}
cp -r "$work/app" "$deb/opt/centaurilens"
ln -s /opt/centaurilens/centaurilens "$deb/usr/bin/centaurilens"
entry centaurilens > "$deb/usr/share/applications/$id.desktop"
cp "$here/icon.png" "$deb/usr/share/icons/hicolor/256x256/apps/$id.png"
cp "$here/../LICENSE" "$deb/usr/share/doc/centaurilens/copyright"
cat > "$deb/DEBIAN/control" <<X
Package: centaurilens
Version: $version
Architecture: amd64
Maintainer: CerealKillerjs <41402772+CerealKillerjs@users.noreply.github.com>
Installed-Size: $(du -sk "$deb/opt" | cut -f1)
Depends: libc6 (>= 2.28), libgcc-s1, libstdc++6, libssl3t64 | libssl3 | libssl1.1, ca-certificates, libfontconfig1, libx11-6, libxext6, libxrandr2, libxi6, libxcursor1, libice6, libsm6
Recommends: libwebkit2gtk-4.1-0, xdg-desktop-portal, xdg-utils, xwayland, fonts-noto-core, fonts-noto-cjk
Section: utils
Priority: optional
Homepage: https://github.com/CerealKillerjs/CentauriLens
Description: Snip any part of the screen to search it or translate it
 Press a key, select any part of the screen, then search it with Google Lens
 or translate it on the spot. Text is recognised on your own computer.
X
find "$deb" -type d -exec chmod 755 {} +
find "$deb" -type f -exec chmod 644 {} +
chmod 755 "$deb/opt/centaurilens/centaurilens"
dpkg-deb --root-owner-group -Zxz --build "$deb" "$out/centaurilens_${version}_amd64.deb"

# ---------- AppImage (cualquier distribución) ----------
dir=$work/AppDir
mkdir -p "$dir/usr/share/icons/hicolor/256x256/apps"
cp -r "$work/app" "$dir/usr/centaurilens"
entry centaurilens > "$dir/$id.desktop"
cp "$here/icon.png" "$dir/$id.png"
cp "$here/icon.png" "$dir/.DirIcon"
ln -s usr/centaurilens/centaurilens "$dir/AppRun"
curl -sfL -o "$work/runtime" https://github.com/AppImage/type2-runtime/releases/download/continuous/runtime-x86_64
mksquashfs "$dir" "$work/fs" -root-owned -noappend -quiet -no-progress -comp zstd -Xcompression-level 19
cat "$work/runtime" "$work/fs" > "$out/CentauriLens-$version-x86_64.AppImage"
chmod 755 "$out/CentauriLens-$version-x86_64.AppImage"
ls -lh "$out"
