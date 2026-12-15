<#
.SYNOPSIS
  Builds the desktop softphone as an MSIX package, for the Microsoft Store or a local test install.

.DESCRIPTION
  1. Publishes desktop/SIPSorcery.Softphone.csproj, self-contained for win-x64 (the Store doesn't
     install .NET, so the runtime goes in the package).
  2. Lays out the package: the published app, Assets, and Package.appxmanifest with its tokens
     filled in, as AppxManifest.xml.
  3. Indexes the images into resources.pri, so Windows picks each one's right scale and size.
  4. Packs it with makeappx, which also checks the manifest against its schema.
  5. With -CertificatePath, signs it, for installing on a test PC. A package for the Store is left
     unsigned: the Store signs it.

  Needs the .NET SDK and the Windows SDK (makeappx, makepri, signtool). The output is
  store/bin/<Name>_<Version>_x64.msix.

.EXAMPLE
  ./build-msix.ps1
  A local test build, with the placeholder identity.

.EXAMPLE
  ./build-msix.ps1 -Name 12345SIPSorcery.SIPSorcerySoftphone -Publisher "CN=00000000-0000-0000-0000-000000000000" -PublisherDisplayName "SIPSorcery"
  A Store build: the identity values are Partner Center's (the app's Product identity page). The
  softphone-windows workflow builds one this way for a release tag.
#>
[CmdletBinding()]
param(
    [string]$Name = 'SIPSorcery.Softphone.Dev',
    [string]$Publisher = 'CN=SIPSorcery Dev',
    [string]$PublisherDisplayName = 'SIPSorcery (test build)',
    [string]$DisplayName = 'SIPSorcery Softphone',
    # Four numbers. The Store needs the first not to be 0 and the last to be 0, and customers get the
    # highest version, so each release goes up. Default: ../Version.props's, so 1.0.1 gives 1.0.1.0.
    # The exe gets the same version, for the foot of Settings.
    [string]$Version,
    # A .pfx whose subject is $Publisher, to sign a test build. Not for the Store.
    [string]$CertificatePath,
    [string]$CertificatePassword
)

$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$project = Join-Path $here '..\desktop\SIPSorcery.Softphone.csproj' | Resolve-Path
$bin = Join-Path $here 'bin'
$publish = Join-Path $bin 'publish'
$layout = Join-Path $bin 'layout'
$priRoot = Join-Path $bin 'pri'

function Find-SdkTool([string]$tool) {
    $kits = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
    $found = Get-ChildItem $kits -Directory -Filter '10.*' -ErrorAction SilentlyContinue |
        Sort-Object { [version]$_.Name } -Descending |
        ForEach-Object { Join-Path $_.FullName "x64\$tool" } |
        Where-Object { Test-Path $_ } |
        Select-Object -First 1
    if (-not $found) { throw "$tool wasn't found: install the Windows SDK." }
    $found
}

# makeappx and makepri list every file they touch, so their output is shown only if they fail.
function Invoke-Tool([string]$exe, [string[]]$arguments) {
    # Windows PowerShell 5.1 turns a tool's stderr into errors, which 'Stop' would throw on even when
    # the tool succeeds. The exit code says whether it failed.
    $ErrorActionPreference = 'Continue'
    $output = & $exe @arguments 2>&1
    if ($LASTEXITCODE -ne 0) {
        $output | Write-Host
        throw "$(Split-Path $exe -Leaf) failed ($LASTEXITCODE)."
    }
}

if (-not $Version) {
    $props = Join-Path $here '..\Version.props'
    $softphoneVersion = ([xml](Get-Content $props -Raw)).Project.PropertyGroup.SoftphoneVersion | Where-Object { $_ } | Select-Object -First 1
    $Version = "$softphoneVersion.0"
}
if ($Version -notmatch '^\d+\.\d+\.\d+\.\d+$') { throw "Version must be four numbers, not '$Version'." }
$appVersion = ($Version.Split('.')[0..2]) -join '.'

