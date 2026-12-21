"""Bundle the same published, framework-dependent managed files for WSL, Linux and Intel Mac."""

import argparse
import gzip
import hashlib
from pathlib import Path
import tarfile
import tempfile
import urllib.request
import zipfile


OUTPUT = Path(__file__).resolve().parents[1] / "outputs"
# SHA-512 from Microsoft's dotnet/release-metadata/8.0/releases.json.
VERSION = "8.0.34"
HASHES = {
    "linux-x64": "ecf5b14d8a7ec32a3662f131e74c40f9003534e98b24c682c07c0d68f653d08fb1d67c9b3497efdd3d2790179cbeda9fc80b1f88736964411719d94feada9533",
    "linux-arm64": "347c0bf1e5c1e500c15a7e45bddd2f7a54aea1965b0aae187a5f0f21483e365d8dcadd1c6166916bcc88561ef59a808b09e0c0e8ca894e6f946df0ba668fb92e",
    "osx-x64": "2f7d6e0fa6fbb1d2db7808a9d98434daf089fec6546ce6ddea8c7cb9dacec15916469cf335213f24ec9062a61c5d43361d49e020631fd5e1e3212d8def80faa6",
}


def add(bundle, name, size, mode, source):
    # Never publish local machine names, user IDs, timestamps or extended attributes.
    info = tarfile.TarInfo(name)
    info.size = size
    info.mode = 0o755 if mode & 0o111 else 0o644
    with source:
        bundle.addfile(info, source)


def package(rid, cache):
    name = f"aspnetcore-runtime-{VERSION}-{rid}.tar.gz"
    output = OUTPUT / f"Plan-Studio-{rid}.tar.gz"
    with tempfile.TemporaryDirectory(dir=OUTPUT) as folder:
        runtime = (cache or Path(folder)) / name
        if not runtime.exists():
            urllib.request.urlretrieve(f"https://builds.dotnet.microsoft.com/dotnet/aspnetcore/Runtime/{VERSION}/{name}", runtime)
        if hashlib.sha512(runtime.read_bytes()).hexdigest() != HASHES[rid]:
            raise ValueError(f"Microsoft runtime checksum mismatch for {runtime}")
        # The Mac build has no apphost or native dependencies outside runtime/.
        temp = Path(folder) / output.name
        with gzip.GzipFile(temp, "wb", mtime=0) as stream, tarfile.open(fileobj=stream, mode="w") as bundle:
            with zipfile.ZipFile(OUTPUT / "Plan-Studio-osx-arm64.zip") as app:
                app.getinfo("Plan Studio/cli/FloorPlanGeneration.Cli.dll")
                for member in app.infolist():
                    if not member.is_dir() and not member.filename.startswith("Plan Studio/runtime/"):
                        add(bundle, member.filename, member.file_size, member.external_attr >> 16, app.open(member))
            with tarfile.open(runtime) as files:
                for member in files:
                    if member.isfile():
                        path = member.name.removeprefix("./")
                        add(bundle, "Plan Studio/runtime/" + path, member.size, member.mode, files.extractfile(member))
        temp.replace(output)
    print(output)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("rid", choices=HASHES)
    parser.add_argument("--runtime-dir", type=Path)
    args = parser.parse_args()
    package(args.rid, args.runtime_dir)
