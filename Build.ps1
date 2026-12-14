param([switch]$Verify, [switch]$Package)
$ErrorActionPreference = 'Stop'
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $csc)) { throw "Missing compiler: $csc" }
if ((Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full').Release -lt 528040) { throw '.NET Framework 4.8 required' }
function Write-Archive([string]$name, [string[]]$files) {
    $path = Join-Path $PSScriptRoot "bin\release\FanClock-$name.zip"
    $stream = [IO.File]::Create($path)
    try {
        $zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create)
        try {
            foreach ($file in $files) {
                $entry = $file.Replace('\','/') -replace '^bin/', ''
                [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path $PSScriptRoot $file), $entry) | Out-Null
            }
        } finally { $zip.Dispose() }
    } finally { $stream.Dispose() }
    $bytes = (Get-Item -LiteralPath $path).Length
    "FanClock-$name.zip: $bytes bytes"
    if ($name -eq 'portable' -and $bytes -ge 130000) { throw 'Portable size budget exceeded' }
}
Push-Location $PSScriptRoot
try {
    New-Item -ItemType Directory -Force -Path bin | Out-Null
    $flags = '/nologo','/noconfig','/platform:x64','/optimize+','/warn:4','/warnaserror+','/codepage:65001',
        "/lib:$(Split-Path $csc)\WPF",'/r:System.dll,System.Core.dll,System.ServiceProcess.dll,System.Management.dll',
        '/r:System.Drawing.dll,System.Windows.Forms.dll,WindowsBase.dll,PresentationCore.dll,PresentationFramework.dll',
        '/r:System.Xaml.dll,System.Runtime.Serialization.dll,System.Xml.dll'
    & $csc @flags /target:winexe /win32manifest:src\app.manifest /win32icon:src\fanclock.ico /out:bin\FanClock.exe src\*.cs
    if ($LASTEXITCODE) { throw 'FanClock compilation failed' }
    $size = (Get-Item bin\FanClock.exe).Length
    "FanClock.exe: $size bytes (x64)"
    if ($size -ge 250000) { throw 'Core size budget exceeded' }
    if ($Package) {
        Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
        New-Item -ItemType Directory -Force -Path bin\release | Out-Null
        $docs = @('LICENSE','THIRD-PARTY-NOTICES.md','README.md')
        Write-Archive portable (@('bin\FanClock.exe') + $docs)
        # Include uncommitted sources, not arbitrary workspace contents or local telemetry.
        $source = $docs + @('CHANGELOG.md','CONTRIBUTING.md','Build.ps1','AGENTS.md','.gitignore','src\app.manifest','src\fanclock.ico')
        $source += Get-ChildItem src,tests,docs -File -Recurse | ForEach-Object {
            $relative = $_.FullName.Substring($PSScriptRoot.Length + 1)
            if ($relative -match '^src\\[\w]+\.cs$|^tests\\Verify(M\d+|Review|Control)\.cs$|^docs\\screenshots\\[\w-]+\.png$|^docs\\(archive\\v[\d.]+\\)?(PRD-FanClock\.md|FanClock\.pdf|figures\\[\w-]+\.png)$') {
                $relative
            }
        }
        Write-Archive source $source
    }
    if ($Verify) {
        foreach ($test in 'VerifyM1','VerifyM2','VerifyM3','VerifyControl','VerifyReview') {
            & $csc @flags /target:exe "/out:bin\$test.exe" /r:bin\FanClock.exe /r:System.IO.Compression.dll,System.IO.Compression.FileSystem.dll "tests\$test.cs"
            if ($LASTEXITCODE) { throw "$test compilation failed" }
            if ($Package -and $test -eq 'VerifyM3') { & ".\bin\$test.exe" --packages }
            else { & ".\bin\$test.exe" }
            if ($LASTEXITCODE) { throw "$test failed" }
        }
    }
} finally { Pop-Location }
