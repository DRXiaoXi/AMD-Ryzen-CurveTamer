# SPDX-License-Identifier: GPL-3.0-only
"""Build the bilingual (Simplified Chinese + English) Windows installer with Inno Setup 6."""
import argparse
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile

from check_offline import verify_release
from distribution import EXE, ROOT, SOURCE, VERSION, WINDOWS, digest, encode, require, unpack

UTF8_BOM = b"\xef\xbb\xbf"
ISS_SCRIPT = ROOT / "scripts/installer/CurveTamer.iss"
CHINESE_ISL = ROOT / "scripts/installer/Languages/ChineseSimplified.isl"
LOGO_PNG = ROOT / "src/CurveAlign.App/Assets/logo.png"


def find_iscc(explicit=None):
    if explicit:
        candidate = Path(explicit)
        require(candidate.is_file(), f"ISCC.exe not found at {candidate}")
        return candidate
    for key in ("LOCALAPPDATA", "ProgramFiles(x86)", "ProgramFiles"):
        if key in os.environ:
            base = Path(os.environ[key])
            if key == "LOCALAPPDATA":
                base /= "Programs"
            candidate = base / "Inno Setup 6" / "ISCC.exe"
            if candidate.is_file():
                return candidate
    found = shutil.which("ISCC.exe") or shutil.which("iscc")
    require(found, "Install Inno Setup 6.3+ (6.x) or pass --iscc <path-to-ISCC.exe>")
    return Path(found)


def numeric_version(version):
    parts = [int(p) for p in re.findall(r"\d+", version)][:4]
    while len(parts) < 4:
        parts.append(0)
    return ".".join(str(p) for p in parts)


def ensure_utf8_bom(path):
    require(path.is_file(), f"Missing installer asset: {path}")
    raw = path.read_bytes()
    require(raw.startswith(UTF8_BOM),
            f"{path.relative_to(ROOT)} must be UTF-8 with BOM so Inno Setup 6 decodes Chinese text correctly")
    raw.decode("utf-8-sig")


def generate_wizard_images(stage):
    """Render modern wizard sidebar (164x314) and header (55x58) BMPs from logo.png."""
    if not LOGO_PNG.is_file():
        return None, None
    sidebar = stage / "wizard-sidebar.bmp"
    small = stage / "wizard-small.bmp"
    ps_script = r"""
param([string]$LogoPath, [string]$SidebarOut, [string]$SmallOut)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

function New-Canvas([int]$W, [int]$H) {
    $bmp = New-Object System.Drawing.Bitmap($W, $H, [System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    return @($bmp, $g)
}

$logo = [System.Drawing.Image]::FromFile($LogoPath)
try {
    # 1. Sidebar image (164 x 314): deep slate vertical gradient + centered emblem + accent rule
    $bmp, $g = New-Canvas 164 314
    try {
        $rect = New-Object System.Drawing.Rectangle(0, 0, 164, 314)
        $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
            $rect,
            [System.Drawing.Color]::FromArgb(18, 24, 38),
            [System.Drawing.Color]::FromArgb(30, 41, 59),
            [System.Drawing.Drawing2D.LinearGradientMode]::Vertical
        )
        $g.FillRectangle($brush, $rect)
        $brush.Dispose()

        $accent = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(234, 88, 12))
        $g.FillRectangle($accent, 0, 0, 4, 314)
        $accent.Dispose()

        $size = 112
        $x = [int]((164 - $size) / 2)
        $y = 74
        $g.DrawImage($logo, $x, $y, $size, $size)

        $bmp.Save($SidebarOut, [System.Drawing.Imaging.ImageFormat]::Bmp)
    } finally {
        $g.Dispose()
        $bmp.Dispose()
    }

    # 2. Small header image (55 x 58): clean light surface with crisp centered icon
    $bmp2, $g2 = New-Canvas 55 58
    try {
        $g2.Clear([System.Drawing.Color]::White)
        $g2.DrawImage($logo, 5, 6, 45, 45)
        $bmp2.Save($SmallOut, [System.Drawing.Imaging.ImageFormat]::Bmp)
    } finally {
        $g2.Dispose()
        $bmp2.Dispose()
    }
} finally {
    $logo.Dispose()
}
"""
    try:
        script_file = stage / "render_wizard.ps1"
        script_file.write_text(ps_script, encoding="utf-8")
        subprocess.run(
            ["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(script_file),
             "-LogoPath", str(LOGO_PNG), "-SidebarOut", str(sidebar), "-SmallOut", str(small)],
            check=True,
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
        )
        if sidebar.is_file() and small.is_file():
            return sidebar, small
    except Exception:
        pass
    return None, None


