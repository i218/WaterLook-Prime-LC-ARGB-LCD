<#
.SYNOPSIS
  Проверки WaterLook без водянки. Их запускают workflow «Checks» и releases\build.ps1 перед упаковкой.

.DESCRIPTION
  1. Сборка WaterLook.exe во временную папку; версия exe должна совпасть с файлом VERSION.
  2. Все *.ps1 проекта: синтаксис и UTF-8 BOM у файлов с не-ASCII символами
     (без BOM Windows PowerShell 5.1 читает их в кодировке ANSI и ломает кириллицу).
  3. Числа на экране: разбор ручного ввода, округление показаний, пакет команды 0x20 из docs/protocol.md.
  4. Загрузка settings.json: нет файла, формат 1, недостающее поле, полный файл, повреждённый,
     пустой, от более новой версии, значения вне диапазона.
  5. Ключи API: формат, префикс, хэш, сравнение.
  6. Модуль хаба: Describe, Start при экране, занятом другой копией (экран не трогается), экспорт, stop.
  7. Документация: навигация в docs/ актуальна, вики собирается без ссылок на .md.

  Водянка, датчики и сеть не нужны. Если хоть одна проверка не прошла, скрипт завершается ошибкой.

.EXAMPLE
  .\tools\test.ps1
#>
[CmdletBinding()]
param([switch]$KeepTemp)
$ErrorActionPreference = 'Stop'
$Root = Split-Path $PSScriptRoot -Parent
$Work = Join-Path ([IO.Path]::GetTempPath()) ('WaterLook-test-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $Work | Out-Null
$Utf8 = New-Object Text.UTF8Encoding $false
$script:Passed = 0
$script:Failed = 0

function Test-Case([string]$Name, [scriptblock]$Body) {
    try { & $Body | Out-Null; $script:Passed++; Write-Host "  ok    $Name" }
    catch { $script:Failed++; Write-Host "  FAIL  $Name`n        $($_.Exception.Message)" -ForegroundColor Red }
}
function Assert([bool]$Condition, [string]$Message) { if (-not $Condition) { throw $Message } }
function Assert-Equal($Expected, $Actual, [string]$What) {
    if ("$Expected" -cne "$Actual") { throw "$What`: ожидалось '$Expected', получено '$Actual'" }
}

# ---------------------------------------------------------------- сборка
Write-Host 'Сборка'
$exe = Join-Path $Work 'WaterLook.exe'
& (Join-Path $Root 'build.ps1') -Out $exe | ForEach-Object { Write-Host "  $_" }
$version = ([IO.File]::ReadAllText((Join-Path $Root 'VERSION'))).Trim()
# Загружаем из байтов, чтобы exe не оставался заблокированным и временную папку можно было удалить.
$asm = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($exe))
Test-Case "версия exe совпадает с VERSION ($version)" { Assert-Equal "$version.0" $asm.GetName().Version 'AssemblyVersion' }
[WaterLook.L]::Set('ru')   # тексты ошибок ниже сравниваются по-русски

# ---------------------------------------------------------------- скрипты
Write-Host 'Скрипты PowerShell'
$scripts = @(& git -C $Root ls-files --cached --others --exclude-standard -- '*.ps1')
Assert ($LASTEXITCODE -eq 0 -and $scripts.Count -gt 0) 'git ls-files не вернул ни одного .ps1'
foreach ($rel in $scripts) {
    Test-Case "синтаксис и кодировка: $rel" {
        $path = Join-Path $Root $rel
        $tokens = $null; $errors = $null
        [Management.Automation.Language.Parser]::ParseFile($path, [ref]$tokens, [ref]$errors) | Out-Null
        Assert ($errors.Count -eq 0) (($errors | ForEach-Object { "строка $($_.Extent.StartLineNumber): $($_.Message)" }) -join '; ')
        $bytes = [IO.File]::ReadAllBytes($path)
        $bom = $bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF
        $ascii = @($bytes | Where-Object { $_ -gt 127 }).Count -eq 0
        Assert ($bom -or $ascii) 'есть не-ASCII символы, но нет UTF-8 BOM'
    }
}

