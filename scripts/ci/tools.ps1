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

# Sparse external-location packages already contain their final, verified publisher.
# SignTool signs the original MSIX directly; the generic Sign CLI tries to unpack
# and repack it, which expects the external executable inside the archive.
function Invoke-SparseSign([string]$file) {
    $sdk = Split-Path -Parent (Get-MakeAppx)
    $signtool = Join-Path $sdk 'signtool.exe'
    if (-not (Test-Path -LiteralPath $signtool)) { throw "The Windows SDK SignTool was not found beside MakeAppx" }
    $sig = Get-AuthenticodeSignature -LiteralPath $signtool
    if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation') {
        throw "The Windows SDK SignTool is not validly signed by Microsoft"
    }

    # Same pinned client version used by Microsoft's Artifact Signing action v2.0.0.
    $clientVersion = '1.0.128'
    $clientRoot = Join-Path $env:RUNNER_TEMP ('artifact-signing-client-' + [Guid]::NewGuid().ToString('N'))
    $metadata = Join-Path $env:RUNNER_TEMP ('artifact-signing-' + [Guid]::NewGuid().ToString('N') + '.json')
    try {
        $package = Join-Path $env:RUNNER_TEMP "microsoft.artifactsigning.client.$clientVersion.nupkg"
        $zip = "$package.zip"
        $uri = "https://api.nuget.org/v3-flatcontainer/microsoft.artifactsigning.client/$clientVersion/microsoft.artifactsigning.client.$clientVersion.nupkg"
        try {
            [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
            Invoke-WebRequest $uri -OutFile $package -UseBasicParsing
            dotnet nuget verify $package --all | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "Microsoft Artifact Signing Client package signature verification failed" }
            Move-Item -LiteralPath $package -Destination $zip -Force
            Expand-Archive -LiteralPath $zip -DestinationPath $clientRoot
        }
        finally { Remove-Item -LiteralPath $package, $zip -ErrorAction SilentlyContinue }
        $dlib = @(Get-ChildItem -LiteralPath $clientRoot -Recurse -Filter Azure.CodeSigning.Dlib.dll |
            Where-Object { $_.DirectoryName -match '[\\/]x64([\\/]|$)' })
        if ($dlib.Count -ne 1) { throw "Expected exactly one x64 Artifact Signing dlib in the verified client" }
        $sig = Get-AuthenticodeSignature -LiteralPath $dlib[0].FullName
        if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation') {
            throw "Artifact Signing's x64 dlib is not validly signed by Microsoft"
        }

        $config = @{
            Endpoint = $env:SIGN_ENDPOINT
            CodeSigningAccountName = $env:SIGN_ACCOUNT
            CertificateProfileName = $env:SIGN_PROFILE
            ExcludeCredentials = @('EnvironmentCredential', 'ManagedIdentityCredential', 'SharedTokenCacheCredential',
                                   'VisualStudioCredential', 'VisualStudioCodeCredential', 'AzureCliCredential',
                                   'AzurePowerShellCredential', 'AzureDeveloperCliCredential', 'InteractiveBrowserCredential')
        } | ConvertTo-Json -Compress
        [IO.File]::WriteAllText($metadata, $config)
        & $signtool sign /v /fd SHA256 /td SHA256 /tr 'http://timestamp.acs.microsoft.com' /dlib $dlib[0].FullName /dmdf $metadata $file
        if ($LASTEXITCODE -ne 0) { throw "SignTool failed to sign the sparse package ($LASTEXITCODE)" }
    }
    finally { Remove-Item -LiteralPath $metadata, $clientRoot -Recurse -Force -ErrorAction SilentlyContinue }
}

# Sign with the release job's existing GitHub OIDC identity. The pinned tool
# may not understand --azure-credential-type; supplying a fresh federated
# token makes WorkloadIdentityCredential available before ManagedIdentity.
function Invoke-Sign([string]$file) {
    if (-not $env:ACTIONS_ID_TOKEN_REQUEST_URL -or -not $env:ACTIONS_ID_TOKEN_REQUEST_TOKEN) {
        throw "No OIDC token available; the release job needs permissions: id-token: write"
    }
    if (-not $env:AZURE_CLIENT_ID -or -not $env:AZURE_TENANT_ID) {
        throw "The release job must supply the configured signing identity and tenant"
    }
    $uri = $env:ACTIONS_ID_TOKEN_REQUEST_URL + '&audience=api://AzureADTokenExchange'
    $token = (Invoke-RestMethod $uri -Headers @{ Authorization = "bearer $env:ACTIONS_ID_TOKEN_REQUEST_TOKEN" } -UseBasicParsing).value
    if ([string]::IsNullOrWhiteSpace($token)) { throw "GitHub did not return a signing identity token" }
    $tokenFile = Join-Path $env:RUNNER_TEMP ('azure-federated-token-' + [Guid]::NewGuid().ToString('N'))
    $previousTokenFile = $env:AZURE_FEDERATED_TOKEN_FILE
    try {
        [IO.File]::WriteAllText($tokenFile, $token)
        $env:AZURE_FEDERATED_TOKEN_FILE = $tokenFile
        if ([IO.Path]::GetExtension($file) -ieq '.msix') {
            Invoke-SparseSign $file
            return
        }

        $sign = Get-SignTool
        & $sign code trusted-signing $file `
            --trusted-signing-endpoint $env:SIGN_ENDPOINT `
            --trusted-signing-account $env:SIGN_ACCOUNT `
            --trusted-signing-certificate-profile $env:SIGN_PROFILE
        if ($LASTEXITCODE -ne 0) { throw "signing $file failed" }
    }
    finally {
        $env:AZURE_FEDERATED_TOKEN_FILE = $previousTokenFile
        Remove-Item -LiteralPath $tokenFile -ErrorAction SilentlyContinue
    }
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
