# Builds for 32-bit ARM Linux, uploads to the box and runs deploy/install.sh there.
# Usage:  .\deploy\linux-arm.ps1 192.168.1.8
param(
    [Parameter(Mandatory)]
    [string] $LanIp
)
$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..')

$out = 'out/linux-arm'
$stage = '/var/tmp/naspool-deploy'

function Assert-Ok($step) {
    if ($LASTEXITCODE -ne 0) { throw "$step failed" }
}

if (Test-Path $out) { Remove-Item -Recurse -Force $out }
dotnet publish NasPool/NasPool.csproj -c Release -o $out
Assert-Ok 'Build'

ssh "root@$LanIp" "rm -rf $stage && mkdir -p -m 700 $stage/app"
Assert-Ok 'Preparing the box'
scp -r (Get-ChildItem $out).FullName "root@${LanIp}:$stage/app/"
Assert-Ok 'Copying the build'
scp deploy/install.sh deploy/stop.sh "root@${LanIp}:$stage/"
Assert-Ok 'Copying the scripts'

ssh -t "root@$LanIp" "sed -i 's/\r$//' $stage/*.sh && sudo bash $stage/install.sh"
Assert-Ok 'Install'
