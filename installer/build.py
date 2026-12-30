"""Compila CentauriLens y crea en dist/ el instalador y el zip portátil.

Necesita el SDK de .NET 10 y NSIS 3 (makensis en el PATH).
"""
import re, shutil, subprocess, tempfile
from pathlib import Path

root = Path(__file__).resolve().parent.parent
dist = root / "dist"
app = dist / "CentauriLens"
major_minor = re.search(r"<Version>(\d+\.\d+)", (root / "App/App.csproj").read_text(encoding="utf8"))[1]

shutil.rmtree(dist, ignore_errors=True)
subprocess.run(["dotnet", "publish", "App", "-c", "Release", "-o", app, "-v", "q", "-p:DebugType=none"], cwd=root, check=True)
for f in [*app.glob("*.pdb"), *app.glob("*.lib"), app / "createdump.exe"]:
    f.unlink(missing_ok=True)
for name in ("LEEME.txt", "LICENSE"):
    shutil.copy(root / name, app)
for f in app.rglob("*"):
    f.chmod(0o755)

files = [f for f in app.rglob("*") if f.is_file()]
folders = sorted((d for d in app.rglob("*") if d.is_dir()), key=lambda d: len(d.parts), reverse=True)
win = lambda p: str(p.relative_to(app)).replace("/", "\\")
with tempfile.TemporaryDirectory() as tmp:
    listing = Path(tmp) / "files.nsh"
    listing.write_text("\n".join([f'Delete "$INSTDIR\\{win(f)}"' for f in files] + [f'RMDir "$INSTDIR\\{win(d)}"' for d in folders]), encoding="utf-8-sig")
    subprocess.run(["makensis", "-V2",
                    f"-DVERSION={major_minor}", f"-DSOURCE={app}", f"-DFILES={listing}",
                    f"-DSIZE_KB={sum(f.stat().st_size for f in files) // 1024}",
                    f"-DOUTPUT={dist / f'CentauriLens-{major_minor}-Setup.exe'}",
                    str(root / "installer/CentauriLens.nsi")], check=True)
shutil.make_archive(str(dist / f"CentauriLens-{major_minor}-portable"), "zip", dist, "CentauriLens")
