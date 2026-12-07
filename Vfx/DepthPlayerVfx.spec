# -*- mode: python ; coding: utf-8 -*-
from pathlib import Path
import sys

from PyInstaller.utils.hooks import collect_all, copy_metadata


root = Path(SPECPATH)
datas = [(str(root / "THIRD_PARTY_NOTICES.md"), ".")]
datas += [(str(path), "licenses") for path in sorted((root / "licenses").glob("*.txt"))]
for document in ("FEATURES.md", "BUILD.md"):
    path = root / document
    if path.is_file():
        datas.append((str(path), "."))

python_license = Path(sys.base_prefix) / "LICENSE.txt"
if python_license.is_file():
    datas.append((str(python_license), "licenses/python"))

binaries = []
hiddenimports = []
for module in ("OpenImageIO", "PyOpenColorIO", "av", "glcontext"):
    module_datas, module_binaries, module_imports = collect_all(module)
    datas += module_datas
    binaries += module_binaries
    hiddenimports += module_imports

for distribution in (
    "OpenImageIO", "opencolorio", "av", "numpy", "pillow", "moderngl", "glcontext",
    "PySide6", "PySide6_Essentials", "PySide6_Addons", "shiboken6", "PyInstaller",
):
    datas += copy_metadata(distribution)

analysis = Analysis(
    [str(root / "main.py")],
    pathex=[str(root)],
    binaries=binaries,
    datas=datas,
    hiddenimports=hiddenimports,
    excludes=[
        "tkinter", "PySide6.QtWebEngineCore", "PySide6.QtWebEngineWidgets",
        "PySide6.QtWebEngineQuick", "PySide6.QtPdf", "PySide6.QtPdfWidgets",
    ],
)
archive = PYZ(analysis.pure)
application = EXE(
    archive,
    analysis.scripts,
    [],
    exclude_binaries=True,
    name="DepthPlayerVfx",
    console=False,
    upx=False,
    icon=str(root.parent / "Images" / "SuPlayer.ico"),
)
bundle = COLLECT(application, analysis.binaries, analysis.datas, upx=False, name="DepthPlayerVfx")
