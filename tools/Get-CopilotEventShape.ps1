# Story 6886: the SHAPE of GitHub Copilot CLI's newest session record, with every piece of
# text blanked out, so it can be shared outside work. Agent Dock reads this record to show
# Copilot's questions; this tells us how Copilot writes a question and its answer.
#
# Run it right after Copilot has asked you a question (answered or not):
#   powershell -ExecutionPolicy Bypass -File tools\Get-CopilotEventShape.ps1
# It copies the result to the clipboard and saves it beside this script as copilot-shape.txt.
#
# Kept: each event's "type", "toolName", key names, numbers, true / false, and array sizes.
# Blanked: every other string, replaced with <text N chars>.

param([int]$Last = 80)

$root = Join-Path $env:USERPROFILE '.copilot\session-state'
if (-not (Test-Path $root)) { Write-Host "No Copilot sessions found under $root"; exit 1 }
$file = Get-ChildItem $root -Recurse -Filter events.jsonl -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (-not $file) { Write-Host "No events.jsonl found under $root"; exit 1 }

$keep = @('type', 'toolName', 'name', 'mode', 'kind', 'role', 'stop_reason', 'stopReason')

function Get-Shape($v, $key) {
    if ($null -eq $v) { return $null }
    if ($v -is [string]) {
        if ($keep -contains $key -and $v.Length -le 60) { return $v }
        return "<text $($v.Length) chars>"
    }
    if ($v -is [bool] -or $v -is [int] -or $v -is [long] -or $v -is [double] -or $v -is [decimal]) { return $v }
    if ($v -is [System.Collections.IEnumerable] -and -not ($v -is [System.Management.Automation.PSCustomObject])) {
        $arr = @($v)
        $out = @()
        foreach ($x in ($arr | Select-Object -First 4)) { $out += ,(Get-Shape $x $key) }
        if ($arr.Count -gt 4) { $out += "<$($arr.Count - 4) more>" }
        return ,$out
    }
    $o = [ordered]@{}
    foreach ($p in $v.PSObject.Properties) { $o[$p.Name] = Get-Shape $p.Value $p.Name }
    return [pscustomobject]$o
}

$lines = Get-Content -LiteralPath $file.FullName -Tail $Last -Encoding UTF8
$result = New-Object System.Collections.Generic.List[string]
$result.Add("Copilot record shape, $($lines.Count) newest events, $(Get-Date -Format 'yyyy-MM-dd HH:mm')")
foreach ($l in $lines) {
    if ($l.Trim().Length -eq 0) { continue }
    try { $j = $l | ConvertFrom-Json } catch { $result.Add('<a line that is not JSON>'); continue }
    $result.Add((Get-Shape $j '' | ConvertTo-Json -Depth 12 -Compress))
}
$text = $result -join "`r`n"
$out = Join-Path $PSScriptRoot 'copilot-shape.txt'
Set-Content -LiteralPath $out -Value $text -Encoding UTF8
try { Set-Clipboard -Value $text } catch { }
Write-Host "Saved $out and copied it to the clipboard ($($result.Count - 1) events). Every piece of text is blanked."
