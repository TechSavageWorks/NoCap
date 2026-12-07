# Helpers for the Windows workflow jobs. They run the same on GitHub's hosted
# runners and on the self-hosted SERVER2025 runner, which runs as a plain
# service account: nothing here needs admin rights, Chocolatey, PowerShell 7,
# the GitHub CLI or the Azure CLI. Dot-source it:  . scripts/ci/tools.ps1

$ErrorActionPreference = 'Stop'

# Inno Setup's compiler. Uses an installed copy, else installs Inno Setup for
# this account only (no admin) into the runner's tool cache, after checking the
# download is signed by its publisher (Pyrsys B.V., the Inno Setup maintainers).
function Get-Iscc {
    $known = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
               "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe")
    $cache = Join-Path $env:RUNNER_TOOL_CACHE 'innosetup6'
    foreach ($p in $known + (Join-Path $cache 'ISCC.exe')) { if ($p -and (Test-Path $p)) { return $p } }
    $setup = Join-Path $env:RUNNER_TEMP 'innosetup.exe'
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    # the download page names the current release; fall back to the stable download link
    $urls = @()
    try {
        $page = (Invoke-WebRequest 'https://jrsoftware.org/isdl.php' -UseBasicParsing).Content
        $urls += [regex]::Matches($page, 'https://[^"''\s]*innosetup-6[0-9.]*\.exe') | ForEach-Object { $_.Value } | Select-Object -Unique
        $urls += [regex]::Matches($page, 'href="(?:https://jrsoftware\.org)?/?(download\.php/is[^"]*\.exe[^"]*)"') | ForEach-Object { 'https://jrsoftware.org/' + ($_.Groups[1].Value -replace '&amp;', '&') }
    } catch { Write-Host "Inno Setup download page unavailable: $($_.Exception.Message)" }
    $urls += 'https://jrsoftware.org/download.php/is.exe'
    $got = $false
    foreach ($u in $urls) {
        try { Write-Host "Downloading Inno Setup from $u"; Invoke-WebRequest $u -OutFile $setup -UseBasicParsing; $got = $true; break }
        catch { Write-Host "  failed: $($_.Exception.Message)" }
    }
    if (-not $got) { throw "Couldn't download Inno Setup" }
    $sig = Get-AuthenticodeSignature $setup
    Write-Host "Inno Setup download signed by: $($sig.SignerCertificate.Subject) ($($sig.Status))"
    if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch 'Pyrsys B.V.|Jordan Russell|Martijn Laan') { throw "Inno Setup download isn't signed by its author: $($sig.Status) $($sig.SignerCertificate.Subject)" }
    $p = Start-Process $setup -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/CURRENTUSER', "/DIR=`"$cache`"" -Wait -PassThru
    if ($p.ExitCode -ne 0) { throw "Inno Setup install failed ($($p.ExitCode))" }
    $iscc = Join-Path $cache 'ISCC.exe'
    if (-not (Test-Path $iscc)) { throw "ISCC.exe not found after installing Inno Setup" }
    return $iscc
}

# The Azure Artifact Signing client, installed for this job only.
function Get-SignTool {
    $dir = Join-Path $env:RUNNER_TEMP 'sign-tool'
    $exe = Join-Path $dir 'sign.exe'
    if (-not (Test-Path $exe)) {
        dotnet tool install sign --tool-path $dir --version $env:SIGN_TOOL_VERSION | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "couldn't install the signing client" }
    }
    return $exe
}

# Signs one file. Where the Azure CLI is signed in (azure/login on GitHub's
# runners) the signing client uses that. Otherwise it signs in with the job's
# GitHub OIDC token (workload identity federation, the same federated credential
# azure/login uses), fetched fresh for each file because the token is
# short-lived. No password is stored anywhere.
function Invoke-Sign([string]$file) {
    $sign = Get-SignTool
    $extra = @()
    if ($env:NOCAP_AZ_LOGGED_IN -eq 'true') {
        # On Azure-hosted runners the default chain can stop at managed identity
        # before reaching the CLI, even though azure/login succeeded via OIDC.
        & $sign code trusted-signing $file --azure-credential-type azure-cli `
            --trusted-signing-endpoint $env:SIGN_ENDPOINT `
            --trusted-signing-account $env:SIGN_ACCOUNT `
            --trusted-signing-certificate-profile $env:SIGN_PROFILE
        if ($LASTEXITCODE -ne 0) { throw "signing $file failed" }
        return
    }
    if ((& $sign code trusted-signing --help 2>&1 | Out-String) -match 'azure-credential-type') { $extra = @('--azure-credential-type', 'workload-identity') }
    if (-not $env:ACTIONS_ID_TOKEN_REQUEST_URL) { throw "No OIDC token available; the job needs permissions: id-token: write" }
    $uri = $env:ACTIONS_ID_TOKEN_REQUEST_URL + '&audience=api://AzureADTokenExchange'
    $token = (Invoke-RestMethod $uri -Headers @{ Authorization = "bearer $env:ACTIONS_ID_TOKEN_REQUEST_TOKEN" } -UseBasicParsing).value
    $tokenFile = Join-Path $env:RUNNER_TEMP 'azure-federated-token'
    [IO.File]::WriteAllText($tokenFile, $token)
    $env:AZURE_FEDERATED_TOKEN_FILE = $tokenFile
    try {
        & $sign code trusted-signing $file `
            --trusted-signing-endpoint $env:SIGN_ENDPOINT `
            --trusted-signing-account $env:SIGN_ACCOUNT `
            --trusted-signing-certificate-profile $env:SIGN_PROFILE @extra
        if ($LASTEXITCODE -ne 0) { throw "signing $file failed" }
    }
    finally { Remove-Item $tokenFile -ErrorAction SilentlyContinue }
}

