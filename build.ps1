$ErrorActionPreference = "Stop"
$python = (Get-Command python -ErrorAction Stop).Source
& $python "$PSScriptRoot\build_installer.py"
exit $LASTEXITCODE

