#requires -Version 7.0
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$module=Import-Module (Join-Path $PSScriptRoot '..\scripts\StationBuilder.psm1') -Force -PassThru
$root=Join-Path ([IO.Path]::GetTempPath()) ('rs-catalog-'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($root)
function Assert($Condition,[string]$Message){if(!$Condition){throw $Message}}
function Reject([scriptblock]$Action,[string]$Message){$rejected=$false;try{& $Action|Out-Null}catch{$rejected=$true};Assert $rejected $Message}
try {
    $catalogPath=Join-Path $root 'catalog.json';$specPath=Join-Path $root 'station.json'
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot '..\docs\examples\components.json') -Destination $catalogPath
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot '..\docs\examples\catalog-station.json') -Destination $specPath
    $catalog=Get-RsComponentCatalog -Path $catalogPath
    Assert ($catalog.components.Count -eq 4 -and $catalog.units.translation -eq 'm') 'Catalog inspection failed'
    Assert ((Get-RsComponentCatalog -Path $catalogPath -Category table -Tag placeholder).components.Count -eq 1) 'Category/tag filtering failed'
    Assert ((Get-RsComponentCatalog -Path $catalogPath -Id abb-irb120-3-58).components[0].dependencies.robotModels.Count -eq 1) 'Robot dependency missing'
    Reject {Get-RsComponentCatalog -Path $catalogPath -Id missing} 'Unknown catalog ID silently accepted'
    & $module {function script:Get-RsBuildResource {throw 'Preparing a catalog build must not call HTTP'}}
    $run=Join-Path $root 'prepared'
    New-RsStationBuild -SpecificationPath $specPath -RunDirectory $run -CatalogPath $catalogPath|Out-Null
    Reject {New-RsStationBuild -SpecificationPath $specPath -RunDirectory (Join-Path $root 'missing-catalog')} 'Version 2 prepared without explicit catalog'
    $manifest=Get-Content -Raw -LiteralPath (Join-Path $run 'build.json')|ConvertFrom-Json
    Assert ($manifest.version -eq 2 -and $manifest.catalogSha256 -eq $catalog.catalogSha256) 'Missing catalog snapshot/hash'
    $expanded=$manifest.specification|ConvertFrom-Json
    Assert ($expanded.version -eq 1 -and $expanded.objects[2].pose.reference -eq 'world') 'Components did not compile to existing operations'
    & $module {param($Pose) Assert-RsBuildClose $Pose.translation @(.7,-.025,.75);Assert-RsBuildClose $Pose.rotation @(0,0,0)} $expanded.objects[2].pose
    # External edits/removal must not affect a prepared build or force catalog access.
    Remove-Item -LiteralPath $catalogPath
    Remove-Item -LiteralPath $specPath
    & $module {param($Run) $null=Read-RsBuild $Run} $run
    $cleanManifest=Get-Content -Raw -LiteralPath (Join-Path $run 'build.json')
    $manifest.componentCatalog+=' '
    $manifest|ConvertTo-Json -Depth 40|Set-Content -LiteralPath (Join-Path $run 'build.json')
    Reject {& $module {param($Run)Read-RsBuild $Run} $run} 'Changed retained catalog accepted'
    $manifest=$cleanManifest|ConvertFrom-Json
    $changed=$manifest.specification|ConvertFrom-Json -AsHashtable
    $changed.objects[1].size[0]=.9
    $manifest.specification=$changed|ConvertTo-Json -Depth 30 -Compress
    $manifest.specificationSha256=& $module {param($Json)Get-RsBuildHash $Json} $manifest.specification
    $manifest|ConvertTo-Json -Depth 40|Set-Content -LiteralPath (Join-Path $run 'build.json')
    Reject {& $module {param($Run)Read-RsBuild $Run} $run} 'Expanded geometry override bypassed the pinned catalog'

    $raw=Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '..\docs\examples\components.json')
    $source=Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '..\docs\examples\catalog-station.json')
    & $module {param($Raw,$Source)
        $legacy=ConvertTo-RsCatalogSpecification $Source $Raw
        if((ConvertFrom-RsStrictJson $legacy).Contains('attachments')){throw 'Legacy catalog expansion gained an attachment field'}
        $spec=ConvertFrom-RsStrictJson $Source
        $spec.attachments=@(@{key='tableProduct';parent='table';child='product';mode='keepWorld'})
        $json=ConvertTo-RsCatalogSpecification ($spec|ConvertTo-Json -Depth 30) $Raw
        $expanded=Read-RsBuildSpecification $json
        if($expanded.attachments.Count -ne 1 -or $expanded.attachments[0].child -cne 'product' -or
            @((Get-RsBuildSteps $expanded)|Where-Object route -CEQ '/api/attachments').Count -ne 1){throw 'Catalog lost attachment specification/step'}
        $null=$spec.Remove('attachments')
        if((ConvertTo-RsCatalogSpecification ($spec|ConvertTo-Json -Depth 30) $Raw) -cne $legacy){throw 'Legacy canonical expansion changed'}
    } $raw $source
    & $module {param($Raw,$Source)
        $catalog=ConvertFrom-RsStrictJson $Raw;$spec=ConvertFrom-RsStrictJson $Source
        # Rz(90) of table, plus Rx(90) at the anchor, then Ry(90) of the product.
        # Independent expected matrix/translation, including the gimbal branch.
        $spec.objects=@($spec.objects|Where-Object key -CNE 'robot')
        $spec.objects[0].pose=@{reference='world';translation=@(1,2,3);rotation=@(0,0,([Math]::PI/2))}
        $spec.objects[1].pose.translation=@(.1,.2,.3)
        $spec.objects[1].pose.rotation=@(0,([Math]::PI/2),0)
        $table=@($catalog.components|Where-Object id -CEQ 'worktable-solid')[0]
        $table.anchors[0].translation=@(.4,.3,.75);$table.anchors[0].rotation=@(([Math]::PI/2),0,0)
        $json=ConvertTo-RsCatalogSpecification ($spec|ConvertTo-Json -Depth 30) ($catalog|ConvertTo-Json -Depth 30)
        $out=ConvertFrom-RsStrictJson $json
        $transform=Get-RsBuildTransform $out.objects[1].pose
        Assert-RsBuildClose $transform.t @(1,2.5,3.95)
        Assert-RsBuildClose $transform.r @(-1,0,0,0,0,1,0,1,0)
        foreach($y in @(([Math]::PI/2),(-[Math]::PI/2))){
            $original=Get-RsBuildTransform @{translation=@(0,0,0);rotation=@(.4,$y,.7)}
            $roundtrip=Get-RsBuildTransform (ConvertTo-RsCatalogWorldPose $original)
            Assert-RsBuildClose $roundtrip.r $original.r
        }
        $catalog=ConvertFrom-RsStrictJson $Raw;$spec=ConvertFrom-RsStrictJson $Source
        $spec.objects=@($spec.objects|Where-Object key -CNE 'robot')
        $spec.objects[0].pose=@{reference='frame';frame='base';translation=@(.2,0,0);rotation=@(0,0,0)}
        $spec.objects=@(@{key='base';kind='frame';name='Reference';pose=@{reference='world';translation=@(1,0,0);rotation=@(0,0,([Math]::PI/2))}})+$spec.objects
        $out=ConvertFrom-RsStrictJson (ConvertTo-RsCatalogSpecification ($spec|ConvertTo-Json -Depth 30) $Raw)
        Assert-RsBuildClose $out.objects[2].pose.translation @(.725,.55,.75)
        Assert-RsBuildClose (Get-RsBuildTransform $out.objects[2].pose).r @(0,-1,0,1,0,0,0,0,1)
    } $raw $source
    foreach($case in @('duplicate-id','duplicate-field','units','bad-dimension','instance-field','duplicate-anchor','bad-anchor','unknown-field')){
        $invalid=$raw|ConvertFrom-Json -AsHashtable
        switch($case){
            duplicate-id {$invalid.components[1].id=$invalid.components[0].id}
            duplicate-field { }
            units {$invalid.units.translation='mm'}
            bad-dimension {$invalid.components[1].geometry.size[0]=-1}
            instance-field {$invalid.components[1].geometry.name='HiddenName'}
            duplicate-anchor {$invalid.components[1].anchors[1].id=$invalid.components[1].anchors[0].id}
            bad-anchor {$invalid.components[1].anchors[0].translation=@(1,2)}
            unknown-field {$invalid.components[1].provenance.executable='not-allowed'}
        }
        $json=$invalid|ConvertTo-Json -Depth 30
        if($case -eq 'duplicate-field'){$json=$json.Replace('"version": 1','"version": 1, "Version": 1')}
        Reject {& $module {param($Json)Read-RsComponentCatalog $Json} $json} "Invalid catalog accepted: $case"
    }
    foreach($case in @('unknown-component','unknown-anchor','forward-reference','wrong-case','override','extra-reference-field')){
        $invalid=$source|ConvertFrom-Json -AsHashtable
        switch($case){
            unknown-component {$invalid.objects[1].componentId='unknown'}
            unknown-anchor {$invalid.objects[2].pose.anchor='missing'}
            forward-reference {$invalid.objects[2].pose.object='product'}
            wrong-case {$invalid.objects[2].pose.object='Table'}
            override {$invalid.objects[1].size=@(1,1,1)}
            extra-reference-field {$invalid.objects[2].pose.frame='hidden'}
        }
        $json=$invalid|ConvertTo-Json -Depth 30
        Reject {& $module {param($Json,$Catalog)ConvertTo-RsCatalogSpecification $Json $Catalog} $json $raw} "Invalid instance accepted: $case"
    }
    # CAD dependencies and expected bounds reuse the existing source-file contract.
    & $module {param($Raw)
        $catalog=ConvertFrom-RsStrictJson $Raw
        $entry=$catalog.components[2];$entry.geometry=@{kind='cad';sourceFile='trusted.sat';sha256=('A'*64);scaleFactor=2;expectedLocalBounds=@{min=@(0,0,0);max=@(.2,.1,.04)}}
        Read-RsComponentCatalog ($catalog|ConvertTo-Json -Depth 30)|Out-Null
    } $raw
    'Passed component catalog: filtering/dependencies, strict metadata/geometry/anchors, snapshot pinning without external files, world compilation, nonplanar/gimbal transforms and invalid reference/override rejection. No HTTP or ABB runtime.'
} finally {
    Remove-Module $module
    $temp=[IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')+'\'
    if([IO.Path]::GetFullPath($root).StartsWith($temp,[StringComparison]::OrdinalIgnoreCase) -and [IO.Path]::GetFileName($root).StartsWith('rs-catalog-')){Remove-Item -LiteralPath $root -Recurse -Force}
}
