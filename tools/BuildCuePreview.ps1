param([switch]$Menu)
$ErrorActionPreference = 'Stop'
Push-Location (Split-Path $PSScriptRoot)
try {
    $finder = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    $compiler = & $finder -latest -products '*' -find 'MSBuild\Current\Bin\Roslyn\csc.exe' | Select-Object -First 1
    if (!$compiler) { throw 'Visual Studio Build Tools required' }
    New-Item -ItemType Directory -Path build -Force | Out-Null
    $entry = if ($Menu) { "Host" } else { "CuePreview" }
    $name = if ($Menu) { "CueMenuPreview" } else { "CuePreview" }
    & $compiler /nologo /utf8output /codepage:65001 /optimize+ /platform:x64 /r:System.Web.Extensions.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll "/main:Noun.$entry" /t:winexe /win32manifest:PULSE.manifest /win32icon:assets\PULSE.ico "/out:build\$name.exe" *.cs "tools\$name.cs"
    if ($LASTEXITCODE) { throw 'Preview build failed' }
} finally { Pop-Location }
