#requires -Version 5.1

. (Join-Path $PSScriptRoot 'update_object_catalog.ps1')

$script:ArtLanguages = [ordered]@{ en = 'en-us'; 'zh-CN' = 'zh-cn' }

function Get-WikiArtMenus([string]$Kind)
{
    if (-not $script:WikiMenus.Contains($Kind))
    { throw "No HoYoWiki menu configured for '$Kind'."
    }
    $menus = [ordered]@{}
    foreach ($language in $script:ArtLanguages.Keys)
    {
        $rows = Get-WikiMenu $script:WikiMenus[$Kind] $script:ArtLanguages[$language]
        $byName = @{}
        foreach ($row in $rows.Values)
        {
            $name = Get-NameKey $row.name
            if (-not $name)
            { continue
            }
            if (-not $byName.ContainsKey($name))
            {
                $byName[$name] = [Collections.Generic.List[string]]::new()
            }
            $byName[$name].Add([string]$row.entry_page_id)
        }
        $menus[$language] = @{ Rows = $rows; ByName = $byName }
    }
    return $menus
}

function Find-WikiArt($Names, $Menus, [switch]$SharedArt)
{
    $candidates = $null
    foreach ($language in $Menus.Keys)
    {
        $key = Get-NameKey $Names.$language
        $ids = $Menus[$language].ByName[$key]
        if (-not $ids)
        { continue
        }
        if ($null -eq $candidates)
        { $candidates = $ids.ToArray()
        } else
        { $candidates = @($candidates | Where-Object { $_ -in $ids })
        }
    }
    if ($null -eq $candidates)
    { return
    }
    if (-not $SharedArt -and $candidates.Count -ne 1)
    { throw 'Ambiguous or conflicting HoYoWiki names.'
    }
    if ($SharedArt)
    { $candidates = @($candidates | Sort-Object)
    }
    foreach ($menu in $Menus.Values)
    {
        foreach ($pageId in $candidates)
        {
            $url = [string]$menu.Rows[$pageId].icon_url
            if ($url)
            { return @{ PageId = $pageId; Url = $url }
            }
        }
    }
}

function Read-WikiArt([string]$Url)
{
    $uri = [uri]$Url
    if (-not $uri.IsAbsoluteUri -or $uri.Scheme -ne 'https' -or $uri.Host -notmatch '\.(hoyolab|hoyoverse)\.com$')
    {
        throw 'Unexpected HoYoWiki image URL.'
    }
    for ($attempt = 0; $attempt -lt 3; $attempt++)
    {
        try
        {
            $response = Invoke-WebRequest -Uri $uri -UseBasicParsing -TimeoutSec 25 -Headers @{
                Referer = 'https://wiki.hoyolab.com/'
            }
            return $response.RawContentStream
        } catch
        {
            $response = $_.Exception.Response
            if ($attempt -eq 2 -or ($null -ne $response -and [int]$response.StatusCode -notin 429, 500, 502, 503, 504))
            {
                throw
            }
            Start-Sleep -Seconds (1 + $attempt)
        }
    }
}

function ConvertTo-ArtThumbnail([IO.Stream]$Stream)
{
    $decoder = [System.Windows.Media.Imaging.BitmapDecoder]::Create($Stream, 'PreservePixelFormat', 'OnLoad')
    $source = $decoder.Frames[0]
    $longest = [Math]::Max($source.PixelWidth, $source.PixelHeight)
    if ($longest -gt 256)
    {
        $scale = 256.0 / $longest
        $source = [System.Windows.Media.Imaging.TransformedBitmap]::new(
            $source, [System.Windows.Media.ScaleTransform]::new($scale, $scale))
    }
    $encoder = [System.Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($source))
    $output = [IO.MemoryStream]::new()
    try
    {
        $encoder.Save($output)
        return ,$output.ToArray()
    } finally
    { $output.Dispose()
    }
}

function Write-NewObjectArt([string]$Target, [byte[]]$ImageBytes)
{
    $folder = [IO.Path]::GetDirectoryName($Target)
    [void][IO.Directory]::CreateDirectory($folder)
    $temporary = Join-Path $folder ('.object-art-' + [guid]::NewGuid().ToString('N') + '.tmp')
    try
    {
        [IO.File]::WriteAllBytes($temporary, $ImageBytes)
        [IO.File]::Move($temporary, $Target)
        return $true
    } catch [IO.IOException]
    {
        if (-not [IO.File]::Exists($Target))
        { throw
        }
        return $false
    } finally
    { [IO.File]::Delete($temporary)
    }
}

