# Returns the self-test arguments for a pull request as an array: --quick, plus --sections "<names>" for the
# areas its changed files touch (scripts/ci/selftest-areas.txt), or an empty array (the full suite) when a
# changed file under src/ matches no rule. Input: changed file paths, one per line, on stdin or in -Files.
param([string[]] $Files)
if (-not $Files) { $Files = @($input) }
$rules = Get-Content (Join-Path $PSScriptRoot 'selftest-areas.txt') |
  Where-Object { $_ -and -not $_.StartsWith('#') } |
  ForEach-Object { $p = $_ -split "`t", 2; [pscustomobject]@{ Pattern = $p[0]; Sections = $p[1] -split ';' } }
$sections = New-Object System.Collections.Generic.List[string]
$full = $false
foreach ($f in $Files) {
  $f = ($f -replace '\\', '/').Trim()
  if (-not $f) { continue }
  $hit = $false
  foreach ($r in $rules) {
    if ($f -match $r.Pattern) {
      $hit = $true
      foreach ($s in $r.Sections) { if ($s -and -not $sections.Contains($s)) { $sections.Add($s) } }
    }
  }
  if (-not $hit -and $f.StartsWith('src/')) { Write-Host "unmapped: $f (runs the full suite)" -ForegroundColor Yellow; $full = $true }
}
if ($full) { return ,@() }
if ($sections.Count -eq 0) { return ,@('--quick') }
return ,@('--quick', '--sections', ($sections -join ';'))
