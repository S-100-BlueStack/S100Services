param(
    [Parameter(Mandatory = $true)]
    [string]$Destination
)

$ErrorActionPreference = 'Stop'
$root = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$gitRoot = & git -C $root rev-parse --show-toplevel
if ($LASTEXITCODE -ne 0 -or [System.IO.Path]::GetFullPath($gitRoot) -ne $root) {
    throw 'Run this script from its S100Services checkout.'
}

$target = [System.IO.Path]::GetFullPath($Destination)
$rootPrefix = $root + [System.IO.Path]::DirectorySeparatorChar
if ($target -eq $root -or $target.StartsWith($rootPrefix, [StringComparison]::OrdinalIgnoreCase) -or (Test-Path -LiteralPath $target)) {
    throw 'Choose a new directory outside the S100Services working tree.'
}

# The exported tree keeps the relative layout used by MSBuild. Only indexed source files
# are copied, so local connection files and build outputs cannot become runtime dependencies.
$sourcePaths = @(& git -C $root ls-files --cached -- 'src/Scheduler' 'src/ProductManagerCore' 'src/ProductCatalogue.Contracts' 'src/ProductCatalogue.Shared' 'tests/Scheduler.Tests')
if ($LASTEXITCODE -ne 0) { throw 'Could not inventory Scheduler source.' }
$paths = @($sourcePaths | Where-Object { $_ -match '\.(cs|csproj)$' -and $_ -ne 'src/ProductCatalogue.Contracts/ProductCatalogue.Contracts.csproj' })
$paths += @('Directory.Build.props', 'build/ArcGisPro.props', 'src/Scheduler/README.md')
foreach ($path in $paths) {
    $source = Join-Path $root $path
    if (-not (Test-Path -LiteralPath $source -PathType Leaf)) { throw "Missing source: $path" }
    if ((Get-Item -LiteralPath $source).Attributes -band [System.IO.FileAttributes]::ReparsePoint) { throw "Linked source: $path" }
}
foreach ($path in $paths) {
    $output = Join-Path $target $path
    [void][System.IO.Directory]::CreateDirectory([System.IO.Path]::GetDirectoryName($output))
    Copy-Item -LiteralPath (Join-Path $root $path) -Destination $output
}
Write-Host "Exported $($paths.Count) source and build files to $target."
