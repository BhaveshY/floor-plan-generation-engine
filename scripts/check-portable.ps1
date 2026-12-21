# Run from the extracted Windows folder or supply the installed launcher.
# Outputs are retained for independent IFC comparison.
param(
    [string]$Output = "Review package",
    [string]$Launcher = '.\.agents\skills\plan-studio\plan.cmd'
)

$ErrorActionPreference = 'Stop'
$plan = (Resolve-Path -LiteralPath $Launcher).Path
if (Test-Path -LiteralPath $Output) { throw 'Choose a new output directory.' }
New-Item -ItemType Directory -Path $Output | Out-Null
Push-Location -LiteralPath $Output
try {
    function Invoke-Design {
        param([string]$Folder, [string[]]$Options)
        $result = & $plan @Options --bundle $Folder | ConvertFrom-Json
        if ($LASTEXITCODE -ne 0 -or $result.status -notin 'succeeded','review') {
            throw "$Folder failed. $($result.diagnostics[0].message)"
        }
        foreach ($file in 'index.html',$result.sketch) {
            if ($file -and -not (Test-Path -LiteralPath (Join-Path $Folder $file))) { throw "$Folder missing $file" }
        }
        return $result
    }

    $landing = Invoke-Design 'Landing' @('--sample','landing')
    $move = @('--input','Landing\design.plan.json','--move','unit-02-bedroom-1.east=0.30')
    $blocked = & $plan @move --bundle 'Blocked' | ConvertFrom-Json
    if ($LASTEXITCODE -ne 2 -or $blocked.diagnostics[0].code -ne 'move.access' -or (Test-Path 'Blocked')) {
        throw 'A bedroom edit must not reroute the living room through the kitchen'
    }
    $lock = @('--keep','cores','--keep','unit-01','--keep','unit-03','--keep','facade')
    $paired = Invoke-Design 'Paired' ($move + @('--move','unit-02-foyer-1.east=0.30') + $lock)
    $again = Invoke-Design 'Reopened' @('--input','Paired\design.plan.json')
    $model = Get-Content -LiteralPath 'Reopened\plan.model.json' -Raw -Encoding UTF8 | ConvertFrom-Json
    $before = Get-Content -LiteralPath 'Landing\plan.model.json' -Raw -Encoding UTF8 | ConvertFrom-Json
    $windows = @($before.openings | Where-Object { $_.kind -eq 'window' })
    $afterWindows = @($model.openings | Where-Object { $_.kind -eq 'window' })
    if ($windows.Count -ne 8 -or ($windows | ConvertTo-Json -Depth 6) -ne ($afterWindows | ConvertTo-Json -Depth 6)) {
        throw 'A bedroom edit changed the exterior windows'
    }
    $passage = $model.openings | Where-Object { $_.id -eq 'door-unit-02-living-1' }
    if (($passage.connectsSpaces -join ',') -ne 'unit-02-foyer-1,unit-02-living-1' -or [Math]::Abs($passage.width - .91) -gt .00001) {
        throw 'Original foyer passage changed'
    }
    foreach ($file in 'plan.model.json','plan.ifc','plan.dxf') {
        if ((Get-FileHash -LiteralPath "Paired\$file").Hash -ne (Get-FileHash -LiteralPath "Reopened\$file").Hash) {
            throw "Reopening changed $file"
        }
    }
    Write-Output 'The bedroom revision retained direct foyer access and reopened with identical exports.'
    $campus = Invoke-Design 'Waterside 01' @('--sample','campus')
    if ($campus.units -ne 162 -or $campus.storeys -ne 31) { throw 'Unexpected campus schedule' }
    $options = @('--input','Waterside 01\design.plan.json','--level','B/03-07','--variant-id','variant-02','--keep','cores','--keep','grid')
    $preview = & $plan @options --preview | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0 -or $preview.scope.Count -ne 5 -or (Test-Path -LiteralPath 'preview')) { throw 'Preview failed' }
    $next = Invoke-Design 'Waterside 02' $options
    if (($preview.scope.level -join ',') -ne ($next.scope.level -join ',') -or $next.units -ne 162) { throw 'Scope changed' }
    if ($next.floorType -ne 'B-03-07') { throw 'Changed the wrong floor' }
    Write-Output "Campus preview and change passed for $($next.scope.level -join ', ')"
    $conflict = & $plan @options --bundle 'Waterside 02' | ConvertFrom-Json
    if ($LASTEXITCODE -ne 2 -or $conflict.diagnostics[0].code -ne 'bundle.exists') { throw 'Expected existing folder protection' }

    & $plan --write-sample practice-office --output "My office.json"
    if ($LASTEXITCODE -ne 0) { throw 'Office export failed' }
    $originalHome = Invoke-Design 'Home 01' @('--sample','landing','--office','My office.json','--approve','unit-01=west')
    $edit = Invoke-Design 'Home 02' @('--input','Home 01\design.plan.json','--convert','unit-02=two_bed','--keep','unit-01')
    if ($originalHome.units -ne 3 -or $edit.options[0].metrics.mix.two_bed -ne 1) { throw 'Apartment conversion failed' }

    foreach ($type in 'dxf','ifc') {
        $survey = Invoke-Design "Survey $type" @('--survey',"Home 01\plan.$type")
        if ($survey.reviewCount -ne 0 -or $survey.outlines -ne 1) { throw "Survey failed on $type" }
        $restored = Invoke-Design "Restored $type" @('--input',"Survey $type\brief.json",'--mix','one_bed=2','--mix','three_bed=1')
        if ($restored.units -ne 3 -or $restored.areaM2 -ne 252) { throw "Survey round trip failed on $type" }
    }
    Write-Output 'Office standard, single-home conversion and IFC and DXF round trips passed.'
    $district = Invoke-Design 'Riverside' @('--sample','riverside')
    if ($district.units -ne 1856 -or $district.rooms -ne 9516 -or $district.checks.fitMisses -ne 0) { throw 'Unexpected Riverside schedule' }
    $change = @('--input','Riverside\design.plan.json','--level','B02/03-07','--convert','unit-13=studio','--keep','cores','--keep','grid')
    $converted = Invoke-Design 'Riverside 02' $change
    if ($converted.scope.Count -ne 5 -or $converted.checks.mix.studio -ne $district.checks.mix.studio + 5) { throw 'Unexpected mix' }
    Write-Output "PowerShell $($PSVersionTable.PSVersion) generated $($district.storeys) storeys and $($district.units) homes."
} finally {
    Pop-Location
}
