param(
    [Parameter(Mandatory)][string]$Iscc,
    [string]$Dotnet = 'dotnet',
    [string]$AlpineArchive = '',
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '../dist/release')
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$compiler = (Resolve-Path -LiteralPath $Iscc).Path
$staging = Join-Path ([IO.Path]::GetTempPath()) ('OnlyPolemicBuild-' + [guid]::NewGuid().ToString('N'))
$payload = Join-Path $staging 'app'
$helper = Join-Path $payload 'local-api'
[void](New-Item -ItemType Directory -Path $staging,$OutputDirectory -Force)
$target = Join-Path $staging 'alpine-minirootfs-3.25.0-x86_64.tar.gz'
$file = 'https://dl-cdn.alpinelinux.org/alpine/v3.25/releases/x86_64/alpine-minirootfs-3.25.0-x86_64.tar.gz'
$sha = '2CA566ADEC81D9E0002C2A50366C3A139236BFC9B5763165FD02809613BAB568'
if ($AlpineArchive) { Copy-Item -LiteralPath $AlpineArchive -Destination $target }
else { Invoke-WebRequest -Uri $file -OutFile $target }
if ((Get-FileHash -LiteralPath $target).Hash -ne $sha) { throw 'Alpine minirootfs: SHA-256 mismatch.' }
& $Dotnet publish (Join-Path $root 'src/TelegramPoster.Desktop') -c Release -r win-x64 --self-contained true -o $payload
if ($LASTEXITCODE) { throw "dotnet publish failed with exit code $LASTEXITCODE." }
[void](New-Item -ItemType Directory -Path $helper)
foreach ($name in @('provision.ps1','init-local.sh','run-local.sh')) {
    Copy-Item -LiteralPath (Join-Path $root "local-api/$name") -Destination $helper
}
Copy-Item -LiteralPath $target -Destination $helper
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'PRIMEIROS-PASSOS.txt') -Destination $payload
$out = (Resolve-Path -LiteralPath $OutputDirectory).Path
& $compiler /Qp "/DPayload=$payload" "/O$out" (Join-Path $PSScriptRoot 'OnlyPolemic.iss')
if ($LASTEXITCODE) { throw "Inno Setup failed with exit code $LASTEXITCODE." }
$installer = Get-Item -LiteralPath (Join-Path $out 'OnlyPolemic-Setup-2.1.0-win-x64.exe')
$hash = (Get-FileHash -LiteralPath $installer.FullName).Hash
"$hash  $($installer.Name)" | Set-Content -LiteralPath "$($installer.FullName).sha256" -Encoding ascii
$installer
