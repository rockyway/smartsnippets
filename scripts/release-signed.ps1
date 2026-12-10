#Requires -Version 7.2
<#
.SYNOPSIS
  Builds, signs and packages a Smart Snippets release: signed portable zip, signed Velopack installer and update feed.
.DESCRIPTION
  Runs on the maintainer's PC so the Azure Trusted Signing credentials never leave it. By default nothing is
  published: the files land in release-out/<version>. Pass -Publish to create the GitHub release for the existing
  tag v<version>. Use -NoSign for dry runs; it spends no signing budget.
  Credentials are read from <SigningDir>\.env (AZURE_CLIENT_ID, AZURE_CLIENT_SECRET, AZURE_TENANT_ID) and
  <SigningDir>\metadata.json. Their values are never printed.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$')][string]$Version,
    [int]$BuildNumber = 1,
    [string]$NotesFile,
    [string]$SigningDir = 'D:\sources\work\rephlo\rephlo-desktop\signing',
    [string]$OutputDirectory,
    [switch]$NoSign,
    [switch]$Publish
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$PackId = 'PMTLabs.SmartSnippets'
$repository = Split-Path -Parent $PSScriptRoot
$out = if ($OutputDirectory) { $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory) } else { Join-Path $repository "release-out/$Version" }
$tag = "v$Version"

function Step([string]$text) { Write-Host "`n=== $text ===" -ForegroundColor Yellow }
function Fail([string]$text) { Write-Error $text -ErrorAction Continue; exit 1 }
function Assert-Signed([string]$path) {
    $signature = Get-AuthenticodeSignature -LiteralPath $path
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notlike '*PMT Labs*' -or -not $signature.TimeStamperCertificate) {
        Fail "Signature check failed for $(Split-Path -Leaf $path): $($signature.Status)"
    }
}

if (!$IsWindows) { Fail 'Windows required' }
if ($Publish -and $NoSign) { Fail '-Publish cannot be combined with -NoSign' }
if ($NotesFile -and !(Test-Path -LiteralPath $NotesFile)) { Fail "Notes file not found: $NotesFile" }
if ($Publish) {
    # Every check that can fail runs before the first signature is spent.
    if (!$NotesFile) { Fail '-Publish needs -NotesFile' }
    git -C $repository rev-parse --verify --quiet "refs/tags/$tag" | Out-Null
    if ($LASTEXITCODE -ne 0) { Fail "Tag $tag does not exist locally" }
    $head = git -C $repository rev-parse HEAD; if ($LASTEXITCODE -ne 0 -or !$head) { Fail 'git rev-parse HEAD failed' }; $head = $head.Trim()
    $tagged = git -C $repository rev-parse "$tag^{commit}"; if ($LASTEXITCODE -ne 0 -or !$tagged) { Fail "Cannot resolve $tag" }; $tagged = $tagged.Trim()
    if ($head -ne $tagged) { Fail "HEAD is not the commit $tag points at" }
    git -C $repository merge-base --is-ancestor $tagged origin/main
    if ($LASTEXITCODE -ne 0) { Fail "$tag must point at a commit already on origin/main" }
    $dirty = git -C $repository status --porcelain
    if ($LASTEXITCODE -ne 0) { Fail 'git status failed' }
    if ($dirty) { Fail 'Working tree must be clean for a published release' }
    $remote = @(git -C $repository ls-remote --tags origin "refs/tags/$tag" "refs/tags/$tag^{}")
    if ($LASTEXITCODE -ne 0 -or !$remote.Count) { Fail "Tag $tag has not been pushed to origin" }
    # An annotated tag lists the commit on the peeled (^{}) line; a lightweight tag lists it directly.
    $peeled = $remote | Where-Object { $_ -like '*^{}' } | Select-Object -First 1
    $remoteCommit = (($peeled ?? $remote[0]) -split '\s+')[0]
    if ($remoteCommit -ne $tagged) { Fail "origin's $tag points at $remoteCommit, not at $tagged; push the tag first" }
    Push-Location $repository
    try {
        $lookup = (gh release view $tag 2>&1 | Out-String)
        if ($LASTEXITCODE -eq 0) { Fail "Release $tag already exists; delete it deliberately before re-releasing" }
        if ($lookup -notmatch 'release not found') { Fail "Release lookup failed: $lookup" }
    } finally { Pop-Location }
}
if (Test-Path -LiteralPath $out) { Remove-Item -LiteralPath $out -Recurse -Force }
New-Item -ItemType Directory -Path $out | Out-Null

