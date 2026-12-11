# Private implementation dot-sourced by StationBuilder.psm1. No SDK or HTTP calls.
function Assert-RsCatalogText($Value,[int]$Limit=1024) {
    if($Value -isnot [string] -or [string]::IsNullOrWhiteSpace($Value) -or $Value.Length -gt $Limit){throw 'Expected bounded nonblank catalog text'}
}

function Read-RsComponentCatalog([string]$Json) {
    $catalog=ConvertFrom-RsStrictJson $Json
    Assert-RsBuildFields $catalog @('version','units','components')
    if($catalog.version -isnot [long] -or $catalog.version -ne 1){throw 'Unsupported component catalog version'}
    Assert-RsBuildFields $catalog.units @('translation','angles')
    if($catalog.units.translation -cne 'm' -or $catalog.units.angles -cne 'rad'){throw 'Catalog units must be m and rad'}
    if($catalog.components -isnot [array] -or $catalog.components.Count -lt 1 -or $catalog.components.Count -gt 128){throw 'Expected 1-128 catalog components'}
    $ids=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach($entry in $catalog.components){
        Assert-RsBuildFields $entry @('id','description','category','tags','origin','geometry','anchors','provenance')
        if($entry.id -isnot [string] -or $entry.id -cnotmatch '^[a-z][a-z0-9._-]{0,63}$' -or !$ids.Add($entry.id)){throw 'Invalid/duplicate component ID'}
        Assert-RsCatalogText $entry.description
        Assert-RsCatalogText $entry.origin
        if($entry.category -cnotin @('robot','table','fixture','tool','product','other')){throw 'Unsupported catalog category'}
        if($entry.tags -isnot [array] -or $entry.tags.Count -gt 16){throw 'Expected up to 16 tags'}
        $tags=[Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        foreach($tag in $entry.tags){if($tag -isnot [string] -or $tag -cnotmatch '^[a-z][a-z0-9_-]{0,47}$' -or !$tags.Add($tag)){throw 'Invalid/duplicate component tag'}}
        Assert-RsBuildFields $entry.provenance @('status','reference')
        if($entry.provenance.status -cnotin @('declared','measured')){throw 'Expected declared or measured provenance'}
        Assert-RsCatalogText $entry.provenance.reference
        # Reuse the actual version-1 geometry validator, rather than inventing
        # another shape/CAD/robot contract. Catalog data cannot smuggle runtime fields.
        if($entry.geometry -isnot [Collections.IDictionary] -or $entry.geometry.kind -cnotin @('robot','box','cylinder','sphere','cad')){throw 'Unsupported catalog geometry'}
        $object=[ordered]@{key='component';pose=@{reference='world';translation=@(0,0,0);rotation=@(0,0,0)}}
        if($entry.geometry.kind -cne 'robot'){$object.name='Component'}
        foreach($key in $entry.geometry.Keys){
            if($key -cin @('key','name','pose','expectedWorldBounds')){throw 'Catalog geometry forbids instance fields'}
            $object[$key]=$entry.geometry[$key]
        }
        $probe=@{version=1;name='CatalogValidation';units=$catalog.units;station=@{mode='new'};objects=@($object)}
        Read-RsBuildSpecification ($probe|ConvertTo-Json -Depth 20 -Compress)|Out-Null
        if($entry.anchors -isnot [array] -or $entry.anchors.Count -gt 32){throw 'Expected up to 32 local anchors'}
        $anchors=[Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        foreach($anchor in $entry.anchors){
            Assert-RsBuildFields $anchor @('id','translation','rotation')
            if($anchor.id -isnot [string] -or $anchor.id -cnotmatch '^[a-z][a-z0-9_-]{0,47}$' -or !$anchors.Add($anchor.id)){throw 'Invalid/duplicate anchor ID'}
            Assert-RsBuildVector $anchor.translation;Assert-RsBuildVector $anchor.rotation
        }
    }
    return $catalog
}

function Get-RsComponentCatalog {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$Path,[string]$Id,[string]$Category,[string]$Tag)
    $raw=[IO.File]::ReadAllText((Resolve-Path -LiteralPath $Path))
    $catalog=Read-RsComponentCatalog $raw
    $entries=@($catalog.components|Where-Object {
        (!$Id -or $_.id -ceq $Id) -and (!$Category -or $_.category -ceq $Category) -and (!$Tag -or $Tag -cin $_.tags)
    }|ForEach-Object {
        $dependencies=[ordered]@{robotModels=@();cadSources=@()}
        if($_.geometry.kind -ceq 'robot'){$dependencies.robotModels=@($_.geometry.model)}
        if($_.geometry.kind -ceq 'cad'){$dependencies.cadSources=@(@{sourceFile=$_.geometry.sourceFile;sha256=$_.geometry.sha256})}
        [pscustomobject]@{id=$_.id;description=$_.description;category=$_.category;tags=$_.tags;origin=$_.origin;
            geometry=$_.geometry;anchors=$_.anchors;provenance=$_.provenance;dependencies=$dependencies}
    })
    if($Id -and !$entries.Count){throw "Catalog component not found with the selected filters: $Id"}
    return [pscustomobject]@{catalogSha256=(Get-RsBuildHash $raw);units=$catalog.units;components=$entries}
}

function ConvertTo-RsCatalogWorldPose($Transform) {
    $y=[Math]::Asin([Math]::Clamp(-$Transform.r[6],-1.0,1.0))
    if([Math]::Abs([Math]::Cos($y)) -gt 0.0000000001){
        $x=[Math]::Atan2($Transform.r[7],$Transform.r[8]);$z=[Math]::Atan2($Transform.r[3],$Transform.r[0])
    } else {$x=0.0;$z=[Math]::Atan2(-$Transform.r[1],$Transform.r[4])}
    return [ordered]@{reference='world';translation=@($Transform.t);rotation=@($x,$y,$z)}
}

function ConvertTo-RsCatalogCanonicalValue($Value) {
    # Stable nested key order also on PowerShell releases whose -AsHashtable
    # returns unordered Hashtables. Original source/catalog JSON remains untouched.
    if($Value -is [Collections.IDictionary]){
        $ordered=[ordered]@{};$keys=[string[]]@($Value.Keys);[Array]::Sort($keys,[StringComparer]::Ordinal)
        foreach($key in $keys){$ordered[$key]=ConvertTo-RsCatalogCanonicalValue $Value[$key]}
        return $ordered
    }
    if($Value -is [array]){
        $items=[Collections.Generic.List[object]]::new()
        foreach($item in $Value){$items.Add((ConvertTo-RsCatalogCanonicalValue $item))}
        return ,$items.ToArray()
    }
    return $Value
}

function ConvertTo-RsCatalogSpecification([string]$SourceJson,[string]$CatalogJson) {
    $source=ConvertFrom-RsStrictJson $SourceJson
    Assert-RsBuildFields $source @('version','name','units','station','objects') @('attachments')
    if($source.version -isnot [long] -or $source.version -ne 2){throw 'Expected specification version 2 for components'}
    if($source.objects -isnot [array] -or $source.objects.Count -lt 1 -or $source.objects.Count -gt 64){throw 'Expected 1-64 instances'}
    $catalog=Read-RsComponentCatalog $CatalogJson
    $entries=[Collections.Generic.Dictionary[string,object]]::new([StringComparer]::Ordinal)
    foreach($entry in $catalog.components){$entries.Add($entry.id,$entry)}
    $instances=[Collections.Generic.Dictionary[string,object]]::new([StringComparer]::Ordinal)
    $worlds=[Collections.Generic.Dictionary[string,object]]::new([StringComparer]::Ordinal)
    $frames=[Collections.Generic.Dictionary[string,object]]::new([StringComparer]::Ordinal)
    $objects=[Collections.Generic.List[object]]::new()
    foreach($instance in $source.objects){
        if($instance -isnot [Collections.IDictionary]){throw 'Expected an instance object'}
        $entry=$null
        if($instance.kind -ceq 'component'){
            Assert-RsBuildFields $instance @('key','kind','componentId','pose') @('name','expectedWorldBounds')
            if($instance.componentId -isnot [string] -or !$entries.ContainsKey($instance.componentId)){throw "Unknown catalog component: $($instance.componentId)"}
            $entry=$entries[$instance.componentId]
            $object=[ordered]@{key=$instance.key;pose=$instance.pose}
            if($entry.geometry.kind -cne 'robot'){
                if(!$instance.Contains('name')){throw 'Component Part instance requires a name'}
                $object.name=$instance.name
            } elseif($instance.Contains('name')){throw 'Robot component does not accept a name'}
            $keys=[string[]]@($entry.geometry.Keys);[Array]::Sort($keys,[StringComparer]::Ordinal)
            foreach($key in $keys){$object[$key]=$entry.geometry[$key]}
            if($instance.Contains('expectedWorldBounds')){$object.expectedWorldBounds=$instance.expectedWorldBounds}
        } else {
            # Inline v1 objects are permitted, with the same strict final validation.
            $object=[ordered]@{}
            $keys=[string[]]@($instance.Keys);[Array]::Sort($keys,[StringComparer]::Ordinal)
            foreach($key in $keys){$object[$key]=$instance[$key]}
        }
        $pose=$object.pose
        if($pose.reference -ceq 'anchor'){
            Assert-RsBuildFields $pose @('reference','object','anchor','translation','rotation')
            Assert-RsBuildVector $pose.translation;Assert-RsBuildVector $pose.rotation
            if($pose.object -isnot [string] -or !$instances.ContainsKey($pose.object)){throw 'Anchor must reference an earlier component instance'}
            $anchor=@($instances[$pose.object].anchors|Where-Object id -CEQ $pose.anchor)
            if($pose.anchor -isnot [string] -or $anchor.Count -ne 1){throw 'Unknown component anchor'}
            $anchorWorld=Join-RsBuildTransform $worlds[$pose.object] (Get-RsBuildTransform $anchor[0])
            $world=Join-RsBuildTransform $anchorWorld (Get-RsBuildTransform $pose)
            $object.pose=ConvertTo-RsCatalogWorldPose $world
        } else {
            Assert-RsBuildPose $pose $frames
            $world=Get-RsBuildTransform $pose
            if($pose.reference -ceq 'frame'){$world=Join-RsBuildTransform $worlds[$pose.frame] $world}
        }
        # Validate each completed prefix, so no unknown fields, duplicate names/keys,
        # illegal frame references or object limits can disappear during expansion.
        $objects.Add($object)
        $expanded=[ordered]@{version=1;name=$source.name;units=$source.units;station=$source.station;objects=$objects.ToArray()}
        $json=(ConvertTo-RsCatalogCanonicalValue $expanded)|ConvertTo-Json -Depth 30 -Compress
        Read-RsBuildSpecification $json|Out-Null
        $worlds.Add($object.key,$world)
        if($object.kind -ceq 'frame'){$frames.Add($object.key,$object)}
        if($null -ne $entry){$instances.Add($object.key,$entry)}
    }
    if($source.Contains('attachments')){
        # Validate links only after every component is expanded. Do not insert
        # a field in old catalogs/plans: their retained canonical JSON is exact.
        $expanded.attachments=$source.attachments
        $json=(ConvertTo-RsCatalogCanonicalValue $expanded)|ConvertTo-Json -Depth 30 -Compress
        Read-RsBuildSpecification $json|Out-Null
    }
    return $json
}
