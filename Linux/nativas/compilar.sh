#!/bin/bash
# Compila Tesseract y Leptonica para Linux x64, sin más dependencias que glibc 2.28 o posterior.
# El paquete Tesseract de NuGet solo trae las bibliotecas de Windows. Se usan las mismas versiones.
# Requisitos: curl, cmake, ninja y zig y patchelf (pip install ziglang patchelf).  Uso: ./compilar.sh [carpeta de trabajo]
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
work=$(realpath -m "${1:-/tmp/centaurilens-nativas}")
zig=${ZIG:-python3 -m ziglang}
mkdir -p "$work/bin" && cd "$work"

get() { [ -d "$2" ] || curl -sfL "https://github.com/$1.tar.gz" | tar xz; }
get madler/zlib/archive/refs/tags/v1.3.1 zlib-1.3.1
get pnggroup/libpng/archive/refs/tags/v1.6.50 libpng-1.6.50
get DanBloomberg/leptonica/archive/refs/tags/1.82.0 leptonica-1.82.0
get tesseract-ocr/tesseract/archive/refs/tags/5.2.0 tesseract-5.2.0

for t in cc c++ ar ranlib; do
  case $t in cc|c++) extra='-target x86_64-linux-gnu.2.28';; *) extra=;; esac
  printf '#!/bin/sh\nexec %s %s %s "$@"\n' "$zig" "$t" "$extra" > "bin/$t"; chmod +x "bin/$t"
done
out=$work/out
build() { # carpeta, opciones de cmake…
  local d=$1; shift
  cmake -S "$d" -B "$d/b" -G Ninja -DCMAKE_BUILD_TYPE=Release -DCMAKE_POSITION_INDEPENDENT_CODE=ON \
    -DCMAKE_C_COMPILER="$work/bin/cc" -DCMAKE_CXX_COMPILER="$work/bin/c++" -DCMAKE_AR="$work/bin/ar" -DCMAKE_RANLIB="$work/bin/ranlib" \
    -DCMAKE_INSTALL_PREFIX="$out" -DCMAKE_INSTALL_LIBDIR=lib -DCMAKE_PREFIX_PATH="$out" \
    -DCMAKE_FIND_ROOT_PATH="$out" -DCMAKE_FIND_ROOT_PATH_MODE_LIBRARY=ONLY -DCMAKE_FIND_ROOT_PATH_MODE_INCLUDE=ONLY \
    -DCMAKE_POLICY_VERSION_MINIMUM=3.5 "$@" > "$d.log"
  cmake --build "$d/b" >> "$d.log" && cmake --install "$d/b" >> "$d.log"
}
build zlib-1.3.1
rm -f "$out"/lib/libz.so*
build libpng-1.6.50 -DPNG_SHARED=OFF -DPNG_TESTS=OFF -DPNG_TOOLS=OFF -DZLIB_ROOT="$out"
build leptonica-1.82.0 -DCMAKE_C_FLAGS=-DMINIMUM_SEVERITY=6 -DBUILD_SHARED_LIBS=ON -DBUILD_PROG=OFF -DSW_BUILD=OFF -DCMAKE_DISABLE_FIND_PACKAGE_{GIF,JPEG,TIFF,WebP,OpenJPEG,PkgConfig}=ON
build tesseract-5.2.0 -DBUILD_SHARED_LIBS=ON -DBUILD_TRAINING_TOOLS=OFF -DBUILD_TESTS=OFF -DSW_BUILD=OFF -DOPENMP_BUILD=OFF \
  -DDISABLE_CURL=ON -DDISABLE_ARCHIVE=ON -DCMAKE_DISABLE_FIND_PACKAGE_{TIFF,PkgConfig}=ON -DLeptonica_DIR="$out/lib/cmake/leptonica"

# Nombres que busca la biblioteca Tesseract de .NET, cada una localizable desde la carpeta de la otra.
lept=libleptonica-1.82.0.so tess=libtesseract50.so
cp "$out/lib/libleptonica.so.1.82.0" "$here/$lept"
cp "$out/lib/libtesseract.so.5.2.0" "$here/$tess"
strip --strip-unneeded "$here/$lept" "$here/$tess"
old=$(patchelf --print-soname "$here/$lept")
patchelf --set-soname "$lept" --set-rpath '$ORIGIN' "$here/$lept"
patchelf --set-soname "$tess" --replace-needed "$old" "$lept" --set-rpath '$ORIGIN' "$here/$tess"
ls -l "$here"/*.so