$makeappx = Find-SdkTool 'makeappx.exe'
$makepri = Find-SdkTool 'makepri.exe'
$windowsSdk = Split-Path (Split-Path (Split-Path $makeappx)) -Leaf

Write-Host "Packaging $DisplayName $Version as $Name ($Publisher), with .NET SDK $(& dotnet --version) and Windows SDK $windowsSdk"
foreach ($dir in $publish, $layout, $priRoot) {
    if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
}

# 1. The app, self-contained. English only: the app's own text is English, and this drops the
#    framework's other languages. No .pdb files.
Invoke-Tool 'dotnet' @('publish', $project, '-c', 'Release', '-r', 'win-x64', '--self-contained',
    "-p:SoftphoneVersion=$appVersion", '-p:SatelliteResourceLanguages=en', '-p:DebugType=none',
    '-o', $publish, '-nologo', '-v', 'q')

# 2. The layout. The packages' IntelliSense .xml files are left out; softphone.sample.json isn't
#    needed either (accounts are added in the app).
Copy-Item $publish $layout -Recurse
Get-ChildItem $layout -File | Where-Object { $_.Extension -in '.xml', '.pdb' -or $_.Name -eq 'softphone.sample.json' } |
    Remove-Item -Force
Copy-Item (Join-Path $here 'Assets') (Join-Path $layout 'Assets') -Recurse

$manifest = Get-Content (Join-Path $here 'Package.appxmanifest') -Raw -Encoding UTF8
$values = @{
    Name = $Name; Publisher = $Publisher; PublisherDisplayName = $PublisherDisplayName
    DisplayName = $DisplayName; Version = $Version
}
foreach ($key in $values.Keys) {
    $manifest = $manifest.Replace("`$$key`$", [System.Security.SecurityElement]::Escape($values[$key]))
}
if ($manifest -match '\$\w+\$') { throw "Token $($Matches[0]) left in the manifest." }
# UTF-8 without a BOM, in Windows PowerShell 5.1 as well as 7 (5.1's Set-Content can't write that).
[System.IO.File]::WriteAllText((Join-Path $layout 'AppxManifest.xml'), $manifest, (New-Object System.Text.UTF8Encoding $false))

# 3. resources.pri, from just the manifest and the images, so the app's own files aren't indexed.
New-Item $priRoot -ItemType Directory | Out-Null
Copy-Item (Join-Path $layout 'AppxManifest.xml') $priRoot
Copy-Item (Join-Path $here 'Assets') (Join-Path $priRoot 'Assets') -Recurse
$priConfig = Join-Path $bin 'priconfig.xml'
Invoke-Tool $makepri @('createconfig', '/cf', $priConfig, '/dq', 'en-US', '/pv', '10.0.0', '/o')
# The default config splits each scale into its own .pri, for resource packages in a bundle. This
# is one package, so every image goes in the one resources.pri.
$config = [xml](Get-Content $priConfig -Raw)
$packaging = $config.resources.SelectSingleNode('packaging')
if ($packaging) { [void]$config.resources.RemoveChild($packaging) }
$config.Save($priConfig)
Invoke-Tool $makepri @('new', '/pr', $priRoot, '/cf', $priConfig, '/mn', (Join-Path $priRoot 'AppxManifest.xml'),
    '/of', (Join-Path $layout 'resources.pri'), '/o')

# 4. The package.
$msix = Join-Path $bin "$($Name)_$($Version)_x64.msix"
Invoke-Tool $makeappx @('pack', '/d', $layout, '/p', $msix, '/o')

# 5. Signed only for a test install.
if ($CertificatePath) {
    $signtool = Find-SdkTool 'signtool.exe'
    $signArgs = @('sign', '/fd', 'SHA256', '/f', $CertificatePath)
    if ($CertificatePassword) { $signArgs += @('/p', $CertificatePassword) }
    Invoke-Tool $signtool ($signArgs + $msix)
}

$size = (Get-Item $msix).Length / 1MB
Write-Host ("Built {0} ({1:N0} MB){2}" -f $msix, $size, $(if ($CertificatePath) { ', signed' } else { ', unsigned (the Store signs it)' }))
