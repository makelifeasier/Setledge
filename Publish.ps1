[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string]$OutputDirectory,
    [switch]$FrameworkDependent
)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'src\Setledge\Setledge.csproj'
$output = [IO.Path]::GetFullPath($OutputDirectory)
if ((Test-Path -LiteralPath $output) -and (Get-ChildItem -LiteralPath $output -Force | Select-Object -First 1)) {
    throw "Choose a new or empty output folder: $output"
}

$publish = @('publish', $project, '-c', 'Release', '-r', 'win-x64',
    "-p:SelfContained=$((-not $FrameworkDependent).ToString().ToLowerInvariant())",
    '-p:PublishSingleFile=true', '-p:PublishTrimmed=false', '-p:DebugType=None', '-p:DebugSymbols=false',
    "-p:PathMap=$PSScriptRoot=/_/Setledge", '-o', $output)
& dotnet @publish
if ($LASTEXITCODE -ne 0) { throw "Setledge publish failed ($LASTEXITCODE)." }

Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'LICENSE') -Destination $output
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'README.en.md') -Destination (Join-Path $output 'README.md')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'THIRD_PARTY_NOTICES.md') -Destination $output
if (-not $FrameworkDependent) {
    $assets = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'src\Setledge\obj\project.assets.json') -Raw | ConvertFrom-Json
    $frameworks = $assets.project.frameworks.PSObject.Properties.Value
    $runtimePacks = $frameworks.downloadDependencies | Where-Object { $_.name -match '^Microsoft\.(NETCore|WindowsDesktop)\.App\.Runtime\.win-x64$' }
    $noticeFolder = New-Item -Path (Join-Path $output 'licenses') -ItemType Directory
    foreach ($pack in $runtimePacks) {
        $version = [regex]::Match($pack.version, '\d+(?:\.\d+)+(?:-[^,\]\s]+)?').Value
        foreach ($cache in $assets.packageFolders.PSObject.Properties.Name) {
            $package = Join-Path $cache (Join-Path $pack.name.ToLowerInvariant() $version)
            if (-not (Test-Path -LiteralPath $package)) { continue }
            Get-ChildItem -LiteralPath $package -File | Where-Object Name -Match '^(license|third.party.notices)' |
                ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $noticeFolder.FullName ($pack.name + '-' + $_.Name)) }
            break
        }
    }
}
Write-Output $output
