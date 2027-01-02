#requires -Version 7.2
# 只读核对本地报告列出的来源。命中仅说明记录一致，不判断对局行为。
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Report,
    [string] $Log,
    [switch] $ShowNames
)
$ErrorActionPreference = 'Stop'
$culture = [Globalization.CultureInfo]::InvariantCulture

function Get-ReviewLocalPath([string] $Path) {
    $full = [IO.Path]::GetFullPath($Path, $PWD.ProviderPath)
    if ($full.StartsWith('\\') -or [IO.DriveInfo]::new([IO.Path]::GetPathRoot($full)).DriveType -eq 'Network') {
        throw '仅支持本地文件。'
    }
    return $full
}

function Get-ReviewDamage([string[]] $Fields) {
    $total = 0
    for ($i = 8; $i -lt 24; $i += 2) {
        $type = [Convert]::ToUInt32($Fields[$i], 16) -band 255
        if ($type -notin 3,5,6) { continue }
        $value = [Convert]::ToUInt32($Fields[$i + 1], 16)
        # ACT 的低两字节依次是 Param3、Param4。排除回到来源自身的效果。
        if ($value -band 0x8000) { continue }
        $total += $value -shr 16
        if ($value -band 0x4000) { $total += ($value -band 255) -shl 16 }
    }
    return $total
}

$players = [ordered]@{}
$slots = @{}
$dates = @{}
$sequences = @{}
foreach ($line in [IO.File]::ReadLines((Get-ReviewLocalPath $Report), [Text.Encoding]::UTF8)) {
    if (!$line.StartsWith('证据|疑似|')) { continue }
    if ($line -cnotmatch '^证据\|疑似\|(P[0-9]{2,})\|([^|]+)\|([A-Fa-f0-9]{8})\|([0-9]+)\|([1-9][0-9]*)\|([1-9][0-9]*)\|') {
        throw '报告中有无法读取的疑似证据行。'
    }
    $code, $stamp, $seq, $index, $action, $damage = $Matches[1..6]
    $at = [DateTimeOffset]::ParseExact($stamp, 'yyyy-MM-ddTHH:mm:ss.fffzzz', $culture)
    if (!$players.Contains($code)) {
        $players[$code] = @{ Hits = @{}; Conflict = $false; Source = $null; Name = $null }
    }
    $p = $players[$code]
    if ($seq -eq '00000000') { continue }
    $key = "$seq/$index"
    # 同一伤害可能被不同原因引用。跨代号或字段冲突时不认领这条证据。
    if ($old = $slots[$key]) {
        if ($old.Code -cne $code -or $old.Time -ne $at -or $old.Action -ne $action -or $old.Damage -ne $damage) {
            $p.Conflict = $true
            $players[$old.Code].Conflict = $true
        }
        continue
    }
    $slots[$key] = @{ Code = $code; Time = $at; Action = $action; Damage = $damage; Seen = $false }
    $sequences[$seq] = $true
    foreach ($day in $at, $at.AddDays(-1)) { $dates[$day.ToString('yyyyMMdd', $culture)] = $true }
}

if (!$players.Count) { '报告中没有标为疑似的证据。'; return }
$paths = if ($Log) {
    Get-ReviewLocalPath $Log
} else {
    $dir = Get-ReviewLocalPath (Join-Path $env:APPDATA 'XIVLauncherCN\pluginConfigs\DalamudActCompat\logs\ffxiv')
    if ([IO.Directory]::Exists($dir)) {
        foreach ($day in $dates.Keys) { [IO.Directory]::GetFiles($dir, "Network_*_$day*.log") }
    }
}

if ($paths -and $slots.Count) {
    # 先由 Select-String 扫描指定全局序号，不把数百 MB 的日志载入内存。
    $pattern = '^2[12]\|(?:[^|]*\|){43}(?:' + ($sequences.Keys -join '|') + ')\|'
    foreach ($text in Select-String -LiteralPath $paths -Encoding utf8 -Pattern $pattern -Raw) {
        $f = $text.Split('|')
        $proof = $slots["$($f[44])/$($f[45])"]
        if (!$proof) { continue }
        $p = $players[$proof.Code]
        try {
            $at = [DateTimeOffset]::ParseExact($f[1], 'yyyy-MM-ddTHH:mm:ss.FFFFFFFzzz', $culture)
            if ([Math]::Abs(($at - $proof.Time).TotalMilliseconds) -gt 2500) { continue }
            if ($proof.Seen -or $f[2] -notmatch '^1[0-9a-f]{7}$' -or $f[6] -notmatch '^1[0-9a-f]{7}$' -or
                $f[2] -eq $f[6] -or [string]::IsNullOrWhiteSpace($f[3]) -or $f[3] -match '[\p{Cc}\p{Cf}\uFFFD]' -or
                $f[46] -notmatch '^[0-9]+$' -or [int]$f[45] -ge [int]$f[46] -or
                [Convert]::ToUInt32($f[4], 16) -ne $proof.Action -or (Get-ReviewDamage $f) -ne $proof.Damage -or
                ($p.Source -and ($p.Source -ne $f[2] -or $p.Name -cne $f[3]))) {
                $p.Conflict = $true
                continue
            }
            $proof.Seen = $true
            $p.Source = $f[2]
            $p.Name = $f[3]
            $p.Hits[$f[44]] = $true
        } catch {
            # 不将原行或解析异常中的字段带入输出。
            $p.Conflict = $true
        }
    }
}

foreach ($code in $players.Keys) {
    $p = $players[$code]
    $verified = !$p.Conflict -and $p.Hits.Count -ge 2
    $status = if ($p.Conflict) { '记录冲突' } elseif ($verified) { '来源一致' } else { '证据不足' }
    $result = [ordered]@{ 局内编号 = $code; 核对结果 = $status; 独立命中数 = $p.Hits.Count }
    if ($ShowNames) { $result['游戏显示名'] = if ($verified) { $p.Name } else { '' } }
    [pscustomobject]$result
}
