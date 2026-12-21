# Windows PowerShell 5.1 or PowerShell 7. Run as the current Codex user.
[CmdletBinding()]
param(
    [string]$ExampleDirectory,
    [string]$Archive,
    [switch]$Here
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$version = 'v0.4.0'
$arch = $env:PROCESSOR_ARCHITEW6432
if (!$arch) { $arch = $env:PROCESSOR_ARCHITECTURE }
switch ($arch) {
    'AMD64' {
        $package = 'Plan-Studio-win-x64.zip'
        $digest = 'd57e51c96e79301e3c630b65c077bdb89990a361e46c04fc529720324c033430'
    }
    'ARM64' {
        $package = 'Plan-Studio-win-arm64.zip'
        $digest = 'ce25e75dad997e113ae8872423db9ac7ed3b9eb983343c2ecb83fa6a56fe92b7'
    }
    default { throw 'Use native Windows PowerShell on x64 or ARM64 Windows.' }
}

# A standalone copy made by the Codex skill installer can be completed in place.
$legacy = Join-Path $HOME '.codex\skills\plan-studio'
$target = Join-Path $HOME '.agents\skills\plan-studio'
if ($Here) {
    $target = $PSScriptRoot
} elseif ($env:CODEX_HOME) {
    $target = Join-Path $env:CODEX_HOME 'skills\plan-studio'
} elseif (!(Test-Path -LiteralPath $target) -and (Test-Path -LiteralPath $legacy)) {
    $target = $legacy
}
$target = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($target)
$engine = Join-Path $target 'engine'
$receipt = Join-Path $engine 'package.sha256'
$launcher = Join-Path $target 'plan.cmd'
$present = Test-Path -LiteralPath $target
if ($present) {
    $item = Get-Item -LiteralPath $target -Force
    if (!$item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Kept existing file or link at $target. Check it before installing."
    }
    if (!(Test-Path -LiteralPath (Join-Path $target 'SKILL.md') -PathType Leaf) -or
        !(Test-Path -LiteralPath $launcher -PathType Leaf)) {
        throw "Kept unrelated folder at $target."
    }
}
$installed = Test-Path -LiteralPath $receipt -PathType Leaf
if ($installed) {
    if ((Get-Content -LiteralPath $receipt -Raw).Trim() -ne $digest) {
        throw "Kept a different installed version in $target. Move it aside before switching versions."
    }
} elseif ($present) {
    $bootstrap = Join-Path $target 'install.ps1'
    if ((Test-Path -LiteralPath $engine) -or !(Test-Path -LiteralPath $bootstrap -PathType Leaf) -or
        !(Select-String -LiteralPath $bootstrap -SimpleMatch $digest -Quiet) -or
        !(Select-String -LiteralPath $launcher -SimpleMatch 'engine\plan.cmd' -Quiet) -or
        (Test-Path -LiteralPath (Join-Path $target '..\..\..\FloorPlanGeneration.Cli\FloorPlanGeneration.Cli.csproj'))) {
        throw "Kept existing skill at $target. Install into a clean profile or keep using the existing launcher."
    }
} elseif ($Here) {
    throw 'Use -Here only from a copied Plan Studio skill.'
}

if ($ExampleDirectory) {
    $ExampleDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ExampleDirectory)
    if (Test-Path -LiteralPath $ExampleDirectory) { throw "Choose a new example directory. Kept $ExampleDirectory." }
}

function New-Example([string]$Command, [string]$Folder) {
    $result = & $Command --sample landing --bundle $Folder | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0 -or $result.status -ne 'succeeded' -or !$result.checksPassed -or $result.units -ne 3) {
        throw "The example failed its design checks. Inspect the output in $Folder."
    }
    foreach ($file in 'index.html','design.plan.json','plan.svg','plan.ifc','plan.dxf') {
        if ((Get-Item -LiteralPath (Join-Path $Folder $file)).Length -eq 0) { throw "Empty example file $file." }
    }
}

# Stage next to the destination so the final rename never crosses volumes.
$parent = Split-Path -Parent $target
$stage = Join-Path $parent ('.plan-' + [guid]::NewGuid().ToString('N').Substring(0,12))
New-Item -ItemType Directory -Path $stage | Out-Null
try {
    if (!$installed) {
        $zip = Join-Path $stage $package
        if ($Archive) {
            Copy-Item -LiteralPath $Archive -Destination $zip
        } else {
            $url = "https://github.com/BhaveshY/plan-studio-by-eba/releases/download/$version/$package"
            Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $zip
        }
        if ((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ne $digest) {
            throw "SHA-256 mismatch for $package. Discarding the download."
        }
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [IO.Compression.ZipFile]::ExtractToDirectory($zip, $stage)
        $portable = Join-Path $stage 'Plan Studio'
        $ready = Join-Path $stage 'ready'
        $payload = Join-Path $ready 'engine'
        New-Item -ItemType Directory -Path $ready | Out-Null
        [IO.Directory]::Move((Join-Path $portable '.agents\skills\plan-studio'), $payload)
        foreach ($name in 'SKILL.md','agents','assets') {
            Move-Item -LiteralPath (Join-Path $payload $name) -Destination $ready
        }
        foreach ($name in 'studio','licenses','THIRD-PARTY-NOTICES.md','Plan handoff.md') {
            Move-Item -LiteralPath (Join-Path $portable $name) -Destination $payload
        }
        $start = Get-Content -LiteralPath (Join-Path $portable 'Start Studio.cmd') -Raw
        $start.Replace('.agents\skills\plan-studio\runtime','runtime') |
            Set-Content -LiteralPath (Join-Path $payload 'Start Studio.cmd') -Encoding Ascii
        $digest | Set-Content -LiteralPath (Join-Path $payload 'package.sha256') -Encoding Ascii
        '@echo off','"%~dp0engine\plan.cmd" %*' | Set-Content -LiteralPath (Join-Path $ready 'plan.cmd') -Encoding Ascii

        New-Example (Join-Path $ready 'plan.cmd') (Join-Path $stage 'proof')
        if ($present) {
            [IO.Directory]::Move($payload, $engine)
        } else {
            [IO.Directory]::Move($ready, $target)
        }
    }

    if ($ExampleDirectory) {
        New-Example $launcher $ExampleDirectory
        Write-Output "Drawing: $(Join-Path $ExampleDirectory 'index.html')"
        Write-Output "Editable project: $(Join-Path $ExampleDirectory 'design.plan.json')"
    } elseif ($installed -or $present) {
        New-Example $launcher (Join-Path $stage 'check')
    }
    Write-Output "Plan Studio by EBA $version is ready. Launcher: $launcher"
} finally {
    Remove-Item -LiteralPath $stage -Force -Recurse
}
