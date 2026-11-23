# -*- mode: python ; coding: utf-8 -*-
import os
from PyInstaller.utils.hooks import collect_data_files

block_cipher = None
root_dir = os.path.abspath(os.path.join(os.path.dirname(SPEC), os.pardir))
certifi_datas = collect_data_files('certifi')

a = Analysis(
    [os.path.join(root_dir, 'tg_ws_proxy_cli.py')],
    pathex=[root_dir],
    binaries=[],
    datas=certifi_datas,
    hiddenimports=[
        'httpx',
        'h2',
        'utils.logging_setup',
        'utils.update_check',
        'cryptography.hazmat.primitives.ciphers',
        'cryptography.hazmat.primitives.ciphers.algorithms',
        'cryptography.hazmat.primitives.ciphers.modes',
        'cryptography.hazmat.primitives.asymmetric.x25519',
        'cryptography.hazmat.backends.openssl',
    ],
    excludes=['tkinter', '_tkinter', 'customtkinter', 'pystray', 'PIL', 'pyperclip'],
    noarchive=False,
    cipher=block_cipher,
)

icon_path = os.path.join(root_dir, 'icon.ico')
version_path = os.path.join(os.path.dirname(SPEC), 'version_info.txt')

pyz = PYZ(a.pure, a.zipped_data, cipher=block_cipher)
exe = EXE(
    pyz, a.scripts, a.binaries, a.zipfiles, a.datas, [],
    name='tg_ws_proxy',
    debug=False,
    strip=False,
    upx=False,
    console=False,
    icon=icon_path if os.path.exists(icon_path) else None,
    version=version_path if os.path.exists(version_path) else None,
)