Step 'Build and gate (strict Native AOT)'
$buildOutput = & (Join-Path $PSHOME 'pwsh') -NoProfile -File (Join-Path $PSScriptRoot 'publish-uno-aot.ps1') -Version $Version -BuildNumber $BuildNumber -NoDestination 2>&1
$buildExit = $LASTEXITCODE
$buildOutput | ForEach-Object { "$_" } | Where-Object { $_ -match 'result|build_token|rejected|output_dir' } | ForEach-Object { Write-Host $_ }
if ($buildExit -ne 0) { Fail 'Build rejected' }
$built = ($buildOutput | ForEach-Object { "$_" } | Where-Object { $_ -like 'output_dir=*' } | Select-Object -Last 1) -replace '^output_dir=', ''
if (!$built -or !(Test-Path -LiteralPath (Join-Path $built 'SmartSnippets.exe'))) { Fail 'Build output not found' }

Step 'Stage files'
$stage = Join-Path $out 'stage/SmartSnippets'
New-Item -ItemType Directory -Path $stage -Force | Out-Null
Copy-Item -Path (Join-Path $built '*') -Destination $stage -Recurse
Get-ChildItem -LiteralPath $stage -Filter *.pdb -Recurse | Remove-Item -Force
Remove-Item -LiteralPath (Join-Path $stage 'build-checks.json') -ErrorAction SilentlyContinue
$info = (Get-Item -LiteralPath (Join-Path $stage 'SmartSnippets.exe')).VersionInfo
if (($info.ProductVersion -split '\+')[0] -ne $Version) { Fail "Version stamp mismatch: $($info.ProductVersion)" }

foreach ($required in 'SmartSnippets.exe', 'e_sqlite3.dll', 'Assets/TitleIcon.png') {
    if (!(Test-Path -LiteralPath (Join-Path $stage $required))) { Fail "Stage is missing $required" }
}
foreach ($forbidden in 'SmartSnippets.App.exe', 'SmartSnippets.App.dll', 'SmartSnippets.dll') {
    if (Test-Path -LiteralPath (Join-Path $stage $forbidden)) { Fail "Stage must not contain $forbidden" }
}

