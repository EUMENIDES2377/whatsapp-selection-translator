param(
    [string]$OutputPath = (Join-Path $PSScriptRoot 'WhatsApp选区翻译.exe')
)

$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
Push-Location -LiteralPath $PSScriptRoot
try {
    & $compiler /nologo /optimize+ /target:winexe /codepage:65001 "/out:$destination" /resource:offline.py,offline.py /r:System.Net.Http.dll /r:System.Web.Extensions.dll /r:System.Security.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll App.cs Native.cs Translation.cs
    if ($LASTEXITCODE -ne 0) { throw "Build failed ($LASTEXITCODE)" }
} finally {
    Pop-Location
}