# ---------------------------------------------------------------- числа на экране
Write-Host 'Числа на экране'
function Parse-Screen([string]$Text, [int]$MaxWhole = 255, [int]$MaxFrac = 255) {
    $err = $null
    $n = [WaterLook.ScreenNumber]::Parse($Text, $MaxWhole, $MaxFrac, [ref]$err)
    if ($null -eq $n) { "ошибка: $err" } else { $n.ToString() }
}
Test-Case 'ручной ввод: «45», «45.128», «5,5», «255.255», пробелы' {
    Assert-Equal '45.0' (Parse-Screen '45') '45'
    Assert-Equal '45.128' (Parse-Screen '45.128') '45.128'
    Assert-Equal '5.5' (Parse-Screen '5,5') '5,5'
    Assert-Equal '255.255' (Parse-Screen '255.255') '255.255'
    Assert-Equal '7.0' (Parse-Screen ' 7. ') '«7.»'
}
Test-Case 'ручной ввод: что экран не покажет, отклоняется' {
    foreach ($bad in '', '-5', '256', '1.256', '1.05', 'abc', '1.2.3', '.5', '1.x') {
        Assert ((Parse-Screen $bad) -like 'ошибка:*') "принято «$bad»: $(Parse-Screen $bad)"
    }
    Assert ((Parse-Screen '1.05') -match 'ведущий 0') 'нет объяснения про ведущий 0'
}
Test-Case 'показания датчиков: одна цифра после точки, загрузка целым, пределы' {
    Assert-Equal '45.3' ([WaterLook.ScreenNumber]::FromValue(45.27, 255)).ToString() '45,27'
    Assert-Equal '0.0' ([WaterLook.ScreenNumber]::FromValue(-3, 255)).ToString() 'отрицательное'
    Assert-Equal '255.9' ([WaterLook.ScreenNumber]::FromValue(1000, 255)).ToString() 'больше 255'
    Assert-Equal '97.0' ([WaterLook.ScreenNumber]::Percent(96.8)).ToString() 'загрузка 96,8'
    Assert-Equal '100.0' ([WaterLook.ScreenNumber]::Percent(140)).ToString() 'загрузка больше 100'
}
Test-Case 'пакет 0x20 из docs/protocol.md: 2C 20 01 07 00 22 01 60 08 07 D0 B6' {
    $p = [WaterLook.PrimeLcDevice]::MetricsPacket([WaterLook.ScreenSource]::Cpu,
        (New-Object WaterLook.ScreenNumber 34, 1), (New-Object WaterLook.ScreenNumber 96, 8), 2000)
    Assert-Equal '2C 20 01 07 00 22 01 60 08 07 D0 B6' (($p | ForEach-Object { $_.ToString('X2') }) -join ' ') 'пакет'
}
Test-Case 'пакет 0x20: частота ограничена 0–65535, загрузка — 100, контрольная сумма' {
    $p = [WaterLook.PrimeLcDevice]::MetricsPacket([WaterLook.ScreenSource]::Gpu,
        (New-Object WaterLook.ScreenNumber 255, 255), (New-Object WaterLook.ScreenNumber 200, 0), 99999)
    Assert-Equal 1 $p[4] 'источник'
    Assert-Equal 100 $p[7] 'загрузка'
    Assert-Equal 'FF FF' ('{0:X2} {1:X2}' -f $p[9], $p[10]) 'частота'
    $sum = 0; for ($i = 0; $i -lt $p.Length - 1; $i++) { $sum += $p[$i] }
    Assert-Equal ($sum -band 0xFF) $p[$p.Length - 1] 'контрольная сумма'
}

# ---------------------------------------------------------------- настройки
Write-Host 'Файл настроек'
$cases = Join-Path $Work 'settings'
$current = [WaterLook.AppSettings]::CurrentVersion
function New-SettingsFile([string]$Name, $Content) {
    $dir = Join-Path $cases $Name
    New-Item -ItemType Directory $dir -Force | Out-Null
    $path = Join-Path $dir 'settings.json'
    if ($null -ne $Content) { [IO.File]::WriteAllText($path, $Content, $Utf8) }
    $path
}
function Read-Settings([string]$Path) {
    $warning = $null
    $s = [WaterLook.AppSettings]::Load($Path, [ref]$warning)
    $json = if (Test-Path $Path) { [IO.File]::ReadAllText($Path) } else { $null }
    New-Object psobject -Property @{ Settings = $s; Warning = $warning; Json = $json
        Files = @(Get-ChildItem (Split-Path $Path) | ForEach-Object Name | Sort-Object) }
}
function Get-FileVersion([string]$Json) { [regex]::Match($Json, '"SettingsVersion":\s*(\d+)').Groups[1].Value }

