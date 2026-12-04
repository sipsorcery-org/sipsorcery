# Adds the SIPSorcery WebRTC audio/video source to a Unity project created from Unity's
# "Get Started With Unity" template:
#
#   - builds SIPSorcery and SIPSorcery.VP9 (the pure C# VP9 codec) for netstandard2.1, the
#     profile Unity's player consumes, and copies them, with their dependencies, into
#     Assets/Plugins/SIPSorcery. All managed: nothing native to install;
#   - copies this folder's Assets (the streaming script and the scene setup editor script)
#     into the project.
#
#   ./setup.ps1 -ProjectPath "C:\Users\me\My project" [-SipsorceryRoot C:\dev\sipsorcery]
#
# Run it with the project closed in Unity, and again after changing the library source.

param(
    [Parameter(Mandatory = $true)]
    [string]$ProjectPath,
    [string]$SipsorceryRoot = "$PSScriptRoot\..\..\.."
)

$ErrorActionPreference = "Stop"
$project = (Resolve-Path $ProjectPath).Path
$repoRoot = (Resolve-Path $SipsorceryRoot).Path

if (-not (Test-Path "$project\Assets") -or -not (Test-Path "$project\ProjectSettings")) {
    throw "'$project' is not a Unity project (no Assets and ProjectSettings folders)."
}
if (-not (Test-Path "$project\Assets\Prefabs\PlayerRobot.prefab")) {
    Write-Warning ("'$project' doesn't look like it came from the Get Started template (no Assets\Prefabs\PlayerRobot.prefab). " +
        "The stream works from any scene with a camera tagged MainCamera, but the scene setup won't apply.")
}

$plugins = "$project\Assets\Plugins\SIPSorcery"
$staging = Join-Path ([IO.Path]::GetTempPath()) "sipsorcery-unity-plugins"

New-Item -ItemType Directory -Force $plugins | Out-Null
Remove-Item $staging -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $staging | Out-Null

# The netstandard2.1 build references the 8.0 Microsoft.Extensions.* packages (see
# src/Directory.Packages.props). That matters here: Unity 6000.5 and later ship their own v8.0
# Microsoft.Extensions.* / System.Diagnostics.DiagnosticSource (Editor\Data\BCLExtensions),
# which always win over Assets/Plugins copies at compile time, and a 10.x reference would make
# every script fail to compile with CS1705.
Write-Host "Publishing SIPSorcery (netstandard2.1) with dependencies..."
dotnet publish "$repoRoot\src\SIPSorcery\SIPSorcery.csproj" -c Release -f netstandard2.1 -o "$staging\out" | Out-Null
if ($LASTEXITCODE -ne 0) { throw "dotnet publish of SIPSorcery failed." }

Write-Host "Publishing SIPSorcery.VP9 (netstandard2.1)..."
dotnet publish "$repoRoot\src\Codecs\SIPSorcery.VP9\SIPSorcery.VP9.csproj" -c Release -f netstandard2.1 -o "$staging\out" | Out-Null
if ($LASTEXITCODE -ne 0) { throw "dotnet publish of SIPSorcery.VP9 failed." }

# Copy the managed assemblies, skipping reference/facade assemblies Unity provides itself.
$skip = @("netstandard.dll", "Microsoft.CSharp.dll")
$newSet = Get-ChildItem "$staging\out" -Filter "*.dll" | Where-Object { $skip -notcontains $_.Name }
$newSet | ForEach-Object { Copy-Item $_.FullName $plugins -Force }

# Assets/Plugins/SIPSorcery belongs to this script: remove DLLs from a previous run that are
# no longer in the dependency closure (FFmpeg.AutoGen and SIPSorceryMedia.FFmpeg, from when this
# example encoded VP8 with FFmpeg). Older copies of this example put the DLLs straight into
# Assets/Plugins; Unity refuses duplicate assemblies, so remove those too (by name: the current
# set, and the ones SIPSorcery has since dropped).
$keep = @($newSet.Name)
$formerFlat = $keep + @("Common.Logging.dll", "Common.Logging.Core.dll", "Makaretu.Dns.dll", "Makaretu.Dns.Multicast.dll",
    "SimpleBase.dll", "System.Net.IPNetwork.dll", "System.Reflection.TypeExtensions.dll", "Tmds.LibC.dll", "SIPSorcery.VP8.dll",
    "FFmpeg.AutoGen.dll", "SIPSorceryMedia.FFmpeg.dll")
$stale = @(Get-ChildItem $plugins -Filter "*.dll" | Where-Object { $keep -notcontains $_.Name }) +
         @(Get-ChildItem "$project\Assets\Plugins" -Filter "*.dll" | Where-Object { $formerFlat -contains $_.Name })
foreach ($dll in $stale) {
    Write-Host "Removing old plugin $($dll.FullName.Substring($dll.FullName.LastIndexOf('\Assets\') + 1))."
    Remove-Item $dll.FullName -Force
    Remove-Item "$($dll.FullName).meta" -Force -ErrorAction SilentlyContinue
}

# Copy the example's own files.
$overlay = "$PSScriptRoot\Assets"
Get-ChildItem $overlay -Recurse -File | ForEach-Object {
    $relative = $_.FullName.Substring($overlay.Length + 1)
    $target = Join-Path "$project\Assets" $relative
    New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
    Copy-Item $_.FullName $target -Force
    Write-Host "Copied Assets\$relative"
}

Write-Host "Plugins in ${plugins}:"
Get-ChildItem $plugins -Filter "*.dll" | ForEach-Object { Write-Host "  $($_.Name)" }
Write-Host "Done. Open the project in Unity, press Play in GetStarted_Scene, then browse to http://localhost:8081."
