$ErrorActionPreference = 'Stop'
$name = 'OnlyPolemicPackageSmoke'
$wsl = Join-Path $env:SystemRoot 'System32\wsl.exe'
$s = [Diagnostics.ProcessStartInfo]::new($wsl)
$s.UseShellExecute = $false
$s.CreateNoWindow = $true
$s.RedirectStandardInput = $true
foreach ($a in @('-d', $name, '--cd', '/', '-u', 'botapi', '--exec', '/usr/local/bin/polemic-bot-api', '18081')) {
    $s.ArgumentList.Add($a)
}
$child = [Diagnostics.Process]::Start($s)
try {
    # Syntactically valid placeholders only. The health check does not address any bot.
    $child.StandardInput.NewLine = "`n"
    $child.StandardInput.WriteLine('123456')
    $child.StandardInput.WriteLine(('a' * 32))
    $child.StandardInput.Close()
    $ok = $false
    for ($i = 0; $i -lt 35 -and !$child.HasExited; $i++) {
        try {
            $response = Invoke-WebRequest 'http://127.0.0.1:18081/' -NoProxy -SkipHttpErrorCheck -TimeoutSec 1
            $ok = [int]$response.StatusCode -eq 404 -and ($response.Content | ConvertFrom-Json).error_code -eq 404
            if ($ok) { break }
        } catch {}
        Start-Sleep -Milliseconds 500
    }
    if (!$ok) { throw 'Expected test response on loopback was not received.' }
    & $wsl -d $name --cd / -u botapi --exec /bin/sh -c 'test ! -d /mnt/c/Windows && id -un && netstat -ltn | grep 127.0.0.1:18081'
    if ($LASTEXITCODE -ne 0) { throw 'The dedicated test distro did not meet the expected isolation and loopback checks.' }
    'HTTP 404 expected at 127.0.0.1:18081. No bot was contacted.'
} finally {
    & $wsl --terminate $name | Out-Null
    $child.Dispose()
}
