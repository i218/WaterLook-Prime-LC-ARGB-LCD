<#
.SYNOPSIS
  Только чтение: ищет температуру CPU в регистрах EC и аппаратного монитора платы через ASUS WMI.

.DESCRIPTION
  Вызывает у класса root\wmi\ASUSManagement только два метода чтения:
    asio_hw_fun28 (RDEC) — байт EC по индексу;
    asio_hw_fun21 (RHWM) — байт аппаратного монитора (Super I/O) по банку и индексу.
  Методов записи скрипт не вызывает: все вызовы идут через Read-Asus, а та принимает
  только эти два имени.

  Опрашивает все экземпляры класса (ATK_0, AsusMbSwInterface_0…). Экземпляр, который на все
  запросы отвечает 0xFE, регистров не читает и пропускается.

  Снимает значения дважды: в простое и после 25 с полной загрузки процессора. Регистр,
  который вырос на градусы и похож на температуру, — кандидат на датчик CPU.

  Нужны права администратора (без них WMI отвечает «Отказано в доступе»).
  Результат: asus-wmi-probe.txt рядом со скриптом.
#>
$ErrorActionPreference = 'Stop'
$out = Join-Path $PSScriptRoot 'asus-wmi-probe.txt'
$log = New-Object Collections.Generic.List[string]
function Say([string]$s) { $log.Add($s); Write-Host $s }

$id = [Security.Principal.WindowsIdentity]::GetCurrent()
if (-not (New-Object Security.Principal.WindowsPrincipal $id).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host 'Нужны права администратора: запустите PowerShell от имени администратора.' -ForegroundColor Red
    Read-Host 'Enter — закрыть'; exit 1
}

$inst = @(Get-CimInstance -Namespace root/wmi -ClassName ASUSManagement)
Say "экземпляров ASUSManagement: $($inst.Count) ($(($inst | % InstanceName) -join ', '))"
if ($inst.Count -eq 0) { $log | Set-Content $out -Encoding UTF8; Read-Host 'Нет экземпляров. Enter — закрыть'; exit 1 }

$allowed = @('asio_hw_fun28', 'asio_hw_fun21')
function Read-Asus($asus, [string]$method, [hashtable]$args2) {
    if ($allowed -notcontains $method) { throw "метод $method не разрешён" }
    try {
        $r = Invoke-CimMethod -InputObject $asus -MethodName $method -Arguments $args2
        return [int]$r.Data
    } catch { return -1 }
}

function Read-All($asus) {
    $v = @{}
    for ($i = 0; $i -lt 256; $i++) { $v["EC:00:{0:X2}" -f $i] = Read-Asus $asus 'asio_hw_fun28' @{ Index = [byte]$i } }
    foreach ($bank in 0, 1, 4, 7) {
        for ($i = 0; $i -lt 256; $i++) { $v["HWM:{0:X2}:{1:X2}" -f $bank, $i] = Read-Asus $asus 'asio_hw_fun21' @{ Bank = [byte]$bank; Index = [byte]$i } }
    }
    return $v
}

# Экземпляр, который на все запросы отвечает 0xFE (254) или ошибкой, регистров не читает — его пропускаем.
$working = @()
foreach ($a in $inst) {
    $sample = @()
    for ($i = 0; $i -lt 32; $i++) { $sample += Read-Asus $a 'asio_hw_fun28' @{ Index = [byte]$i }; $sample += Read-Asus $a 'asio_hw_fun21' @{ Bank = [byte]0; Index = [byte]$i } }
    $distinct = @($sample | Sort-Object -Unique)
    Say ("  {0}: пробных чтений 64, разных значений {1} ({2})" -f $a.InstanceName, $distinct.Count, (($distinct | Select-Object -First 8) -join ' '))
    if ($distinct.Count -gt 1 -or ($distinct[0] -ne 254 -and $distinct[0] -ge 0)) { $working += $a }
}
if ($working.Count -eq 0) {
    Say ''; Say 'Ни один экземпляр не читает регистры: на все запросы ответ 0xFE (не поддерживается) или ошибка.'
    $log | Set-Content $out -Encoding UTF8
    Write-Host ''; Write-Host "Готово: $out" -ForegroundColor Green
    Read-Host 'Enter — закрыть'; exit 0
}

Add-Type -TypeDefinition @'
using System; using System.Threading;
public static class Burn { public static void Run(int ms) {
  int n = Environment.ProcessorCount; var th = new Thread[n]; long end = Environment.TickCount + ms;
  for (int i = 0; i < n; i++) { th[i] = new Thread(() => { double x = 1; while (Environment.TickCount < end) x = Math.Sqrt(x + 1); }); th[i].IsBackground = true; th[i].Start(); }
  foreach (var t in th) t.Join(); } }
'@

$dump = New-Object Collections.Generic.List[string]
foreach ($asus in $working) {
    $name = $asus.InstanceName
    Say ''; Say "== $name =="
    Say 'Снимок 1: простой (подождите около минуты)...'
    Start-Sleep -Seconds 5
    $t = [Diagnostics.Stopwatch]::StartNew(); $idle = Read-All $asus
    Say ("  прочитано за {0:N0} с, ошибок чтения: {1}" -f $t.Elapsed.TotalSeconds, @($idle.Values | ? { $_ -lt 0 }).Count)
    Say 'Загрузка процессора 25 с...'
    [Burn]::Run(25000)
    Say 'Снимок 2: сразу после загрузки...'
    $load = Read-All $asus

    Say 'Регистры, похожие на температуру (20–110 в простое) и выросшие под нагрузкой на 3–60:'
    $rows = foreach ($k in $idle.Keys | Sort-Object) {
        $a = $idle[$k]; $b = $load[$k]
        if ($a -ge 20 -and $a -le 110 -and ($b - $a) -ge 3 -and ($b - $a) -le 60) { "{0,-12} простой {1,3}  нагрузка {2,3}  (+{3})" -f $k, $a, $b, ($b - $a) }
    }
    if ($rows) { $rows | % { Say "  $_" } } else { Say '  нет' }
    $dump.Add(''); $dump.Add("Полный дамп $name (регистр простой нагрузка):")
    foreach ($k in $idle.Keys | Sort-Object) { $dump.Add(("{0} {1} {2}" -f $k, $idle[$k], $load[$k])) }
}

$log.AddRange($dump)
$log | Set-Content $out -Encoding UTF8
Write-Host ''; Write-Host "Готово: $out" -ForegroundColor Green
Read-Host 'Enter — закрыть'
