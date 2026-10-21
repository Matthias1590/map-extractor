$ErrorActionPreference = 'Stop'
$revision = '990d4d7d4e0340a75a14323436d55568f1415e00'
$dependency = Join-Path $PSScriptRoot 'vendor/CUE4Parse'
if (!(Test-Path -LiteralPath $dependency)) {
    git clone https://github.com/FabianFG/CUE4Parse.git $dependency
    if ($LASTEXITCODE -ne 0) { throw 'CUE4Parse clone failed.' }
    git -C $dependency checkout --detach $revision
    if ($LASTEXITCODE -ne 0) { throw 'CUE4Parse checkout failed.' }
}
$actual = git -C $dependency rev-parse HEAD
if ($LASTEXITCODE -ne 0 -or $actual -ne $revision) { throw "Expected CUE4Parse revision $revision; found $actual. Preserve your dependency changes before replacing this checkout." }
Write-Host "CUE4Parse ready at $revision"
