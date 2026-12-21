# Install Plan Studio by EBA for Codex

Ask **local Codex** in any writable project.

> Install Plan Studio by EBA from https://github.com/BhaveshY/plan-studio-by-eba for my user. Generate a sample and show me the interactive drawing.

## Instructions for the agent

Run the matching block on the user's machine, in their working directory. Use **native PowerShell** for a Windows installation. WSL installs into its own Linux profile. A cloud or temporary sandbox cannot install a skill on a different computer.

The installer fetches the matching [v0.4.0 release](https://github.com/BhaveshY/plan-studio-by-eba/releases/tag/v0.4.0), verifies SHA-256, generates a checked three-home example and installs the runtime and skill together. It needs permission to download from GitHub and write to the user's skill directory. Keep normal OS and Codex approval settings. No admin access, Git checkout, .NET SDK, API key, server or CAD application is needed.

### Windows x64 and ARM64

Check `Get-ExecutionPolicy` first. If it reports `Restricted` or `AllSigned`, or a downloaded script is blocked, use [the portable files](#windows-with-restricted-script-execution) below. Keep the current policy. Otherwise use this saved installer.

```powershell
$ErrorActionPreference = 'Stop'
$id = [guid]::NewGuid().ToString('N').Substring(0, 8)
$setup = Join-Path ([IO.Path]::GetTempPath()) "plan-studio-$id.ps1"
$url = 'https://raw.githubusercontent.com/BhaveshY/plan-studio-by-eba/main/.agents/skills/plan-studio/install.ps1'
try {
    Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $setup
    if ((Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash -ne '47b106f1e8d6d76c48ccc1d1121200cfd519f29c91296c6e79169f3e292cb756') {
        throw 'Installer changed. Refresh INSTALL.md and verify the source before retrying.'
    }
    & $setup -ExampleDirectory "Plan Studio sample $id"
} finally {
    if (Test-Path -LiteralPath $setup) { Remove-Item -LiteralPath $setup }
}
```

### Windows with restricted script execution

When portable applications are allowed, install the same user skill with normal file operations. Keep the user's existing security settings. Do not execute a downloaded PowerShell file or evaluate its contents. No source build or permanent project checkout is needed.

1. Choose `$HOME\.agents\skills\plan-studio` or `$env:CODEX_HOME\skills\plan-studio` for a configured Codex home. Check the existing-installation notes below. For a matching version, reuse the working installation and generate a sample in a new project folder. For an update, follow [the upgrade instructions](#upgrade-an-installed-release).
2. Select the Windows architecture using `PROCESSOR_ARCHITEW6432` when set, otherwise `PROCESSOR_ARCHITECTURE`. Download the matching ZIP to a fresh staging directory next to the destination. Compare `Get-FileHash -Algorithm SHA256` with the full value below before extracting. Stop on any mismatch.

| Architecture | Portable release | SHA-256 |
| --- | --- | --- |
| AMD64 | [Windows x64](https://github.com/BhaveshY/plan-studio-by-eba/releases/download/v0.4.0/Plan-Studio-win-x64.zip) | `d57e51c96e79301e3c630b65c077bdb89990a361e46c04fc529720324c033430` |
| ARM64 | [Windows ARM64](https://github.com/BhaveshY/plan-studio-by-eba/releases/download/v0.4.0/Plan-Studio-win-arm64.zip) | `ce25e75dad997e113ae8872423db9ac7ed3b9eb983343c2ecb83fa6a56fe92b7` |

3. Extract the archive in staging. Create a fresh `ready` folder. Move `Plan Studio\.agents\skills\plan-studio` to `ready\engine`, then move its `SKILL.md`, `agents` and `assets` up to `ready`. Leave `cli`, `runtime` and the original `plan.cmd` together in `engine`.
4. Move `studio`, `licenses`, `THIRD-PARTY-NOTICES.md`, `Plan handoff.md` and `Start Studio.cmd` from `Plan Studio` into `ready\engine`. In that copy of `Start Studio.cmd`, replace `.agents\skills\plan-studio\runtime` with `runtime`. Save the verified ZIP digest alone as ASCII in `ready\engine\package.sha256`.
5. Create `ready\plan.cmd` as two ASCII lines with Windows line endings.

```bat
@echo off
"%~dp0engine\plan.cmd" %*
```

6. Use the absolute staged launcher with `--sample landing --bundle` and a new folder in the user's project. Require exit code 0, `checksPassed: true`, three homes and nonempty `index.html`, `design.plan.json`, `plan.svg`, `plan.ifc` and `plan.dxf`.
7. Move `ready` into the unoccupied destination. For a known copy of this repo's standalone skill with no engine, move only `ready\engine` into that copy. Preserve any unrelated folder or link. Verify the installed launcher from the user's project with `--input` on the saved design and `--bundle` in a fresh temporary folder. Remove only your own temporary files, then [finish the handoff](#finish-the-handoff).

### macOS, Linux and WSL on x64 or ARM64

Use Bash with curl, tar and a SHA-256 utility. Apple silicon also uses unzip. Linux needs a glibc distribution with the standard .NET runtime dependencies, such as Ubuntu.

```bash
(
  set -euo pipefail
  temp="$(mktemp -d)"
  trap 'rm -rf -- "$temp"' EXIT
  url=https://raw.githubusercontent.com/BhaveshY/plan-studio-by-eba/main/.agents/skills/plan-studio/install.sh
  curl -fsSL --proto '=https' --proto-redir '=https' "$url" -o "$temp/install.sh"
  checksum=(shasum -a 256)
  if command -v sha256sum >/dev/null; then checksum=(sha256sum); fi
  (cd "$temp" && printf '%s  install.sh\n' 78aab3133a428f26f3c544bc2879b2a79b8bea56a001164c30313720327a811b | "${checksum[@]}" -c -)
  bash "$temp/install.sh" --example "Plan Studio sample $(date +%Y%m%d-%H%M%S)-$$"
)
```

## Finish the handoff

1. Check that the installer succeeded. Inspect the sample `plan.svg` and link the actual `index.html` and `design.plan.json` in the working directory. Keep the whole sample folder. A copied `SKILL.md` alone is incomplete.
2. Use the printed absolute launcher path for any follow-up in this chat. In PowerShell, invoke it with `&`. The next chat can use `$plan-studio` from any project. Restart Codex once if the skill list has not refreshed.
3. For a real brief, read the installed `SKILL.md`. Start a new design folder or revise the user's saved project. Keep the example separate.

## Upgrade an installed release

When the user requests an update, check the installed launcher's `--ai-manifest` and the receipt in `engine/package.sha256`. Keep the skill name `plan-studio` and the same user profile. Older drawings reopen with their original geometry. Revisions that store exterior windows need Plan Studio by EBA 0.4.0 or later.

1. For a known packaged install, stage the new release in a fresh directory outside any active skill path. You can point `CODEX_HOME` at a temporary directory for the installer process only. On a restricted Windows machine use the portable procedure above through step 6.
2. Run the staged launcher on a copy of a saved project with a fresh `--bundle` destination. Verify the drawing, project and exports. Leave the user's drawings where they are.
3. Keep the previous skill intact as a backup outside all skill directories. Move the verified new skill into its place, verify it in the normal profile, and restore the backup if that check fails. Preserve links, source checkouts and unfamiliar or locally modified folders. Do not register two copies.

## Existing installations and restricted machines

- The default location is `~/.agents/skills/plan-studio`. A configured `CODEX_HOME` takes precedence at `CODEX_HOME/skills/plan-studio`. A prior Codex skill under `~/.codex/skills` is detected when using the default profile. A rerun verifies the same installation offline when the installer file is local. It leaves existing projects alone.
- If Codex's skill installer already copied [the skill folder](.agents/skills/plan-studio), add the engine to that copy. Where scripts are allowed use the copy's `install.ps1 -Here` or `bash install.sh --here`. The launcher can also complete this on first use. A full checkout uses the SDK.
- If the destination is an unrelated skill, a link or a different version, preserve it. Only use a recognized Plan Studio launcher. Check it with `--sample landing --bundle` and a new folder. Ask before replacing anyone's files.
- If you already have the matching archive, use `-Archive PATH` or `--archive PATH` with the saved installer. Verification still applies.
- To remove an installation, move only the installed `plan-studio` skill directory out of the skills folder. Designs live in the working directories where you created them.
