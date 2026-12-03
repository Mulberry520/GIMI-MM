#requires -Version 5.1

$script:WikiEndpoint = 'https://sg-wiki-api-static.hoyolab.com/hoyowiki/wapi'
$script:WikiLanguages = [ordered]@{ en = 'en-us'; 'zh-CN' = 'zh-cn'; 'ja-JP' = 'ja-jp'; 'ko-KR' = 'ko-kr' }
$script:WikiMenus = [ordered]@{ character = '2'; weapon = '4'; outfit = '34' }
$script:WikiFilters = @{
    character = [ordered]@{
        element = 'character_vision'; weaponType = 'character_weapon'; rarity = 'character_rarity'
        region = 'character_region'; property = 'character_property'
    }
    weapon = [ordered]@{ weaponType = 'weapon_type'; rarity = 'weapon_rarity'; property = 'weapon_property' }
    outfit = [ordered]@{ rarity = 'filter_key_52' }
}
$script:RequiredFacets = @{
    character = @('element', 'weaponType', 'rarity', 'region')
    weapon = @('weaponType', 'rarity', 'property')
    outfit = @('rarity')
}
# Verified catalog defaults for Wiki entries with unpublished filters.
$script:WikiDefaults = @{
    '13' = @{ region = 'Other' }
    '9020' = @{ element = '' }
    '9021' = @{ element = '' }
    '13830' = @{ rarity = 5; weaponType = '' }
    '13836' = @{ rarity = 5; weaponType = '' }
}

function ConvertTo-CatalogValue($Value) {
    if ($Value -is [pscustomobject]) {
        $map = [ordered]@{}
        foreach ($property in $Value.PSObject.Properties) {
            $map[$property.Name] = ConvertTo-CatalogValue $property.Value
        }
        return $map
    }
    if ($Value -is [array]) {
        return ,@(
            foreach ($item in $Value) { ConvertTo-CatalogValue $item }
        )
    }
    return $Value
}

function Invoke-WikiRequest([string]$Path, [string]$Language, $Payload = $null) {
    $headers = @{
        Origin = 'https://wiki.hoyolab.com'
        Referer = 'https://wiki.hoyolab.com/'
        'x-rpc-wiki_app' = 'genshin'
        'x-rpc-language' = $Language
        'x-rpc-client_type' = '4'
    }
    $request = @{
        Uri = "$script:WikiEndpoint/$Path"
        Headers = $headers
        TimeoutSec = 25
    }
    if ($null -ne $Payload) {
        $request.Method = 'Post'
        $request.ContentType = 'application/json'
        $request.Body = ConvertTo-Json -InputObject $Payload -Compress
    }
    for ($attempt = 0; $attempt -lt 3; $attempt++) {
        try {
            return Invoke-RestMethod @request
        }
        catch {
            $response = $_.Exception.Response
            if ($attempt -eq 2 -or ($null -ne $response -and [int]$response.StatusCode -notin 429, 500, 502, 503, 504)) {
                throw
            }
            Start-Sleep -Seconds (1 + $attempt)
        }
    }
}

function Get-WikiMenu([string]$Menu, [string]$Language) {
    $entries = [ordered]@{}
    for ($page = 1; $page -le 100; $page++) {
        $response = Invoke-WikiRequest 'get_entry_page_list' $Language @{
            menu_id = $Menu; page_num = $page; page_size = 50; filters = @(); use_es = $true
        }
        if ($response.retcode -ne 0 -or $null -eq $response.data) {
            throw "HoYoWiki menu $Menu ($Language): $($response.message)"
        }
        $previous = $entries.Count
        foreach ($row in $response.data.list) {
            $entries[[string]$row.entry_page_id] = $row
        }
        if ($entries.Count -ge [int]$response.data.total) {
            return $entries
        }
        if ($entries.Count -eq $previous) {
            throw "HoYoWiki menu $Menu ($Language) returned an empty or repeated page."
        }
    }
    throw "HoYoWiki menu $Menu ($Language) exceeded 100 pages."
}

function Get-WikiPage([hashtable]$Cache, [string]$PageId, [string]$Language) {
    $key = "$PageId/$Language"
    if (-not $Cache.ContainsKey($key)) {
        $response = Invoke-WikiRequest "entry_page?entry_page_id=$([uri]::EscapeDataString($PageId))" $Language
        $Cache[$key] = if ($response.retcode -eq 0) { $response.data.page }
    }
    return $Cache[$key]
}

function ConvertTo-ObjectId([string]$Name) {
    $ascii = $Name.Normalize([Text.NormalizationForm]::FormKD) -replace "[\p{Mn}'\u2019]", ''
    $words = foreach ($word in [regex]::Matches($ascii, '[A-Za-z0-9]+')) {
        $word.Value.Substring(0, 1).ToUpperInvariant() + $word.Value.Substring(1)
    }
    if (-not $words) {
        throw [ArgumentException]::new("Cannot derive an ID from '$Name'.")
    }
    return $words -join ''
}

