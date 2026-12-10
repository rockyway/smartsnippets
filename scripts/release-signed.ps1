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
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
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
$out = if ($OutputDirectory) { [IO.Path]::GetFullPath($OutputDirectory) } else { Join-Path $repository "release-out/$Version" }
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
if ($Publish) {
    if (!$NotesFile -or !(Test-Path -LiteralPath $NotesFile)) { Fail '-Publish needs -NotesFile' }
    git -C $repository rev-parse --verify --quiet "refs/tags/$tag" | Out-Null
    if ($LASTEXITCODE -ne 0) { Fail "Tag $tag does not exist locally" }
    $head = (git -C $repository rev-parse HEAD).Trim(); $tagged = (git -C $repository rev-parse "$tag^{commit}").Trim()
    if ($head -ne $tagged) { Fail "HEAD is not the commit $tag points at" }
    if ((git -C $repository status --porcelain).Count) { Fail 'Working tree must be clean for a published release' }
    gh release view $tag 2>&1 | Out-Null
    if ($LASTEXITCODE -eq 0) { Fail "Release $tag already exists; delete it deliberately before re-releasing" }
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
Get-ChildItem $stage -Filter *.pdb -Recurse | Remove-Item -Force
Remove-Item -LiteralPath (Join-Path $stage 'build-checks.json') -ErrorAction SilentlyContinue
$info = (Get-Item (Join-Path $stage 'SmartSnippets.exe')).VersionInfo
if (($info.ProductVersion -split '\+')[0] -ne $Version) { Fail "Version stamp mismatch: $($info.ProductVersion)" }

$metadata = Join-Path $SigningDir 'metadata.json'
if (!$NoSign) {
    Step 'Sign SmartSnippets.exe (Azure Trusted Signing)'
    $envFile = Join-Path $SigningDir '.env'
    if (!(Test-Path $envFile) -or !(Test-Path $metadata)) { Fail "Signing inputs missing in $SigningDir" }
    foreach ($line in Get-Content $envFile) {
        if ($line -match '^\s*(AZURE_[A-Z_]+)\s*=\s*(.*)$') { Set-Item "env:$($Matches[1])" $Matches[2].Trim().Trim('"') }
    }
    foreach ($name in 'AZURE_CLIENT_ID', 'AZURE_CLIENT_SECRET', 'AZURE_TENANT_ID') { if (!(Get-Item "env:$name" -ErrorAction SilentlyContinue)) { Fail "$name missing from the signing .env" } }
    $signtool = Get-ChildItem 'C:\Program Files (x86)\Windows Kits\10\bin\*\x64\signtool.exe' -ErrorAction SilentlyContinue | Sort-Object FullName | Select-Object -Last 1
    if (!$signtool) { Fail 'signtool.exe not found (Windows SDK)' }
    $vpkVersion = (Get-Content (Join-Path $repository 'dotnet-tools.json') -Raw | ConvertFrom-Json).tools.vpk.version
    $dlib = Join-Path $env:USERPROFILE ".nuget/packages/vpk/$vpkVersion/vendor/signing/Azure.CodeSigning.Dlib.dll"
    if (!(Test-Path $dlib)) { Fail 'Trusted Signing dlib not found; run dotnet tool restore' }
    $exe = Join-Path $stage 'SmartSnippets.exe'
    $signOutput = & $signtool.FullName sign /fd SHA256 /tr http://timestamp.acs.microsoft.com /td SHA256 /dlib $dlib /dmdf $metadata $exe 2>&1
    if ($LASTEXITCODE -ne 0) { $signOutput | Select-Object -Last 6 | ForEach-Object { Write-Host "$_" }; Fail 'Signing failed' }
    Assert-Signed $exe
    Write-Host 'SmartSnippets.exe signed and verified'
}

Step 'Portable zip'
$zipName = "SmartSnippets-win-x64-$Version.zip"
$zip = Join-Path $out $zipName
Compress-Archive -Path (Join-Path $out 'stage/SmartSnippets') -DestinationPath $zip
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::OpenRead($zip)
try {
    $entries = @($archive.Entries | ForEach-Object { $_.FullName.Replace('\', '/') })
    if (($entries | Where-Object { -not $_.StartsWith('SmartSnippets/') }).Count -or 'SmartSnippets/SmartSnippets.exe' -notin $entries -or 'SmartSnippets/Assets/TitleIcon.png' -notin $entries -or 'SmartSnippets/e_sqlite3.dll' -notin $entries) { Fail 'Invalid zip layout' }
} finally { $archive.Dispose() }
$hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$zip.sha256", "$hash  $zipName`n", [Text.UTF8Encoding]::new($false))

Step 'Velopack installer and update feed'
$env:DOTNET_ROLL_FORWARD = 'LatestMajor'
Push-Location $repository
try {
    dotnet tool restore | Out-Null
    $velopack = Join-Path $out 'velopack'
    $vpkArgs = @('vpk', 'pack', '--packId', $PackId, '--packVersion', $Version, '--packDir', $stage, '--mainExe', 'SmartSnippets.exe',
        '--packTitle', 'Smart Snippets', '--packAuthors', 'PMT Labs', '--icon', (Join-Path $repository 'src/SmartSnippets.Uno/Assets/SmartSnippets.ico'),
        '--outputDir', $velopack, '--channel', 'win', '--shortcuts', 'StartMenuRoot')
    if ($NotesFile) { $vpkArgs += @('--releaseNotes', (Resolve-Path $NotesFile).Path) }
    if (!$NoSign) { $vpkArgs += @('--azureTrustedSignFile', $metadata) }
    $vpkOutput = & dotnet @vpkArgs 2>&1
    if ($LASTEXITCODE -ne 0) { $vpkOutput | Select-Object -Last 12 | ForEach-Object { Write-Host "$_" }; Fail 'vpk pack failed' }
} finally { Pop-Location }
$setup = Get-ChildItem $velopack -Filter '*Setup.exe' | Select-Object -First 1
if (!$setup) { Fail 'Setup.exe was not produced' }
if (!$NoSign) { Assert-Signed $setup.FullName; Write-Host 'Setup.exe signed and verified' }
# The feed assets are everything except Velopack's own portable zip; the plain zip above replaces it.
$assets = @(Get-ChildItem $velopack -File | Where-Object { $_.Name -notlike '*Portable.zip' } | ForEach-Object { $_.FullName }) + $zip + "$zip.sha256"
Write-Host "Release files in $out :"
$assets | ForEach-Object { Write-Host ("  {0}  {1:N1} MB" -f (Split-Path -Leaf $_), ((Get-Item $_).Length / 1MB)) }

if ($Publish) {
    Step "Publish $tag"
    & gh release create $tag @assets --verify-tag --title "Smart Snippets $Version" --notes-file $NotesFile
    if ($LASTEXITCODE -ne 0) { Fail 'gh release create failed' }
    Write-Host "Published $tag"
} else {
    Write-Host "`nNot published (no -Publish)."
}
exit 0
