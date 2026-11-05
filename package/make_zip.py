"""Builds the Thunderstore zip with forward-slash paths (PowerShell 5.1's
Compress-Archive writes backslashes, which Thunderstore/mod managers reject).
The zip name comes from manifest.json, so a version bump only touches the
csproj and the manifest."""
import json
import os
import zipfile

pkg = os.path.dirname(os.path.abspath(__file__))
proj = os.path.dirname(pkg)

with open(os.path.join(pkg, "manifest.json"), encoding="utf-8-sig") as f:
    manifest = json.load(f)
name = manifest["name"]
version = manifest["version_number"]
zip_path = os.path.join(proj, f"{name}-{version}.zip")

entries = [
    "manifest.json",
    "icon.png",
    "README.md",
    "CHANGELOG.md",
    f"BepInEx/plugins/{name}.dll",
]

if os.path.exists(zip_path):
    os.remove(zip_path)

with zipfile.ZipFile(zip_path, "w", zipfile.ZIP_DEFLATED) as z:
    for arc in entries:
        src = os.path.join(pkg, *arc.split("/"))
        if not os.path.exists(src):
            raise SystemExit(f"missing: {src}")
        z.write(src, arc)  # arc keeps forward slashes

with zipfile.ZipFile(zip_path) as z:
    bad = [n for n in z.namelist() if "\\" in n]
    for info in z.infolist():
        print(f"{info.file_size:>8}  {info.filename}")
    print("backslash entries:", bad)
print("OK ->", zip_path)