function Get-NameKey([string]$Name) {
    return ($Name.Normalize([Text.NormalizationForm]::FormKC) -replace '[^\p{L}\p{N}]', '').ToLowerInvariant()
}

function Get-CatalogKeys($Item) {
    foreach ($name in @($Item.id, $Item.names.en) + @($Item.aliases) + @($Item.aliase)) {
        if ($name) {
            $normalized = Get-NameKey $name
            if ($normalized) { "$($Item.kind)/$($Item.ownerId)/$normalized" }
        }
    }
}

function Add-CatalogIndex($Index, $Item) {
    if ($Index.ById.ContainsKey($Item.id)) { throw "Duplicate catalog ID: $($Item.id)" }
    $Index.ById[$Item.id] = $Item
    foreach ($key in Get-CatalogKeys $Item) {
        if (-not $Index.ByKey.ContainsKey($key)) {
            $Index.ByKey[$key] = @{}
        }
        $Index.ByKey[$key][$Item.id] = $Item
    }
}

function Find-CatalogItem($Index, [string]$Kind, [string]$Id, [string]$Name, [string]$Owner) {
    $existing = $Index.ById[$Id]
    if ($null -ne $existing) {
        if ($existing.kind -ne $Kind -or [string]$existing.ownerId -ne $Owner) {
            throw [ArgumentException]::new("ID $Id already belongs to a different kind or owner.")
        }
        return $existing
    }
    $matched = @{}
    foreach ($key in @((Get-NameKey $Id), (Get-NameKey $Name))) {
        $matches = $Index.ByKey["$Kind/$Owner/$key"]
        if ($matches) {
            foreach ($idKey in $matches.Keys) { $matched[$idKey] = $matches[$idKey] }
        }
    }
    if ($matched.Count -gt 1) {
        throw [ArgumentException]::new("Ambiguous name or alias for ${Id}: $($matched.Keys -join ', ')")
    }
    return $matched.Values | Select-Object -First 1
}

function Get-WikiFacets([string]$Kind, $Filters) {
    $facets = [ordered]@{}
    foreach ($facet in $script:WikiFilters[$Kind].Keys) {
        $key = $script:WikiFilters[$Kind][$facet]
        $option = if ($Filters -is [System.Collections.IDictionary]) { $Filters[$key] } else { $Filters.$key }
        $values = @($option.values | Where-Object { $null -ne $_ })
        if ($values.Count -eq 0) { continue }
        $value = $values[0]
        if ($facet -eq 'rarity') {
            $enum = [string]($option.value_types | Select-Object -First 1).enum_string
            $rarityText = if ($enum) { $enum } else { [string]$value }
            if ($rarityText -match '\d+') { $value = [int]$Matches[0] }
            else {
                $value = [regex]::Matches($rarityText, '★').Count
                if ($value -eq 0) { continue }
            }
        }
        $facets[$facet] = $value
    }
    if ($Kind -eq 'weapon' -and $facets.rarity -in 1, 2 -and -not $facets.Contains('property')) {
        $facets['property'] = ''
    }
    return $facets
}

function Get-OutfitOwners($Page, [string]$PageId, [hashtable]$CharactersByPage, $Index) {
    $linked = @{}
    foreach ($module in $Page.modules) {
        foreach ($component in $module.components) {
            if ($component.component_id -ne 'baseInfo' -or -not $component.data) { continue }
            $info = ConvertFrom-Json -InputObject $component.data
            foreach ($field in $info.list) {
                if (([string]$field.key).Trim() -notin 'Character', '角色') { continue }
                foreach ($value in $field.value) {
                    if ($value -isnot [string] -or -not $value.StartsWith('$[') -or -not $value.EndsWith(']$')) { continue }
                    foreach ($link in (ConvertFrom-Json -InputObject $value.Substring(1, $value.Length - 2))) {
                        $target = [string]$link.ep_id
                        if ($target -ne $PageId -and $CharactersByPage.ContainsKey($target)) {
                            $owners = $CharactersByPage[$target]
                            $linked[($owners -join '/')] = $owners
                        }
                    }
                }
            }
        }
    }
    if ($linked.Count -eq 1) {
        return $linked.Values | ForEach-Object { $_ }
    }
    if ($linked.Count -eq 0 -and ([string]$Page.desc).TrimStart() -match '^(.+?)[\u2019'']s outfit\b') {
        $owners = $Index.ByKey[('character//'+(Get-NameKey $Matches[1]))]
        if ($owners -and $owners.Count -eq 1) { return $owners.Keys }
    }
}