$fresh = $null
Test-Case 'нет файла → создаётся с текущей версией' {
    $r = Read-Settings (New-SettingsFile 'new' $null)
    Assert ($null -eq $r.Warning) "предупреждение: $($r.Warning)"
    Assert-Equal $current (Get-FileVersion $r.Json) 'SettingsVersion в файле'
    Assert-Equal 47371 $r.Settings.ApiPort 'ApiPort'
    Assert-Equal 'settings.json' ($r.Files -join ',') 'файлы'
    $script:fresh = $r.Json
}
Test-Case 'формат 1 → 2: ManualTemp и ManualLoad переведены, копия .v1.bak' {
    $old = '{"SettingsVersion": 1, "ManualTemp": 3.5, "ManualLoad": 42.6, "TrayEnabled": false}'
    $path = New-SettingsFile 'v1' $old
    $r = Read-Settings $path
    Assert ($null -eq $r.Warning) "предупреждение: $($r.Warning)"
    Assert-Equal $current (Get-FileVersion $r.Json) 'SettingsVersion в файле'
    Assert-Equal '3.5' $r.Settings.ManualTempScreen 'ManualTempScreen'
    Assert-Equal 43 $r.Settings.ManualLoadPercent 'ManualLoadPercent'
    Assert-Equal $false $r.Settings.TrayEnabled 'TrayEnabled'
    Assert ($r.Json -match '"ManualTempScreen"' -and $r.Json -match '"ApiPort"') 'новые поля не дописаны в файл'
    Assert-Equal 'settings.json,settings.json.v1.bak' ($r.Files -join ',') 'файлы'
    Assert-Equal $old ([IO.File]::ReadAllText("$path.v1.bak")) 'содержимое .v1.bak'
}
Test-Case 'текущая версия без одного поля → поле дописано, без копии' {
    $r = Read-Settings (New-SettingsFile 'missing' ($script:fresh -replace '(?m)^\s*"ApiPort":[^\r\n]*\r?\n', ''))
    Assert ($r.Json -match '"ApiPort":\s*47371') 'ApiPort не дописан'
    Assert-Equal 'settings.json' ($r.Files -join ',') 'файлы'
}
Test-Case 'полный файл текущей версии не перезаписывается' {
    $path = New-SettingsFile 'full' $script:fresh
    $stamp = (Get-Date).AddHours(-1)
    (Get-Item $path).LastWriteTime = $stamp
    $r = Read-Settings $path
    Assert-Equal $stamp (Get-Item $path).LastWriteTime 'время изменения'
    Assert-Equal $script:fresh $r.Json 'содержимое'
}
foreach ($bad in @(@('broken', '{"CpuTempSource": "SECRET-123", "TrayEnabled": tru'), @('empty', ''), @('array', '[1, 2]'))) {
    Test-Case "нечитаемый файл ($($bad[0])) → отложен как .broken, запуск с настройками по умолчанию" {
        $path = New-SettingsFile $bad[0] $bad[1]
        $r = Read-Settings $path
        Assert ($null -ne $r.Warning) 'нет предупреждения'
        Assert ($r.Warning -notmatch 'SECRET') 'в предупреждение попал кусок файла'
        $broken = @($r.Files | Where-Object { $_ -like 'settings.json.broken-*' })
        Assert-Equal 1 $broken.Count 'копий .broken'
        Assert-Equal $bad[1] ([IO.File]::ReadAllText((Join-Path (Split-Path $path) $broken[0]))) 'содержимое .broken'
        Assert-Equal $current (Get-FileVersion $r.Json) 'SettingsVersion нового файла'
    }
}
Test-Case 'файл от более новой версии → предупреждение и копия .v99.bak' {
    $r = Read-Settings (New-SettingsFile 'newer' '{"SettingsVersion": 99, "FutureThing": true, "AlternateSeconds": 7}')
    Assert ($r.Warning -match '99') "предупреждение: $($r.Warning)"
    Assert ($r.Files -contains 'settings.json.v99.bak') "файлы: $($r.Files -join ', ')"
    Assert-Equal 7 $r.Settings.AlternateSeconds 'AlternateSeconds'
    Assert-Equal $current (Get-FileVersion $r.Json) 'SettingsVersion в файле'
}
Test-Case 'значения вне диапазона исправляются' {
    $r = Read-Settings (New-SettingsFile 'range' ('{"SettingsVersion": ' + $current + ', "ApiPort": 80, "AlternateSeconds": 0, "Theme": -1, ' +
        '"Source": "Nonsense", "ManualLabel": "x", "ManualTempScreen": "1.05", "ManualLoadPercent": 500, "ManualMhz": -1, "Language": "de"}'))
    $s = $r.Settings
    Assert-Equal 47371 $s.ApiPort 'ApiPort'
    Assert-Equal 1 $s.AlternateSeconds 'AlternateSeconds'
    Assert-Equal 2 $s.Theme 'Theme (-1 по кругу)'
    Assert-Equal 'Cpu' $s.ManualLabel 'ManualLabel'
    Assert-Equal '0.0' $s.ManualTempScreen 'ManualTempScreen'
    Assert-Equal 100 $s.ManualLoadPercent 'ManualLoadPercent'
    Assert-Equal 0 $s.ManualMhz 'ManualMhz'
    Assert-Equal 'auto' $s.Language 'Language'
}

