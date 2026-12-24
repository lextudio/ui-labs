<#
.SYNOPSIS
Checks that every package has its symbols, before anything is published.
.DESCRIPTION
nuget.org takes a .snupkg only when each .pdb in it belongs to the .dll of the same path in the .nupkg, and a published version
cannot be repaired. So every package needs a .snupkg beside it, and every assembly built here a portable .pdb with the same id
that names the source files of one commit. Needs no module.
.EXAMPLE
pwsh .github/check-symbols.ps1 dist
#>
param(
    [Parameter(Mandatory)] [string] $Folder,
    # The assemblies built in this repository and its submodule; the others in a tool package come from other packages.
    [string] $Ours = '^(LeXtudio\.|Microsoft\.Maui\.DevFlow\.)',
    # The commit that Source Link must name; none: any commit.
    [string] $Commit = ''
)
$ErrorActionPreference = 'Stop'
$sourceLink = [guid] 'CC110556-A091-4D38-9FEC-25AB9A351A6A'

function Read-Entry([IO.Compression.ZipArchiveEntry] $Entry) {
    $memory = [IO.MemoryStream]::new()
    $stream = $Entry.Open()
    try { $stream.CopyTo($memory) } finally { $stream.Dispose() }
    $memory.Position = 0
    , $memory
}

$problems = [Collections.Generic.List[string]]::new()
$packages = @(Get-ChildItem -LiteralPath $Folder -Filter *.nupkg | Where-Object Extension -eq '.nupkg')
if ($packages.Count -eq 0) { throw "No packages in $Folder." }
foreach ($package in $packages) {
    $symbolFile = [IO.Path]::ChangeExtension($package.FullName, '.snupkg')
    if (-not (Test-Path -LiteralPath $symbolFile)) { $problems.Add("$($package.Name): no .snupkg"); continue }
    $zip = [IO.Compression.ZipFile]::OpenRead($package.FullName)
    $symbols = [IO.Compression.ZipFile]::OpenRead($symbolFile)
    try {
        $checked = 0
        foreach ($entry in $zip.Entries | Where-Object { $_.Name -match $Ours -and $_.Name -like '*.dll' -and $_.Name -notlike '*.resources.dll' }) {
            $image = [Reflection.PortableExecutable.PEReader]::new((Read-Entry $entry))
            $codeView = $image.ReadDebugDirectory() | Where-Object Type -eq 'CodeView' | Select-Object -First 1
            $wanted = if ($codeView) { $image.ReadCodeViewDebugDirectoryData($codeView).Guid }
            $pdb = $symbols.GetEntry([IO.Path]::ChangeExtension($entry.FullName, '.pdb'))
            if (-not $pdb) { $problems.Add("$($package.Name): no symbols for $($entry.FullName)"); continue }
            $reader = [Reflection.Metadata.MetadataReaderProvider]::FromPortablePdbStream((Read-Entry $pdb)).GetMetadataReader()
            # The first 16 bytes of the id are the guid that the assembly names
            $id = [guid]::new([byte[]] ([Linq.Enumerable]::ToArray($reader.DebugMetadataHeader.Id)[0..15]))
            if ($id -ne $wanted) { $problems.Add("$($package.Name): the symbols of $($entry.FullName) belong to another build") }
            $link = ''
            foreach ($handle in $reader.CustomDebugInformation) {
                $information = $reader.GetCustomDebugInformation($handle)
                if ($reader.GetGuid($information.Kind) -eq $sourceLink) { $link = [Text.Encoding]::UTF8.GetString($reader.GetBlobBytes($information.Value)) }
            }
            if ($link -notmatch 'https://raw\.githubusercontent\.com/' -or ($Commit -and $link -notmatch [regex]::Escape($Commit))) {
                $problems.Add("$($package.Name): $($entry.FullName) names no source files$(if ($Commit) { " of $Commit" })")
            }
            $checked++
        }
        if ($checked -eq 0) { $problems.Add("$($package.Name): no assembly of ours in it") }
        Write-Host ('{0}: {1} assemblies with symbols' -f $package.Name, $checked)
    } finally { $zip.Dispose(); $symbols.Dispose() }
}
if ($problems.Count) { $problems | ForEach-Object { Write-Host "ERROR: $_" }; exit 1 }
Write-Host "All $($packages.Count) packages have their symbols."