function Update-ObjectArt([string]$CatalogPath, [string]$ArtRoot, [string]$TaxonomyPath)
{
    $ErrorActionPreference = 'Stop'
    $catalog = ConvertFrom-Json -InputObject ([IO.File]::ReadAllText($CatalogPath))
    if ($catalog.objects -isnot [array])
    { throw 'The catalog must contain an objects array.'
    }
    $taxonomy = ConvertFrom-Json -InputObject ([IO.File]::ReadAllText($TaxonomyPath))
    $artFolders = @{}
    foreach ($category in $taxonomy.categories)
    {
        if (-not $category.isObjectCategory)
        { continue
        }
        $folder = $category.artFolder
        if ($null -eq $folder)
        { continue
        }
        if ($folder -notmatch '\A[A-Za-z0-9][A-Za-z0-9_-]*\z')
        {
            throw "Invalid art folder for '$($category.id)'."
        }
        $artFolders[$category.id] = $folder
    }
    $menus = @{}
    $menuErrors = @{}
    $thumbnails = [Collections.Generic.Dictionary[string, byte[]]]::new([StringComparer]::Ordinal)
    $downloaded = $existing = $skipped = $failed = 0
    $travelerPath = if ($artFolders.ContainsKey('character'))
    {
        Join-Path $ArtRoot "$($artFolders.character)/Traveler.png"
    }
    $nightHuntIds = 'Aether-NightHuntInSnow', 'Lumine-NightHuntInSnow'
    $nightHunt = $catalog.objects | Where-Object { $_.kind -eq 'outfit' -and $_.id -in $nightHuntIds } | Select-Object -First 1

    foreach ($item in $catalog.objects)
    {
        $id = [string]$item.id
        $kind = [string]$item.kind
        if ($kind -eq 'character' -and $id -eq 'Paimon')
        { $skipped++; continue
        }
        try
        {
            if ($id -notmatch '\A[A-Za-z0-9][A-Za-z0-9-]*\z' -or -not $artFolders.ContainsKey($kind))
            {
                throw 'Invalid catalog ID or kind.'
            }
            $relativePath = "$($artFolders[$kind])/$id.png"
            $target = Join-Path $ArtRoot $relativePath
            if ([IO.File]::Exists($target))
            { $existing++; continue
            }

            $isTraveler = $kind -eq 'character' -and $id -in 'Aether', 'Lumine'
            $isNightHunt = $kind -eq 'outfit' -and $id -in $nightHuntIds
            if ($isTraveler -and [IO.File]::Exists($travelerPath))
            {
                $sourceKey = $travelerPath
                $sourceLabel = 'local Traveler.png'
            } else
            {
                if (-not $menus.ContainsKey($kind) -and -not $menuErrors.ContainsKey($kind))
                {
                    try
                    { $menus[$kind] = Get-WikiArtMenus $kind
                    } catch
                    { $menuErrors[$kind] = $_.Exception.Message
                    }
                }
                if ($menuErrors.ContainsKey($kind))
                {
                    if ($isNightHunt)
                    { $skipped++; continue
                    }
                    throw $menuErrors[$kind]
                }
                $names = if ($isNightHunt)
                { $nightHunt.names
                } else
                { $item.names
                }
                $match = Find-WikiArt $names $menus[$kind] -SharedArt:$isNightHunt
                if (-not $match -and $isTraveler)
                { $match = Find-WikiArt @{ en = 'Traveler' } $menus[$kind]
                }
                if (-not $match -and $isNightHunt)
                { $skipped++; continue
                }
                if (-not $match)
                { throw 'No matching HoYoWiki icon.'
                }
                $sourceKey = $match.Url
                $sourceLabel = "HoYoWiki page $($match.PageId)"
            }

            if (-not $thumbnails.ContainsKey($sourceKey))
            {
                Add-Type -AssemblyName PresentationCore
                $stream = if ($sourceKey -eq $travelerPath)
                { [IO.File]::OpenRead($sourceKey)
                } else
                { Read-WikiArt $sourceKey
                }
                try
                { $thumbnails[$sourceKey] = ConvertTo-ArtThumbnail $stream
                } finally
                { $stream.Dispose()
                }
            }
            if (Write-NewObjectArt $target $thumbnails[$sourceKey])
            {
                $downloaded++
                Write-Host "$relativePath <- $sourceLabel"
            } else
            { $existing++
            }
        } catch
        {
            $failed++
            Write-Warning "${id}: $($_.Exception.Message)"
        }
    }
    Write-Host "Added: $downloaded; existing: $existing; skipped: $skipped; failed: $failed."
    if ($failed)
    { return 1
    }
    return 0
}

if ($MyInvocation.InvocationName -ne '.')
{
    $projectRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
    $resources = Join-Path $projectRoot 'Resources'
    try
    {
        if ($PSVersionTable.PSEdition -eq 'Desktop')
        {
            [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        }
        exit (Update-ObjectArt (Join-Path $resources 'Data/ObjectCatalog.json') (Join-Path $resources 'ObjectArt') (
                Join-Path $resources 'Data/Classification.json'))
    } catch
    {
        Write-Error "Unable to update object images: $($_.Exception.Message)"
        exit 1
    }
}