# ---------------------------------------------------------------- ключи API
Write-Host 'Ключи API'
Test-Case 'ключ: wl_ и 32 символа base64url, префикс 9 символов, хэш SHA-256' {
    $hash = $null; $prefix = $null
    $key = [WaterLook.ApiKeys]::Generate([ref]$hash, [ref]$prefix)
    Assert ($key -cmatch '^wl_[A-Za-z0-9_-]{32}$') "ключ не того формата (длина $($key.Length))"
    Assert-Equal $key.Substring(0, 9) $prefix 'префикс'
    Assert ($hash -cmatch '^[0-9a-f]{64}$') 'хэш не hex SHA-256'
    Assert-Equal $hash ([WaterLook.ApiKeys]::Hash($key)) 'хэш ключа'
    $h2 = $null; $p2 = $null
    Assert ($key -cne [WaterLook.ApiKeys]::Generate([ref]$h2, [ref]$p2)) 'два ключа совпали'
}
Test-Case 'сравнение ключей' {
    Assert ([WaterLook.ApiKeys]::FixedEquals('abc', 'abc')) 'равные строки'
    Assert (-not [WaterLook.ApiKeys]::FixedEquals('abc', 'abd')) 'разные строки'
    Assert (-not [WaterLook.ApiKeys]::FixedEquals('abc', 'abcd')) 'разная длина'
    Assert (-not [WaterLook.ApiKeys]::FixedEquals($null, 'abc')) 'null'
}

