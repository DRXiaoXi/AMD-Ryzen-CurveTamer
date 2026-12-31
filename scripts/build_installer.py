# SPDX-License-Identifier: GPL-3.0-only
"""Compile the verified portable distribution with Inno Setup 6."""
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

from check_offline import verify_release
from distribution import ROOT, SOURCE, VERSION, WINDOWS, digest, encode, require, unpack


def compiler():
    for key in ("ProgramFiles(x86)", "ProgramFiles", "LOCALAPPDATA"):
        if key in os.environ:
            base = Path(os.environ[key])
            if key == "LOCALAPPDATA":
                base /= "Programs"
            candidate = base / "Inno Setup 6" / "ISCC.exe"
            if candidate.is_file():
                return candidate
    found = shutil.which("ISCC.exe")
    require(found, "Install Inno Setup 6.3+ (6.x) or add ISCC.exe to PATH")
    return Path(found)


def main():
    iscc = compiler()
    dist = ROOT / "dist"
    data = (dist / WINDOWS).read_bytes()
    require((dist / (WINDOWS + ".sha256")).read_text().split() == [digest(data), WINDOWS],
            "Portable ZIP checksum mismatch")
    verify_release(data)
    files = unpack(data)
    require(files.pop(SOURCE) == (dist / SOURCE).read_bytes(), "Source ZIP mismatch")
    manifest = json.loads(files["manifest.json"])
    del manifest[SOURCE]
    files["manifest.json"] = encode(manifest)
    name = f"CurveTamer-{VERSION}-win-x64-Setup"
    with tempfile.TemporaryDirectory(prefix="curvetamer-") as temp:
        stage = Path(temp)
        payload = stage / "payload"
        for path, content in files.items():
            target = payload / path
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(content)
        args = [str(iscc), "/Q", f"/O{stage}", f"/F{name}", f"/DPayload={payload}",
                f"/DReleaseVersion={VERSION}"]
        for folder in (iscc.parent / "Languages", iscc.parent):
            chinese = folder / "ChineseSimplified.isl"
            if chinese.is_file():
                args.append(f"/DChineseFile={chinese}")
                break
        subprocess.run([*args, "scripts/installer/CurveTamer.iss"], cwd=ROOT, check=True)
        setup = stage / (name + ".exe")
        binary = setup.read_bytes()
        require(binary.startswith(b"MZ"), "Missing Windows executable")
        checksum = digest(binary)
        shutil.copyfile(setup, dist / setup.name)
        (dist / (setup.name + ".sha256")).write_bytes(f"{checksum}  {setup.name}\n".encode())
        print(checksum, setup.name)


if __name__ == "__main__":
    main()
