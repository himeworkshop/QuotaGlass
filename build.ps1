$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    & $compiler /nologo /codepage:65001 /target:winexe /r:System.Web.Extensions.dll /out:QuotaGlass.exe QuotaGlass.cs
    if ($LASTEXITCODE -ne 0) { throw 'Build failed. Exit QuotaGlass before rebuilding.' }
    $package = Get-AppxPackage -Name OpenAI.Codex | Select-Object -First 1
    if ($package) {
        $cli = Join-Path $package.InstallLocation 'app\resources\codex.exe'
        if (Test-Path -LiteralPath $cli) { Set-Content -LiteralPath codex-path.txt -Value $cli -Encoding UTF8 }
    }
} finally {
    Pop-Location
}