$metadata = Join-Path $SigningDir 'metadata.json'
$signedEnv = @()
try {
if (!$NoSign) {
    Step 'Sign SmartSnippets.exe and e_sqlite3.dll (Azure Trusted Signing)'
    $envFile = Join-Path $SigningDir '.env'
    if (!(Test-Path -LiteralPath $envFile) -or !(Test-Path -LiteralPath $metadata)) { Fail "Signing inputs missing in $SigningDir" }
    $signtool = Get-ChildItem 'C:\Program Files (x86)\Windows Kits\10\bin\*\x64\signtool.exe' -ErrorAction SilentlyContinue | Sort-Object FullName | Select-Object -Last 1
    if (!$signtool) { Fail 'signtool.exe not found (Windows SDK)' }
    # Restore tools before any credential is loaded, so no tool-restore subprocess ever sees them.
    $env:DOTNET_ROLL_FORWARD = 'LatestMajor'
    Push-Location $repository
    try { dotnet tool restore | Out-Null; if ($LASTEXITCODE -ne 0) { Fail 'dotnet tool restore failed' } } finally { Pop-Location }
    $vpkVersion = (Get-Content -LiteralPath (Join-Path $repository 'dotnet-tools.json') -Raw | ConvertFrom-Json).tools.vpk.version
    $dlib = Join-Path $env:USERPROFILE ".nuget/packages/vpk/$vpkVersion/vendor/signing/Azure.CodeSigning.Dlib.dll"
    if (!(Test-Path -LiteralPath $dlib)) { Fail 'Trusted Signing dlib not found after dotnet tool restore' }
    # Start from a clean slate so an ambient variable cannot stand in for a missing entry in the .env file.
    foreach ($name in 'AZURE_CLIENT_ID', 'AZURE_CLIENT_SECRET', 'AZURE_TENANT_ID') { Remove-Item "env:$name" -ErrorAction SilentlyContinue }
    foreach ($line in Get-Content -LiteralPath $envFile) {
        if ($line -match '^\s*(AZURE_[A-Z_]+)\s*=\s*(.*)$') { $signedEnv += $Matches[1]; Set-Item "env:$($Matches[1])" $Matches[2].Trim().Trim('"', "'") }
    }
    foreach ($name in 'AZURE_CLIENT_ID', 'AZURE_CLIENT_SECRET', 'AZURE_TENANT_ID') { if (!(Get-Item "env:$name" -ErrorAction SilentlyContinue)) { Fail "$name missing from the signing .env" } }
    # The app and its SQLite library are not signed by anyone else; vpk signs the installer's own executables below.
    $toSign = @((Join-Path $stage 'SmartSnippets.exe'), (Join-Path $stage 'e_sqlite3.dll'))
    $signOutput = & $signtool.FullName sign /fd SHA256 /tr http://timestamp.acs.microsoft.com /td SHA256 /dlib $dlib /dmdf $metadata @toSign 2>&1
    if ($LASTEXITCODE -ne 0) { $signOutput | Select-Object -Last 6 | ForEach-Object { Write-Host "$_" }; Fail 'Signing failed' }
    foreach ($file in $toSign) { Assert-Signed $file }
    Write-Host 'SmartSnippets.exe and e_sqlite3.dll signed and verified'
}

Step 'Portable zip'
$zipName = "SmartSnippets-win-x64-$Version.zip"
$zip = Join-Path $out $zipName
Compress-Archive -LiteralPath (Join-Path $out 'stage/SmartSnippets') -DestinationPath $zip
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::OpenRead($zip)
try {
    $entries = @($archive.Entries | ForEach-Object { $_.FullName.Replace('\', '/') })
    if (($entries | Where-Object { -not $_.StartsWith('SmartSnippets/') }).Count -or 'SmartSnippets/SmartSnippets.exe' -notin $entries -or 'SmartSnippets/Assets/TitleIcon.png' -notin $entries -or 'SmartSnippets/e_sqlite3.dll' -notin $entries `
        -or 'SmartSnippets/SmartSnippets.App.exe' -in $entries -or 'SmartSnippets/SmartSnippets.App.dll' -in $entries -or 'SmartSnippets/SmartSnippets.dll' -in $entries `
        -or ($entries | Where-Object { $_ -like '*.pdb' -or $_ -eq 'SmartSnippets/build-checks.json' })) { Fail 'Invalid zip layout' }
} finally { $archive.Dispose() }
$hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$zip.sha256", "$hash  $zipName`n", [Text.UTF8Encoding]::new($false))

Step 'Velopack installer and update feed'
$env:DOTNET_ROLL_FORWARD = 'LatestMajor'
Push-Location $repository
try {
    if ($NoSign) { dotnet tool restore | Out-Null; if ($LASTEXITCODE -ne 0) { Fail 'dotnet tool restore failed' } }
    $velopack = Join-Path $out 'velopack'
    $vpkArgs = @('vpk', 'pack', '--packId', $PackId, '--packVersion', $Version, '--packDir', $stage, '--mainExe', 'SmartSnippets.exe',
        '--packTitle', 'Smart Snippets', '--packAuthors', 'PMT Labs', '--icon', (Join-Path $repository 'src/SmartSnippets.Uno/Assets/SmartSnippets.ico'),
        '--outputDir', $velopack, '--channel', 'win', '--shortcuts', 'StartMenuRoot')
    if ($NotesFile) { $vpkArgs += @('--releaseNotes', (Resolve-Path -LiteralPath $NotesFile).Path) }
    if (!$NoSign) { $vpkArgs += @('--azureTrustedSignFile', $metadata) }
    $vpkOutput = & dotnet @vpkArgs 2>&1
    if ($LASTEXITCODE -ne 0) { $vpkOutput | Select-Object -Last 12 | ForEach-Object { Write-Host "$_" }; Fail 'vpk pack failed' }
} finally { Pop-Location }
$setup = Get-ChildItem -LiteralPath $velopack -Filter '*Setup.exe' | Select-Object -First 1
if (!$setup) { Fail 'Setup.exe was not produced' }
if (!$NoSign) { Assert-Signed $setup.FullName; Write-Host 'Setup.exe signed and verified' }
} finally {
    # Credentials are only needed up to here, on success and on every failure path.
    foreach ($name in ($signedEnv + 'AZURE_CLIENT_ID', 'AZURE_CLIENT_SECRET', 'AZURE_TENANT_ID')) { Remove-Item "env:$name" -ErrorAction SilentlyContinue }
}
# The feed assets are everything except Velopack's own portable zip; the plain zip above replaces it.
$assets = @(Get-ChildItem -LiteralPath $velopack -File | Where-Object { $_.Name -notlike '*Portable.zip' } | ForEach-Object { $_.FullName }) + $zip + "$zip.sha256"
Write-Host "Release files in $out :"
$assets | ForEach-Object { Write-Host ("  {0}  {1:N1} MB" -f (Split-Path -Leaf $_), ((Get-Item -LiteralPath $_).Length / 1MB)) }

if ($Publish) {
    Step "Publish $tag"
    $ghArgs = @('release', 'create', $tag) + $assets + @('--verify-tag', '--title', "Smart Snippets $Version", '--notes-file', (Resolve-Path -LiteralPath $NotesFile).Path)
    if ($Version -like '*-*') { $ghArgs += '--prerelease' }
    Push-Location $repository
    try { & gh @ghArgs } finally { Pop-Location }
    if ($LASTEXITCODE -ne 0) { Fail 'gh release create failed' }
    Write-Host "Published $tag"
} else {
    Write-Host "`nNot published (no -Publish)."
}
exit 0
