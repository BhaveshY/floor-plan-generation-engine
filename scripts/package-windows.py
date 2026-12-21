"""Build a portable Codex project with a verified Microsoft Windows runtime."""
import argparse
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import tempfile
import urllib.request
import zipfile


ROOT = Path(__file__).resolve().parents[1]
SKILL = Path(".agents/skills/plan-studio")
DOTNET = ROOT / ".dotnet" / ("dotnet.exe" if (ROOT / ".dotnet/dotnet.exe").exists() else "dotnet")
# SHA-512 from Microsoft's dotnet/release-metadata/8.0/releases.json.
VERSION = "8.0.34"
HASHES = {
    "x64": "c19f5562ffff4dcbf4781e85d0d4601d7d5b557bdbdc3ebdeeeef0c87f5a1f6075cb8b47d230d385918309440bc12387b70b595305b492dc4d71bd40c7b17b01",
    "arm64": "cf3ca050c89accc87857fc1a951efbe909a20a9199e31032234fed382d0bf23187a1bf6f2b10aeb91f8dbb18437036c4a4d97c3d65328914fb669e2a8b5b04c9",
}


def runtime(arch, cache, target):
    name = f"aspnetcore-runtime-{VERSION}-win-{arch}.zip"
    archive = cache / name
    if not archive.is_file():
        url = f"https://builds.dotnet.microsoft.com/dotnet/aspnetcore/Runtime/{VERSION}/{name}"
        with urllib.request.urlopen(url, timeout=120) as response, archive.open("wb") as file:
            shutil.copyfileobj(response, file)
    if hashlib.sha512(archive.read_bytes()).hexdigest() != HASHES[arch]:
        raise ValueError(f"Microsoft runtime checksum mismatch for {archive}")
    with zipfile.ZipFile(archive) as source:
        for path in ("dotnet.exe", "LICENSE.txt", "ThirdPartyNotices.txt", f"host/fxr/{VERSION}/hostfxr.dll",
                     f"shared/Microsoft.NETCore.App/{VERSION}/coreclr.dll",
                     f"shared/Microsoft.AspNetCore.App/{VERSION}/Microsoft.AspNetCore.App.deps.json"):
            source.getinfo(path)
        source.extractall(target)


def windows_text(path, text):
    path.write_bytes(text.replace("\n", "\r\n").encode("utf-8"))


def publish(dotnet, project, stage, target):
    source = stage / project
    subprocess.run([dotnet, "publish", ROOT / project, "-c", "Release", "--no-self-contained",
                    "-p:UseAppHost=false", "--nologo", "-o", source], cwd=ROOT, check=True)
    target.mkdir(parents=True)
    for pattern in ("*.dll", "FloorPlanGeneration*.json",
                    "schemas/*.json", "samples/floor-plan-generation/*.json"):
        for path in source.glob(pattern):
            dest = target / path.relative_to(source)
            dest.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(path, dest)


def package(arch, cache):
    dotnet = DOTNET if DOTNET.exists() else "dotnet"
    output = ROOT / "outputs"
    output.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=output) as temp:
        stage = Path(temp)
        project = stage / "Plan Studio"
        skill = project / SKILL
        runtime(arch, cache or stage, skill / "runtime")
        publish(dotnet, "FloorPlanGeneration.Cli", stage, skill / "cli")
        publish(dotnet, "FloorPlanGeneration.Web", stage, project / "studio")
        # Omit private fonts and user-supplied media from the optional local editor.
        static = stage / "FloorPlanGeneration.Web/wwwroot"
        for pattern in ("*.js", "*.html", "*.css", "vendor/*.js", "fonts/InterVariable.woff2"):
            for path in static.glob(pattern):
                dest = project / "studio/wwwroot" / path.relative_to(static)
                dest.parent.mkdir(parents=True, exist_ok=True)
                shutil.copyfile(path, dest)
        shutil.copyfile(ROOT / "THIRD-PARTY-NOTICES.md", project / "THIRD-PARTY-NOTICES.md")
        shutil.copytree(ROOT / "licenses", project / "licenses")
        windows_text(project / "Plan handoff.md", (ROOT / "docs/plan-handoff.md").read_text(encoding="utf-8"))
        (skill / "agents").mkdir()
        (skill / "assets").mkdir()
        for item in ("SKILL.md", "agents/openai.yaml", "assets/mark.svg", "plan.cmd"):
            windows_text(skill / item, (ROOT / SKILL / item).read_text(encoding="utf-8"))
        windows_text(project / "Start Studio.cmd", (ROOT / "scripts/start-studio.cmd").read_text(encoding="utf-8"))
        windows_text(project / "Read me.txt", (ROOT / "docs/windows.txt").read_text(encoding="utf-8"))
        windows_text(project / "AGENTS.md", (
            "# Plan Studio by EBA\n\n"
            "For floor plans, read .agents/skills/plan-studio/SKILL.md. Run its plan.cmd from this project using native Windows PowerShell.\n"
            "Save each revision in a new project subfolder. Leave the bundled Example and toolkit intact.\n"
            "Show the sketch and link the offline index.html. Keep design.plan.json for follow-up edits.\n"
        ))
        example = subprocess.check_output([dotnet, skill / "cli/FloorPlanGeneration.Cli.dll", "--sample", "campus",
                                           "--bundle", "Example"], cwd=project)
        if not json.loads(example)["checksPassed"] or not (project / "Example/index.html").is_file():
            raise ValueError("Waterside export failed")
        name = f"Plan-Studio-win-{arch}.zip"
        with zipfile.ZipFile(stage / name, "w", zipfile.ZIP_DEFLATED) as archive:
            for path in sorted(project.rglob("*")):
                if path.is_file() and path.name != ".DS_Store" and not path.name.startswith("._"):
                    archive.write(path, path.relative_to(stage))
        (stage / name).replace(output / name)
        print(output / name)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--arch", choices=HASHES, default="x64")
    parser.add_argument("--runtime-dir", type=Path, help="Reuse a downloaded ASP.NET Core runtime ZIP from this directory")
    args = parser.parse_args()
    package(args.arch, args.runtime_dir)
