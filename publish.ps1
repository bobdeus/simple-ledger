# Builds both applications as standalone, single-file Windows executables into .\dist
# Nothing needs to be installed on the computer that runs them.

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$dist = Join-Path $root 'dist'

New-Item -ItemType Directory -Path $dist -Force | Out-Null

foreach ($app in 'Ledger.App', 'Portage.App') {
    Write-Host "Publishing $app ..."
    dotnet publish (Join-Path $root "src\$app") -c Release -o (Join-Path $dist $app) --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw "Publishing $app failed." }
}

Copy-Item (Join-Path $dist 'Ledger.App\SimpleLedger.exe') $dist -Force
Copy-Item (Join-Path $dist 'Portage.App\Portage.exe') $dist -Force
Remove-Item (Join-Path $dist 'Ledger.App'), (Join-Path $dist 'Portage.App') -Recurse -Force

Get-ChildItem $dist -Filter *.exe | ForEach-Object {
    '{0,-20} {1,8:N1} MB' -f $_.Name, ($_.Length / 1MB)
}
