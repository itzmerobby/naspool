param(
    [Parameter(Mandatory)]
    [string] $LanIp
)
$ErrorActionPreference = 'Stop'

dotnet publish NasPool/NasPool.csproj -c Release -r linux-arm --self-contained -p:PublishSingleFile=false -o out/linux-arm
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }

ssh "root@$LanIp" "systemctl stop naspool; mkdir -p /opt/naspool"
scp -r (Get-ChildItem out/linux-arm).FullName "root@${LanIp}:/opt/naspool/"
if ($LASTEXITCODE -ne 0) { throw 'Copy failed' }

ssh "root@$LanIp" "chmod -R u=rwX,go=rX /opt/naspool && chmod +x /opt/naspool/naspool && systemctl start naspool && systemctl is-active naspool"