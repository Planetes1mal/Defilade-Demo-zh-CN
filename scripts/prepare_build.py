"""下载构建所需的固定版本，所有缓存都留在本仓库的 tools 目录中。"""

import hashlib
from io import BytesIO
from pathlib import Path
import sys
from urllib.request import Request, urlopen
from zipfile import ZipFile

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "native" / "full"))
from build_payload import PINNED, RELEASE, SOURCE, TOOLS

COMMIT = "6385071da1bee95e7a7fe9158edd80fc3cd2a9bd"
PROJECT_URL = "https://github.com/Minidoracat/Defilade_zh"
WHEEL = "polib-1.2.0-py2.py3-none-any.whl"
WHEEL_URL = "https://files.pythonhosted.org/packages/6b/99/45bb1f9926efe370c6dbe324741c749658e44cb060124f28dad201202274/" + WHEEL
WHEEL_SHA = "1c77ee1b81feb31df9bca258cbc58db1bbb32d10214b173882452c73af06d62d"


def matches(path, expected):
    return path.is_file() and hashlib.sha256(path.read_bytes()).hexdigest() == expected


def download(url):
    print(f"正在下载 {url}", flush=True)
    with urlopen(Request(url, headers={"User-Agent": "Defilade-Demo-ZH-build"}), timeout=90) as response:
        return response.read()


def save_verified(path, data, expected):
    if hashlib.sha256(data).hexdigest() != expected:
        raise ValueError(f"下载内容的 SHA-256 不符：{path.name}")
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(data)


def main():
    for path, url, expected in (
        (RELEASE, PROJECT_URL + "/releases/download/v0.2.4/" + RELEASE.name, PINNED[RELEASE]),
        (TOOLS / WHEEL, WHEEL_URL, WHEEL_SHA),
    ):
        if not matches(path, expected):
            save_verified(path, download(url), expected)

    missing = [path for path in PINNED if path != RELEASE and not matches(path, PINNED[path])]
    if missing:
        url = "https://codeload.github.com/Minidoracat/Defilade_zh/zip/" + COMMIT
        with ZipFile(BytesIO(download(url))) as archive:
            for path in missing:
                member = "Defilade_zh-" + COMMIT + "/" + path.relative_to(SOURCE).as_posix()
                save_verified(path, archive.read(member), PINNED[path])
    print("构建依赖校验通过。")


if __name__ == "__main__":
    main()
