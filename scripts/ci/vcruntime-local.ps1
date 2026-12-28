# Makes the Microsoft Visual C++ x64 runtime available to this job, for the
# signing tool (its NavSip.dll needs vcruntime140_1.dll). Where Windows has it
# installed this does nothing. Otherwise (BUILDVM01's runners: no runtime and
# no admin rights to install it) it pulls the runtime DLLs out of Microsoft's
# signed vc_redist.x64.exe without installing anything, keeps them in the
# runner's tool cache, and puts that folder on PATH for the rest of the job.
# Run it as a step:  & scripts/ci/vcruntime-local.ps1
$ErrorActionPreference = 'Stop'

if (Test-Path (Join-Path $env:WINDIR 'System32\vcruntime140_1.dll')) {
    Write-Host "$env:RUNNER_NAME has the Visual C++ runtime installed"
    return
}

$want = 'vcruntime140.dll', 'vcruntime140_1.dll', 'msvcp140.dll', 'msvcp140_1.dll', 'msvcp140_2.dll', 'concrt140.dll'
$out = Join-Path $env:RUNNER_TOOL_CACHE 'vcruntime-x64'
$have = (Test-Path $out) -and -not ($want | Where-Object { -not (Test-Path (Join-Path $out $_)) })
if ($have) {
    # a cached copy is only used while every DLL still carries a valid Microsoft signature
    foreach ($d in $want) {
        $s = Get-AuthenticodeSignature (Join-Path $out $d)
        if ($s.Status -ne 'Valid' -or $s.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation') { $have = $false }
    }
}

if (-not $have) {
    Write-Host "$env:RUNNER_NAME has no Visual C++ runtime installed; extracting a job-local copy"
    $tmp = Join-Path $env:RUNNER_TEMP 'vcruntime-extract'
    if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force }
    New-Item -ItemType Directory -Force $tmp, $out | Out-Null
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    $exe = Join-Path $tmp 'vc_redist.x64.exe'
    Invoke-WebRequest 'https://aka.ms/vs/17/release/vc_redist.x64.exe' -OutFile $exe -UseBasicParsing
    $sig = Get-AuthenticodeSignature $exe
    if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation') { throw "vc_redist.x64.exe isn't signed by Microsoft: $($sig.Status) $($sig.SignerCertificate.Subject)" }

    # The redist is a bundle holding cabinets (the bundle's container, then the
    # MSI's own cabinet). Carve every cabinet out by its header, expand it, and
    # repeat on what comes out; the DLLs are then found by their version info.
    $queue = New-Object System.Collections.Queue
    $queue.Enqueue($exe)
    $n = 0
    while ($queue.Count -gt 0 -and $n -lt 50) {
        $f = $queue.Dequeue()
        $b = [IO.File]::ReadAllBytes($f)
        $text = [Text.Encoding]::GetEncoding(28591).GetString($b)
        $i = -1
        while (($i = $text.IndexOf('MSCF', $i + 1, [StringComparison]::Ordinal)) -ge 0 -and $i -lt $b.Length - 36) {
            if ([BitConverter]::ToUInt32($b, $i + 4) -ne 0 -or $b[$i + 24] -ne 3 -or $b[$i + 25] -ne 1) { continue }
            $size = [BitConverter]::ToUInt32($b, $i + 8)
            if ($size -lt 36 -or $i + $size -gt $b.Length) { continue }
            $n++
            $cab = Join-Path $tmp "c$n.cab"; $dst = Join-Path $tmp "x$n"
            $seg = New-Object byte[] $size; [Array]::Copy($b, $i, $seg, 0, $size); [IO.File]::WriteAllBytes($cab, $seg)
            New-Item -ItemType Directory -Force $dst | Out-Null
            & expand.exe $cab -F:* $dst | Out-Null
            Get-ChildItem $dst -File | ForEach-Object { $queue.Enqueue($_.FullName) }
            $i += $size - 1
        }
    }
    Get-ChildItem $tmp -Recurse -File | ForEach-Object {
        $name = $_.VersionInfo.OriginalFilename
        if (-not $name -or $want -notcontains $name.ToLower()) { return }
        $fs = [IO.File]::OpenRead($_.FullName); $br = New-Object IO.BinaryReader $fs
        $fs.Position = 0x3C; $pe = $br.ReadInt32(); $fs.Position = $pe + 4; $machine = $br.ReadUInt16(); $fs.Close()
        if ($machine -ne 0x8664) { return }   # x64 only
        $s = Get-AuthenticodeSignature $_.FullName
        if ($s.Status -ne 'Valid' -or $s.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation') { return }
        Copy-Item $_.FullName (Join-Path $out $name.ToLower()) -Force
    }
    Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue
    $missing = $want | Where-Object { -not (Test-Path (Join-Path $out $_)) }
    if ($missing) { throw "Couldn't get $($missing -join ', ') out of vc_redist.x64.exe. Install it on $env:COMPUTERNAME as an administrator, or take the server2025 label off $env:RUNNER_NAME." }
}

Get-ChildItem $out | ForEach-Object { Write-Host "  $($_.Name) $($_.VersionInfo.FileVersion)" }
Add-Content -Path $env:GITHUB_PATH -Encoding ascii -Value $out
Write-Host "Using the job-local Visual C++ runtime in $out"
