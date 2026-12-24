# Сборка WaterLook.exe (AnyCPU) компилятором C# из .NET Framework 4 — ничего ставить не нужно.
#   .\build.ps1                  → WaterLook.exe рядом со скриптом
#   .\build.ps1 -Out D:\x\a.exe  → в другое место
# Версия сборки берётся из файла VERSION (X.Y.Z) и видна в свойствах exe.
param([string]$Out)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
if (-not $Out) { $Out = Join-Path $root 'WaterLook.exe' }
$csc = Join-Path $env:windir 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw "Не найден $csc" }

$version = ([IO.File]::ReadAllText((Join-Path $root 'VERSION'))).Trim()
if ($version -notmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$') { throw "VERSION: ожидается X.Y.Z, а не '$version'" }
$info = Join-Path ([IO.Path]::GetTempPath()) ('WaterLook-version-' + [Guid]::NewGuid().ToString('N') + '.cs')
[IO.File]::WriteAllText($info, @"
using System.Reflection;
[assembly: AssemblyTitle("WaterLook")]
[assembly: AssemblyProduct("WaterLook")]
[assembly: AssemblyVersion("$version.0")]
[assembly: AssemblyFileVersion("$version.0")]
[assembly: AssemblyInformationalVersion("$version")]
"@, (New-Object Text.UTF8Encoding $false))

try {
    & $csc /nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 `
        /out:"$Out" `
        /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll /r:System.Management.dll `
        (Get-ChildItem "$root\src\*.cs" | ForEach-Object FullName) $info
    if ($LASTEXITCODE -ne 0) { throw "Сборка не удалась (код $LASTEXITCODE)" }
} finally { Remove-Item -LiteralPath $info -ErrorAction SilentlyContinue }
# модуль PawnIO для температуры AMD Ryzen программа ищет рядом с exe
Copy-Item -LiteralPath (Join-Path $root 'third_party\PawnIO.Modules\AMDFamily17.bin') -Destination (Split-Path -Parent ([IO.Path]::GetFullPath($Out))) -Force
"Собрано: $Out ($version)"
