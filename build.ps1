param([switch]$Test, [switch]$Smoke, [switch]$Probe, [switch]$PortableOnly)
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $vs = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio'
    $finder = Join-Path $vs 'Installer\vswhere.exe'
    $compiler = if (Test-Path $finder) {
        & $finder -latest -products '*' -find 'MSBuild\Current\Bin\Roslyn\csc.exe' | Select-Object -First 1
    }
    if (!$compiler) {
        $compiler = (Get-ChildItem "$vs\*\*\MSBuild\Current\Bin\Roslyn\csc.exe","$env:ProgramFiles\Microsoft Visual Studio\*\*\MSBuild\Current\Bin\Roslyn\csc.exe" -ErrorAction SilentlyContinue | Select-Object -First 1).FullName
    }
    if (!$compiler) { throw 'Install Visual Studio Build Tools with .NET desktop build tools.' }
    function Invoke-PulseCompiler {
        & $compiler /nologo /utf8output /codepage:65001 /optimize+ /deterministic+ /platform:x64 /r:System.Web.Extensions.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /resource:assets\Welcome.png,Pulse.Welcome @args
        if ($LASTEXITCODE) {throw 'Build failed'}
    }
    New-Item -ItemType Directory -Path build -Force | Out-Null
    Invoke-PulseCompiler /t:winexe /win32manifest:PULSE.manifest /win32icon:assets\PULSE.ico /out:build\PULSE.exe *.cs
    foreach ($name in @('Tests','Smoke','Probe')) {
        if (($name -eq 'Tests' -and $Test) -or ($name -eq 'Smoke' -and $Smoke) -or ($name -eq 'Probe' -and $Probe)) {
            Invoke-PulseCompiler "/main:Noun.$name" /win32manifest:PULSE.manifest /win32icon:assets\PULSE.ico "/out:build\$name.exe" *.cs "tests\$name.cs"
            if ($name -eq 'Tests') { & ".\build\$name.exe" build }
            else { & ".\build\$name.exe" }
            if ($LASTEXITCODE) {throw "$name failed"}
        }
    }
    if (!$PortableOnly) {
        Invoke-PulseCompiler /out:build\Pack.exe tools\Pack.cs
        Push-Location build
        try { & .\Pack.exe
            if ($LASTEXITCODE) {throw 'Packaging failed'}
        } finally { Pop-Location }
    }
} finally { Pop-Location }