# ---------------------------------------------------------------- модуль хаба
Write-Host 'Модуль хаба'
$hub = $asm.GetType('WaterLook.HubModule')
Test-Case 'HubModule.Describe: id, версия, контракт 1, нужны права администратора' {
    Assert ($null -ne $hub) 'нет типа WaterLook.HubModule'
    $d = $hub.GetMethod('Describe').Invoke($null, @())
    Assert-Equal 'waterlook' $d['id'] 'id'
    Assert-Equal $version $d['version'] 'version'
    Assert-Equal 1 $d['contract'] 'contract'
    Assert-Equal $true $d['needsAdmin'] 'needsAdmin'
}
Test-Case 'HubModule.Start: экран занят другой копией → экран не трогается, вкладка «Забрать в хаб», API 503' {
    # «другая копия» — поток, который держит mutex экрана, пока идёт проверка (или запущенный WaterLook, если mutex уже у него)
    if (-not ('WaterLookTest.MutexHolder' -as [type])) {
        Add-Type -TypeDefinition @"
namespace WaterLookTest {
    public sealed class MutexHolder : System.IDisposable {
        readonly System.Threading.ManualResetEvent ready = new System.Threading.ManualResetEvent(false), done = new System.Threading.ManualResetEvent(false);
        public MutexHolder(string name) {
            System.Threading.Thread th = new System.Threading.Thread(delegate() {
                using (System.Threading.Mutex m = new System.Threading.Mutex(false, name)) { bool own = false; try { own = m.WaitOne(0); } catch (System.Threading.AbandonedMutexException) { own = true; } ready.Set(); done.WaitOne(); if (own) m.ReleaseMutex(); }
            });
            th.IsBackground = true; th.Start(); ready.WaitOne();
        }
        public void Dispose() { done.Set(); }
    }
}
"@
    }
    $holder = New-Object WaterLookTest.MutexHolder 'Local\WaterLook.Device'
    $stop = $null
    try {
        $host_ = New-Object 'Collections.Generic.Dictionary[string,object]'
        $host_['settingsPath'] = Join-Path $Work 'hub-waterlook.json'
        $host_['language'] = 'en'
        $e = $hub.GetMethod('Start').Invoke($null, @([Collections.Generic.IDictionary[string,object]]$host_))
        foreach ($k in 'panel', 'tray', 'api', 'status', 'icon', 'setLanguage', 'stop') { Assert $e.ContainsKey($k) "нет экспорта $k" }
        $stop = $e['stop']
        $panel = $e['panel'].Invoke()
        Assert ($panel -is [Windows.Forms.Control]) 'panel не Control'
        Assert (@($panel.Controls | Where-Object { $_ -is [Windows.Forms.Button] }).Count -eq 1) 'нет кнопки «Забрать в хаб»'
        Assert-Equal 2 @($e['tray'].Invoke()).Count 'пунктов трея'
        $body = New-Object 'Collections.Generic.Dictionary[string,object]'
        $r = $e['api'].Invoke('GET', '/api/status', $body)
        Assert-Equal 503 $r['code'] 'код API'
        Assert ($e['status'].Invoke() -match 'on its own') "статус: $($e['status'].Invoke())"
        Assert (-not (Test-Path $host_['settingsPath'])) 'настройки созданы, хотя экран не занят'
    }
    finally {
        if ($stop) { $stop.Invoke() }
        $holder.Dispose()
        [WaterLook.L]::Set('ru')
    }
}

# ---------------------------------------------------------------- документация
Write-Host 'Документация'
Test-Case 'навигация в docs/ актуальна (tools\wiki.ps1 nav ничего не меняет)' {
    $copy = Join-Path $Work 'nav'
    New-Item -ItemType Directory (Join-Path $copy 'tools') -Force | Out-Null
    Copy-Item (Join-Path $Root 'tools\wiki.ps1') (Join-Path $copy 'tools')
    Copy-Item (Join-Path $Root 'docs') $copy -Recurse
    & (Join-Path $copy 'tools\wiki.ps1') nav | Out-Null
    $changed = @(Get-ChildItem (Join-Path $copy 'docs') -Filter *.md | Where-Object {
        ([IO.File]::ReadAllText($_.FullName) -replace "`r", '') -cne ([IO.File]::ReadAllText((Join-Path $Root "docs\$($_.Name)")) -replace "`r", '')
    } | ForEach-Object Name)
    Assert ($changed.Count -eq 0) ('устарела навигация в ' + ($changed -join ', ') + '; запустите .\tools\wiki.ps1 nav')
}
Test-Case 'вики собирается: все страницы, без ссылок на .md и блоков навигации' {
    $out = Join-Path $Work 'wiki'
    & (Join-Path $Root 'tools\wiki.ps1') build -Out $out 3>$null | Out-Null
    $pages = @(Get-ChildItem $out -Filter *.md)
    $docs = @(Get-ChildItem (Join-Path $Root 'docs') -Filter *.md)
    Assert-Equal ($docs.Count + 2) $pages.Count 'страниц (docs/ + _Sidebar + _Footer)'
    foreach ($page in $pages) {
        $text = [IO.File]::ReadAllText($page.FullName)
        Assert ($text -notmatch '\]\((?!https?:)[^)\s]*\.md(#[^)]*)?\)') "$($page.Name): осталась ссылка на .md"
        Assert ($text -notmatch '(?m)^<!-- /?nav -->[ \t]*\r?$') "$($page.Name): остался блок навигации"
    }
}

# ---------------------------------------------------------------- итог
if (-not $KeepTemp) { Remove-Item -LiteralPath $Work -Recurse -Force -ErrorAction SilentlyContinue }
Write-Host ''
Write-Host "Пройдено: $script:Passed, не пройдено: $script:Failed"
if ($script:Failed) { throw "Не пройдено проверок: $script:Failed" }