# NoCap's version from the project file (<Version> in src/NoCap/NoCap.csproj).
function Get-ProjectVersion {
    $proj = [xml](Get-Content src/NoCap/NoCap.csproj -Raw)
    return ($proj.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ }) | Select-Object -First 1
}

# makeappx.exe from the Windows SDK. Uses an installed SDK, else the Microsoft.Windows.SDK.BuildTools
# NuGet package unpacked into the runner's tool cache (no admin), after checking makeappx.exe is signed
# by Microsoft.
$script:SdkBuildToolsVersion = '10.0.26100.4654'
function Get-MakeAppx {
    $exe = $null
    foreach ($kit in @("${env:ProgramFiles(x86)}\Windows Kits\10\bin", "$env:ProgramFiles\Windows Kits\10\bin")) {
        if (-not (Test-Path $kit)) { continue }
        $exe = Get-ChildItem $kit -Directory | Where-Object { $_.Name -match '^10\.\d+\.\d+\.\d+$' } |
            Sort-Object { [version]$_.Name } -Descending |
            ForEach-Object { Join-Path $_.FullName 'x64\makeappx.exe' } | Where-Object { Test-Path $_ } | Select-Object -First 1
        if ($exe) { break }
    }
    if (-not $exe) {
        $cache = Join-Path $env:RUNNER_TOOL_CACHE "sdk-buildtools\$script:SdkBuildToolsVersion"
        $exe = Get-ChildItem $cache -Recurse -Filter makeappx.exe -ErrorAction SilentlyContinue | Where-Object { $_.DirectoryName -match '\\x64$' } | Select-Object -First 1 -ExpandProperty FullName
        if (-not $exe) {
            $zip = Join-Path $env:RUNNER_TEMP 'sdk-buildtools.zip'
            [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
            $u = "https://api.nuget.org/v3-flatcontainer/microsoft.windows.sdk.buildtools/$script:SdkBuildToolsVersion/microsoft.windows.sdk.buildtools.$script:SdkBuildToolsVersion.nupkg"
            Write-Host "Downloading the Windows SDK build tools from $u"
            Invoke-WebRequest $u -OutFile $zip -UseBasicParsing
            Expand-Archive $zip -DestinationPath $cache -Force
            Remove-Item $zip -ErrorAction SilentlyContinue
            $exe = Get-ChildItem $cache -Recurse -Filter makeappx.exe | Where-Object { $_.DirectoryName -match '\\x64$' } | Select-Object -First 1 -ExpandProperty FullName
        }
        if (-not $exe) { throw "makeappx.exe not found in the Windows SDK build tools" }
    }
    $sig = Get-AuthenticodeSignature $exe
    Write-Host "makeappx: $exe (signed by $($sig.SignerCertificate.Subject), $($sig.Status))"
    if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation') { throw "makeappx.exe isn't signed by Microsoft: $($sig.Status) $($sig.SignerCertificate.Subject)" }
    return $exe
}

# The identity installer\sparse\AppxManifest.xml gives the File Explorer package, after checking that
# NoCap.exe's own manifest (src\NoCap\app.manifest, msix element) names the same package exactly.
function Get-SparseIdentity {
    $m = [xml][IO.File]::ReadAllText((Resolve-Path installer\sparse\AppxManifest.xml))
    $a = [xml][IO.File]::ReadAllText((Resolve-Path src\NoCap\app.manifest))
    $msix = $a.assembly.ChildNodes | Where-Object { $_.LocalName -eq 'msix' } | Select-Object -First 1
    if (-not $msix) { throw "src/NoCap/app.manifest has no msix element" }
    $id = $m.Package.Identity
    $app = $m.Package.Applications.Application
    if ($msix.publisher -cne $id.Publisher -or $msix.packageName -cne $id.Name -or $msix.applicationId -cne $app.Id) {
        throw "src/NoCap/app.manifest's msix element ($($msix.packageName), $($msix.applicationId), $($msix.publisher)) doesn't match installer/sparse/AppxManifest.xml ($($id.Name), $($app.Id), $($id.Publisher))"
    }
    return [pscustomobject]@{ Name = $id.Name; Publisher = $id.Publisher }
}

# Packs installer\sparse\AppxManifest.xml with NoCap's version and the logo into an .msix (unsigned; the
# release signs it with Invoke-Sign). The package holds no program files: NoCap.exe is its external location.
function New-SparsePackage([string]$version, [string]$out) {
    if ($version -notmatch '^\d+\.\d+\.\d+$') { throw "Version must look like 1.2.3, got '$version'" }
    $identity = Get-SparseIdentity
    $stage = Join-Path $env:RUNNER_TEMP 'sparse-package-stage'
    Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force (Join-Path $stage 'Assets') | Out-Null
    $m = [xml][IO.File]::ReadAllText((Resolve-Path installer\sparse\AppxManifest.xml))
    $m.Package.Identity.SetAttribute('Version', "$version.0")
    $m.Save((Join-Path $stage 'AppxManifest.xml'))
    Copy-Item assets\NoCapEditor.png (Join-Path $stage 'Assets\NoCapEditor.png')
    New-Item -ItemType Directory -Force (Split-Path $out) | Out-Null
    $makeappx = Get-MakeAppx
    # First a throwaway pack with full validation (manifest schema included), with a stand-in for NoCap.exe because
    # makeappx checks that the files the manifest names are there; then the real one with /nv: NoCap.exe, which the
    # manifest names, is in the external location, not in the package.
    $check = Join-Path $env:RUNNER_TEMP 'sparse-package-check'
    Remove-Item $check -Recurse -Force -ErrorAction SilentlyContinue
    Copy-Item $stage $check -Recurse
    Copy-Item $makeappx (Join-Path $check 'NoCap.exe')
    & $makeappx pack /o /d $check /p (Join-Path $env:RUNNER_TEMP 'sparse-package-check.msix') | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "makeappx found a problem in installer/sparse/AppxManifest.xml ($LASTEXITCODE)" }
    Remove-Item $check, (Join-Path $env:RUNNER_TEMP 'sparse-package-check.msix') -Recurse -Force -ErrorAction SilentlyContinue
    & $makeappx pack /o /nv /d $stage /p $out | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "makeappx failed ($LASTEXITCODE)" }
    Write-Host "Packed $out ($((Get-Item $out).Length) bytes): $($identity.Name) $version.0, publisher $($identity.Publisher)"
    return $identity
}

