param(
  [Parameter(Mandatory=$true)][string]$Scenario,
  [Parameter(Mandatory=$true)][int]$Seconds
)
$ErrorActionPreference = "Stop"
$cores = (Get-CimInstance Win32_ComputerSystem).NumberOfLogicalProcessors
$main = Get-Process -Name nexora -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $main) { Write-Output "ERROR: nexora not running"; exit 1 }

function Get-Tree([int]$root) {
  $all = New-Object System.Collections.Generic.HashSet[int]; $all.Add($root) | Out-Null
  $frontier = @($root)
  while ($frontier.Count) {
    $next = @()
    foreach ($p in $frontier) {
      foreach ($c in (Get-CimInstance Win32_Process -Filter "ParentProcessId=$p")) {
        if ($all.Add([int]$c.ProcessId)) { $next += [int]$c.ProcessId }
      }
    }
    $frontier = $next
  }
  return $all
}

$cpuSamples = New-Object System.Collections.Generic.List[double]
$ramSamples = New-Object System.Collections.Generic.List[double]
$mainRamSamples = New-Object System.Collections.Generic.List[double]
$win = 2
$iters = [math]::Max(1, [int]($Seconds / $win))

for ($i = 0; $i -lt $iters; $i++) {
  $pids = Get-Tree $main.Id
  $prev = @{}
  foreach ($p in $pids) { $pp = Get-Process -Id $p -EA SilentlyContinue; if ($pp) { $prev[$p] = $pp.TotalProcessorTime.TotalSeconds } }
  $t0 = Get-Date
  Start-Sleep -Seconds $win
  $t1 = Get-Date
  $elapsed = ($t1 - $t0).TotalSeconds
  $tot = 0.0; $ram = 0.0; $mram = 0.0
  foreach ($p in $pids) {
    $pp = Get-Process -Id $p -EA SilentlyContinue; if (-not $pp) { continue }
    $ram += $pp.PrivateMemorySize64
    if ($p -eq $main.Id) { $mram = $pp.PrivateMemorySize64 }
    if ($prev.ContainsKey($p)) { $d = $pp.TotalProcessorTime.TotalSeconds - $prev[$p]; if ($d -lt 0) { $d = 0 }; $tot += $d }
  }
  if ($elapsed -gt 0) { $cpuSamples.Add([math]::Round(($tot / $elapsed / $cores) * 100, 2)) }
  $ramSamples.Add([math]::Round($ram / 1MB, 1))
  $mainRamSamples.Add([math]::Round($mram / 1MB, 1))
}

function Agg($arr) {
  if (-not $arr.Count) { return [pscustomobject]@{min=0;avg=0;max=0} }
  [pscustomobject]@{ min=[math]::Round(($arr|Measure-Object -Minimum).Minimum,2); avg=[math]::Round(($arr|Measure-Object -Average).Average,2); max=[math]::Round(($arr|Measure-Object -Maximum).Maximum,2) }
}
$c = Agg $cpuSamples; $t = Agg $ramSamples; $m = Agg $mainRamSamples
Write-Output ("SCENARIO=" + $Scenario + " window=" + $win + "s samples=" + $cpuSamples.Count + " cores=" + $cores + " procs=" + $pids.Count)
Write-Output ("  CPU%machine  min=" + $c.min + " avg=" + $c.avg + " max=" + $c.max)
Write-Output ("  RAM total    min=" + $t.min + " avg=" + $t.avg + " max=" + $t.max + " MB  (nexora + WebView2 tree, private WS)")
Write-Output ("  RAM nexora   min=" + $m.min + " avg=" + $m.avg + " max=" + $m.max + " MB")
