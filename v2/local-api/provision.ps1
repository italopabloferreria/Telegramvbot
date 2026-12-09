param([switch]$Smoke)
$ErrorActionPreference = 'Stop'
$wsl = Join-Path $env:SystemRoot 'System32\wsl.exe'
$name = if ($Smoke) { 'OnlyPolemicPackageSmoke' } else { 'PolemicBotApi' }
$profile = [Environment]::GetFolderPath('LocalApplicationData')
$location = Join-Path $profile ('OnlyPolemic\WSL\' + $name)
$marker = '/etc/onlypolemic-owned-distro'
$archive = Join-Path $PSScriptRoot 'alpine-minirootfs-3.25.0-x86_64.tar.gz'
$expected = '2CA566ADEC81D9E0002C2A50366C3A139236BFC9B5763165FD02809613BAB568'
if (!(Test-Path -LiteralPath $wsl)) {
    Write-Output 'WSL not available. Enable WSL 2 first and restart Windows.'
    exit 30
}
function Test-Distro([string]$command) {
    & $wsl -d $name --cd / -u root --exec /bin/sh -c $command 2>$null | Out-Null
    return $LASTEXITCODE -eq 0
}
$names = & $wsl --list --quiet 2>$null
$registered = @($names | ForEach-Object { ($_ -replace [char]0, '').Trim() }) -contains $name
if (!$Smoke -and $registered -and (Test-Distro 'test -x /usr/bin/telegram-bot-api && test -x /usr/local/bin/polemic-bot-api && id -u botapi >/dev/null')) {
    Write-Output 'Local runtime already installed. No changes made.'
    exit 0
}
if (!(Test-Path -LiteralPath $archive) -or (Get-FileHash -LiteralPath $archive).Hash -ne $expected) {
    Write-Output 'Rootfs missing or checksum mismatch.'
    exit 32
}
if (!$registered) {
    if (Test-Path -LiteralPath (Join-Path $location 'ext4.vhdx')) {
        Write-Output 'An existing WSL virtual disk was not replaced.'
        exit 33
    }
    New-Item -ItemType Directory -Path $location -Force | Out-Null
    & $wsl --import $name $location $archive --version 2
    if ($LASTEXITCODE -ne 0) { exit 30 }
    if (!(Test-Distro ('touch ' + $marker))) { exit 31 }
} elseif (!(Test-Distro ('test -f ' + $marker))) {
    Write-Output 'An existing distribution is not managed by this installer.'
    exit 33
}
$run = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'run-local.sh')).Replace("`r", "")
$launcher = [Convert]::ToBase64String([Text.Encoding]::ASCII.GetBytes($run))
$command = "mkdir -p /usr/local/bin && echo $launcher | base64 -d >/usr/local/bin/polemic-bot-api"
if (!(Test-Distro $command)) { exit 31 }
$init = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'init-local.sh')).Replace("`r", "")
$script = [Convert]::ToBase64String([Text.Encoding]::ASCII.GetBytes($init))
& $wsl -d $name --cd / -u root --exec /bin/sh -c "printf %s $script | base64 -d | /bin/sh -s"
if ($LASTEXITCODE -ne 0) { exit 31 }
& $wsl --terminate $name
if ($LASTEXITCODE -ne 0) { exit 31 }
Write-Output 'Local runtime configured.'
exit 0