# Stops the release when a signed file's signer isn't exactly the File Explorer package's publisher:
# Windows only gives NoCap.exe the package's identity when they are identical.
function Assert-Signer([string]$file, [string]$publisher) {
    $sig = Get-AuthenticodeSignature $file
    Write-Host "$file signature: $($sig.Status) - $($sig.SignerCertificate.Subject)"
    if ($sig.Status -ne 'Valid') { throw "$file is not validly signed: $($sig.StatusMessage)" }
    if ($sig.SignerCertificate.Subject -cne $publisher) {
        Write-Host "::error::The signing certificate's subject is '$($sig.SignerCertificate.Subject)' but installer/sparse/AppxManifest.xml (Publisher) and src/NoCap/app.manifest (msix publisher) say '$publisher'. Put the certificate's subject in both, exactly."
        throw "signer of $file doesn't match the File Explorer package's publisher"
    }
}

# The AppxManifest.xml inside a built .msix must still name the expected publisher after signing.
function Assert-PackagePublisher([string]$msix, [string]$publisher) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead((Resolve-Path $msix))
    try {
        $entry = $zip.GetEntry('AppxManifest.xml')
        $reader = New-Object IO.StreamReader($entry.Open())
        try { $inner = [xml]$reader.ReadToEnd() } finally { $reader.Dispose() }
        if (-not $zip.GetEntry('AppxSignature.p7x')) { throw "$msix has no signature" }
    } finally { $zip.Dispose() }
    if ($inner.Package.Identity.Publisher -cne $publisher) { throw "$msix names publisher '$($inner.Package.Identity.Publisher)', expected '$publisher'" }
}