def stage_from_zip(zip_path, payload_dir, verify):
    require(zip_path.is_file(), f"Portable ZIP not found: {zip_path}")
    data = zip_path.read_bytes()
    sha_path = zip_path.with_name(zip_path.name + ".sha256")
    if sha_path.is_file():
        require(sha_path.read_text(encoding="utf-8").split() == [digest(data), zip_path.name],
                f"Portable ZIP checksum mismatch: {sha_path}")
    if verify:
        verify_release(data)
    files = unpack(data)
    if SOURCE in files:
        source_zip = zip_path.with_name(SOURCE)
        if verify and source_zip.is_file():
            require(files[SOURCE] == source_zip.read_bytes(), "Source ZIP mismatch")
        files.pop(SOURCE)
        if "manifest.json" in files:
            manifest = json.loads(files["manifest.json"])
            manifest.pop(SOURCE, None)
            files["manifest.json"] = encode(manifest)
    require(EXE in files, f"Missing {EXE} inside {zip_path}")
    for rel_path, content in files.items():
        target = payload_dir / rel_path
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(content)
    return len(files)


def stage_from_dir(source_dir, payload_dir):
    require(source_dir.is_dir(), f"Source directory not found: {source_dir}")
    require((source_dir / EXE).is_file(), f"Missing {EXE} in {source_dir}")
    count = 0
    for item in sorted(source_dir.rglob("*")):
        if not item.is_file():
            continue
        rel = item.relative_to(source_dir)
        if rel.name == SOURCE:
            continue
        target = payload_dir / rel
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(item, target)
        count += 1
    return count


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    source_group = parser.add_mutually_exclusive_group()
    source_group.add_argument("--from-zip", type=Path, help="Portable release ZIP to package")
    source_group.add_argument("--from-dir", type=Path, help="Unpacked directory containing AMD-Ryzen-CurveAlign.exe")
    parser.add_argument("--version", default=VERSION, help=f"Installer version string (default: {VERSION})")
    parser.add_argument("--output-dir", type=Path, default=ROOT / "dist", help="Output directory (default: dist/)")
    parser.add_argument("--name", help="Output installer base filename without .exe")
    parser.add_argument("--iscc", type=Path, help="Path to Inno Setup 6 ISCC.exe")
    parser.add_argument("--skip-verify", action="store_true",
                        help="Skip strict source_inventory/release verification (for local dev builds)")
    parser.add_argument("--sign-cmd", help="Optional Inno Setup SignTool command (passed via /Sdefault=...)")
    args = parser.parse_args()

    iscc = find_iscc(args.iscc)
    ensure_utf8_bom(ISS_SCRIPT)
    ensure_utf8_bom(CHINESE_ISL)

    version = args.version
    num_ver = numeric_version(version)
    base_name = args.name or f"CurveTamer-{version}-win-x64-Setup"
    out_dir = args.output_dir.resolve()
    out_dir.mkdir(parents=True, exist_ok=True)

    with tempfile.TemporaryDirectory(prefix="curvetamer-setup-") as temp:
        stage = Path(temp)
        payload = stage / "payload"
        payload.mkdir()

        if args.from_dir:
            file_count = stage_from_dir(args.from_dir.resolve(), payload)
            source_desc = str(args.from_dir.resolve())
        else:
            zip_path = (args.from_zip or (ROOT / "dist" / WINDOWS)).resolve()
            file_count = stage_from_zip(zip_path, payload, verify=not args.skip_verify)
            source_desc = str(zip_path)

        sidebar_bmp, small_bmp = generate_wizard_images(stage)

        cmd = [
            str(iscc),
            "/Qp",
            f"/O{stage}",
            f"/F{base_name}",
            f"/DPayload={payload}",
            f"/DReleaseVersion={version}",
            f"/DNumericVersion={num_ver}",
            f"/DChineseFile={CHINESE_ISL}",
        ]
        if sidebar_bmp:
            cmd.append(f"/DWizardImage={sidebar_bmp}")
        if small_bmp:
            cmd.append(f"/DWizardSmallImage={small_bmp}")
        if args.sign_cmd:
            cmd.append(f"/Sdefault={args.sign_cmd}")
        cmd.append(str(ISS_SCRIPT))

        subprocess.run(cmd, cwd=ROOT, check=True)

        setup = stage / (base_name + ".exe")
        require(setup.is_file(), f"Compiler did not produce {setup}")
        binary = setup.read_bytes()
        require(binary.startswith(b"MZ"), "Output is not a valid Windows PE executable")

        checksum = digest(binary)
        dest_exe = out_dir / setup.name
        dest_sha = out_dir / (setup.name + ".sha256")
        shutil.copyfile(setup, dest_exe)
        dest_sha.write_bytes(f"{checksum}  {setup.name}\n".encode("utf-8"))

        print(f"Built bilingual installer (zh-CN + en-US):")
        print(f"  Source   : {source_desc} ({file_count} files)")
        print(f"  Version  : {version} ({num_ver})")
        print(f"  Size     : {len(binary) / (1024 * 1024):.2f} MB")
        print(f"  Output   : {dest_exe}")
        print(f"  SHA-256  : {checksum}")


if __name__ == "__main__":
    main()
