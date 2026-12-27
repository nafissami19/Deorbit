# Builds Deorbit.exe with the C# and shader compilers that ship inside Windows. Nothing to install.
#   powershell -ExecutionPolicy Bypass -File build.ps1          build the app
#   powershell -ExecutionPolicy Bypass -File build.ps1 -Test    run the safety tests, then build
param([switch]$Test)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $fw 'csc.exe'
$out = Join-Path ([IO.Path]::GetTempPath()) 'deorbit-build'
New-Item -ItemType Directory -Force $out | Out-Null
$engine = 'Native.cs', 'Safety.cs', 'CleanRules.cs', 'Finders.cs', 'System.cs' | ForEach-Object { Join-Path $root "src\$_" }
$refs = "/lib:$fw\WPF", '/r:PresentationFramework.dll', '/r:PresentationCore.dll', '/r:WindowsBase.dll', '/r:System.Xaml.dll', '/r:System.IO.Compression.dll', '/r:System.IO.Compression.FileSystem.dll'

if ($Test) {
    & $csc /nologo /unsafe /optimize+ "/out:$out\Tests.exe" $refs $engine (Join-Path $root 'tests\Tests.cs')
    if ($LASTEXITCODE) { throw 'The tests did not compile.' }
    & "$out\Tests.exe"
    if ($LASTEXITCODE) { throw 'Safety tests failed, so the app was not built.' }
}

# A program that is open cannot be overwritten, but it can be moved out of the way. It keeps running until it is closed.
Get-ChildItem $out -Filter 'old-*.exe' | Remove-Item -ErrorAction SilentlyContinue
if (Get-Process Deorbit -ErrorAction SilentlyContinue | Where-Object Path -eq "$root\Deorbit.exe") { Move-Item "$root\Deorbit.exe" "$out\old-$([guid]::NewGuid().ToString('N')).exe" }
& "$root\src\shader.ps1" "$root\src\Planet.hlsl" "$out\Planet.ps"
$files = @("$out\Planet.ps", "$root\src\Main.xaml", "$root\assets\Deorbit.ico") + (Get-ChildItem "$root\assets\worlds" -File | ForEach-Object FullName)
$resources = $files | ForEach-Object { "/resource:$_,$(Split-Path $_ -Leaf)" }
& $csc /nologo /unsafe /optimize+ /target:winexe /platform:x64 "/out:$root\Deorbit.exe" "/win32icon:$root\assets\Deorbit.ico" "/win32manifest:$root\src\app.manifest" $resources $refs $engine "$root\src\Planet.cs" "$root\src\App.cs"
if ($LASTEXITCODE) { throw 'Deorbit did not compile.' }
"Built $root\Deorbit.exe"
