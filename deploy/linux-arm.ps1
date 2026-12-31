param(
    [Parameter(Mandatory)]
    [string] $LanIp,
    [string] $ReleaseConfig = 'Release'
)
$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..')

$out = 'out/linux-arm'
$stage = '/var/tmp/naspool-deploy'

function Assert-Ok($step) {
    if ($LASTEXITCODE -ne 0) { throw "$step failed" }
}

if (Test-Path $out) { Remove-Item -Recurse -Force $out }
foreach ($project in 'Daemon', 'Cli', 'Watcher') {
    dotnet publish "NasPool.$project/NasPool.$project.csproj" -c "$ReleaseConfig" -o $out
    Assert-Ok "Building $project"
}

ssh "root@$LanIp" "rm -rf $stage && mkdir -p -m 700 $stage/app"
Assert-Ok 'Preparing the box'
scp -r (Get-ChildItem $out).FullName "root@${LanIp}:$stage/app/"
Assert-Ok 'Copying the build'
scp deploy/install.sh deploy/stop.sh "root@${LanIp}:$stage/"
Assert-Ok 'Copying the scripts'

ssh -t "root@$LanIp" "sed -i 's/\r$//' $stage/*.sh && sudo bash $stage/install.sh"
Assert-Ok 'Install'