function Assert-CatalogItem($Item) {
    $missing = @(
        foreach ($language in $script:WikiLanguages.Keys) {
            if ($Item.names[$language] -isnot [string] -or -not $Item.names[$language].Trim()) { "names.$language" }
        }
        foreach ($facet in $script:RequiredFacets[$Item.kind]) {
            if ($null -eq $Item.facets[$facet]) { "facets.$facet" }
        }
    )
    if ($Item.facets.rarity -isnot [ValueType] -or $Item.facets.rarity -le 0) { $missing += 'positive facets.rarity' }
    if ($missing.Count) {
        throw [ArgumentException]::new("Incomplete data: $($missing -join ', ').")
    }
}

function Merge-CatalogMap($Current, $Incoming, $Defaults = $null) {
    $merged = [ordered]@{}
    foreach ($map in @($Current, $Incoming)) {
        if ($null -eq $map) { continue }
        foreach ($key in $map.Keys) { $merged[$key] = $map[$key] }
    }
    if ($Defaults) {
        foreach ($key in $Defaults.Keys) {
            if (-not $merged.Contains($key)) { $merged[$key] = $Defaults[$key] }
        }
    }
    return $merged
}

function Sync-CatalogItem($Index, $Candidate, $Existing, $Defaults, $Report) {
    if ($null -eq $Existing) {
        $Candidate.facets = Merge-CatalogMap $null $Candidate.facets $Defaults
        Assert-CatalogItem $Candidate
        Add-CatalogIndex $Index $Candidate
        $Index.Items.Add($Candidate)
        $Report.Added.Add($Candidate.id)
        return $Candidate
    }
    $updated = Merge-CatalogMap $Existing $null
    $updated.names = Merge-CatalogMap $Existing.names $Candidate.names
    $updated.facets = Merge-CatalogMap $Existing.facets $Candidate.facets $Defaults
    Assert-CatalogItem $updated
    if ((ConvertTo-Json -InputObject $Existing -Depth 100 -Compress) -cne (ConvertTo-Json -InputObject $updated -Depth 100 -Compress)) {
        foreach ($key in Get-CatalogKeys $Existing) {
            $Index.ByKey[$key].Remove($Existing.id)
        }
        $Index.ById.Remove($Existing.id)
        $Existing.names = $updated.names
        $Existing.facets = $updated.facets
        Add-CatalogIndex $Index $Existing
        $Report.Updated.Add($Existing.id)
    }
    return $Existing
}

function Add-WikiCatalogItems($Index, [hashtable]$Protected, $Report) {
    $pageCache = @{}
    $charactersByPage = @{}
    foreach ($kind in $script:WikiMenus.Keys) {
        $locales = @{}
        foreach ($language in $script:WikiLanguages.Keys) {
            $locales[$language] = Get-WikiMenu $script:WikiMenus[$kind] $script:WikiLanguages[$language]
        }
        if ($locales.en.Count -eq 0) { throw "HoYoWiki returned an empty English $kind list." }
        foreach ($pageId in $locales.en.Keys) {
            $row = $locales.en[$pageId]
            $name = [string]$row.name
            if ($kind -eq 'character' -and $name -match '^Travel(?:l)?er(?:\s*\([^)]*\))?$') {
                $charactersByPage[$pageId] = @('Aether', 'Lumine' | Where-Object { $Index.ById.ContainsKey($_) })
                continue
            }
            try {
                $owners = @('')
                if ($kind -eq 'outfit') {
                    $detail = Get-WikiPage $pageCache $pageId $script:WikiLanguages.en
                    $owners = @(Get-OutfitOwners $detail $pageId $charactersByPage $Index)
                    if ($owners.Count -eq 0) { throw [ArgumentException]::new('Could not verify the outfit owner.') }
                }
                $names = $null
                $facets = $null
                foreach ($owner in $owners) {
                    $stem = ConvertTo-ObjectId $name
                    $id = if ($owner) { "$owner-$stem" } else { $stem }
                    $existing = Find-CatalogItem $Index $kind $id $name $owner
                    if ($kind -eq 'character' -and $null -ne $existing) {
                        $charactersByPage[$pageId] = @($existing.id)
                    }
                    if ($null -ne $existing -and $Protected.ContainsKey($existing.id)) { continue }
                    if ($null -eq $names) {
                        $names = [ordered]@{ en = $name }
                        foreach ($language in $script:WikiLanguages.Keys) {
                            if ($language -eq 'en') { continue }
                            $localized = $locales[$language][$pageId].name
                            if (-not $localized) {
                                $localized = (Get-WikiPage $pageCache $pageId $script:WikiLanguages[$language]).name
                            }
                            if ($localized) { $names[$language] = $localized }
                        }
                        $facets = Get-WikiFacets $kind $row.filter_values
                        if ($script:RequiredFacets[$kind] | Where-Object { -not $facets.Contains($_) }) {
                            $detail = Get-WikiPage $pageCache $pageId $script:WikiLanguages.en
                            $facets = Merge-CatalogMap (Get-WikiFacets $kind $detail.filter_values) $facets
                        }
                    }
                    $candidate = [ordered]@{ id = $id; kind = $kind; names = $names; facets = $facets }
                    if ($owner) { $candidate['ownerId'] = $owner }
                    $item = Sync-CatalogItem $Index $candidate $existing $script:WikiDefaults[$pageId] $Report
                    if ($kind -eq 'character') { $charactersByPage[$pageId] = @($item.id) }
                }
            }
            catch [ArgumentException] {
                $Report.Unresolved.Add("$kind $name (Wiki ${pageId}): $($_.Exception.Message)")
            }
        }
    }
}

