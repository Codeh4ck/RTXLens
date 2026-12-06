#Requires -Version 7.0
param([Parameter(Mandatory)][string] $Directory)

$ErrorActionPreference = 'Stop'
$repository = 'GameTechDev/PresentMon'
$headers = @{ Accept = 'application/vnd.github+json' }
$release = Invoke-RestMethod -Uri "https://api.github.com/repos/$repository/releases/latest" -Headers $headers -TimeoutSec 30
$tag = [string]$release.tag_name
$assets = @($release.assets | Where-Object name -Match '^PresentMon(?:-.+)?-x64\.exe$')
if ($release.draft -or $release.prerelease -or !$tag -or $assets.Count -ne 1)
{
    throw 'The latest official PresentMon release must have a stable tag and exactly one x64 console executable.'
}

$asset = $assets[0]
if ($asset.digest -notmatch '^sha256:([a-f0-9]{64})$')
{
    throw "Missing SHA-256 for PresentMon $tag."
}

$expected = $Matches[1]
[void][IO.Directory]::CreateDirectory($Directory)
$executable = Join-Path $Directory 'PresentMon.exe'
$license = Join-Path $Directory 'LICENSE.txt'
$suffix = [Guid]::NewGuid().ToString('N') + '.download'
$pendingExecutable = "$executable.$suffix"
$pendingLicense = "$license.$suffix"
$tagPath = [Uri]::EscapeDataString($tag)

try
{
    $downloadExecutable = !(Test-Path -LiteralPath $executable -PathType Leaf) -or
        (Get-FileHash -LiteralPath $executable).Hash -ne $expected
    if ($downloadExecutable)
    {
        Invoke-WebRequest -Uri $asset.browser_download_url -OutFile $pendingExecutable -TimeoutSec 60
        if ((Get-FileHash -LiteralPath $pendingExecutable).Hash -ne $expected)
        {
            throw "PresentMon $tag download does not match its release digest."
        }
    }

    Invoke-WebRequest -Uri "https://raw.githubusercontent.com/$repository/$tagPath/LICENSE.txt" -OutFile $pendingLicense -TimeoutSec 30
    [IO.File]::Move($pendingLicense, $license, $true)
    if ($downloadExecutable)
    {
        [IO.File]::Move($pendingExecutable, $executable, $true)
    }
}
finally
{
    [IO.File]::Delete($pendingExecutable)
    [IO.File]::Delete($pendingLicense)
}