function Write-ObjectCatalog([string]$Path, [string]$Original, [bool]$Existed, $Data) {
    $folder = [IO.Path]::GetDirectoryName($Path)
    [void][IO.Directory]::CreateDirectory($folder)
    $temporary = Join-Path $folder ('.object-catalog-' + [guid]::NewGuid().ToString('N') + '.tmp')
    try {
        $json = (ConvertTo-Json -InputObject $Data -Depth 100) + [Environment]::NewLine
        [IO.File]::WriteAllText($temporary, $json, [Text.UTF8Encoding]::new($false))
        if ($Existed) {
            if (-not [IO.File]::Exists($Path) -or [IO.File]::ReadAllText($Path) -cne $Original) {
                throw 'The catalog changed during the update. Run the script again.'
            }
            [IO.File]::Replace($temporary, $Path, [NullString]::Value)
        }
        else {
            [IO.File]::Move($temporary, $Path)
        }
    }
    finally {
        if ([IO.File]::Exists($temporary)) { [IO.File]::Delete($temporary) }
    }
}

function Update-ObjectCatalog([string]$CatalogPath, [string]$BasePath) {
    $ErrorActionPreference = 'Stop'
    $protected = @{}
    $base = ConvertFrom-Json -InputObject ([IO.File]::ReadAllText($BasePath))
    $existed = [IO.File]::Exists($CatalogPath)
    $original = if ($existed) { [IO.File]::ReadAllText($CatalogPath) }
    $data = if ($existed) { ConvertTo-CatalogValue (ConvertFrom-Json -InputObject $original) } else { [ordered]@{ objects = @() } }
    if ($data.objects -isnot [array]) { throw 'The catalog must contain an objects array.' }
    $index = @{ Items = [Collections.Generic.List[object]]::new(); ById = @{}; ByKey = @{} }
    $report = @{
        Added = [Collections.Generic.List[string]]::new()
        Updated = [Collections.Generic.List[string]]::new()
        Unresolved = [Collections.Generic.List[string]]::new()
    }
    foreach ($existing in $data.objects) {
        Add-CatalogIndex $index $existing
        $index.Items.Add($existing)
    }
    foreach ($row in $base.objects) {
        $seed = ConvertTo-CatalogValue $row
        $protected[$seed.id] = $true
        if ($index.ById.ContainsKey($seed.id)) { continue }
        Assert-CatalogItem $seed
        Add-CatalogIndex $index $seed
        $index.Items.Add($seed)
        $report.Added.Add($seed.id)
    }
    Add-WikiCatalogItems $index $protected $report
    if ($report.Added.Count -or $report.Updated.Count) {
        $data.objects = $index.Items.ToArray()
        Write-ObjectCatalog $CatalogPath $original $existed $data
    }
    foreach ($id in $report.Added) { Write-Host "Append: $id" }
    foreach ($id in $report.Updated) { Write-Host "Update: $id" }
    foreach ($reason in $report.Unresolved) { Write-Warning "Needs review: $reason" }
    Write-Host "$($report.Added.Count) new entries; $($report.Updated.Count) updated; $($report.Unresolved.Count) need review."
    if ($report.Unresolved.Count) { return 1 }
    return 0
}

if ($MyInvocation.InvocationName -ne '.') {
    $projectRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
    $catalogPath = Join-Path $projectRoot 'Resources/Data/ObjectCatalog.json'
    try {
        if ($PSVersionTable.PSEdition -eq 'Desktop') {
            [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        }
        exit (Update-ObjectCatalog $catalogPath (Join-Path $PSScriptRoot 'ObjectCatalog.json'))
    }
    catch {
        Write-Error "Unable to update the catalog: $($_.Exception.Message)"
        exit 1
    }
}
