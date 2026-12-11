#requires -Version 7.0
Set-StrictMode -Version Latest
Import-Module (Join-Path $PSScriptRoot 'RobotStudioApi.psm1')

function Get-RsBuildHash([string]$Text) {
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($Text)))
}

function Write-RsBuildJson([string]$Path,$Value) {
    $stream=[IO.FileStream]::new($Path,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::Read)
    try {$bytes=[Text.UTF8Encoding]::new($false).GetBytes(($Value|ConvertTo-Json -Depth 60)); $stream.Write($bytes,0,$bytes.Length); $stream.Flush($true)}
    finally {$stream.Dispose()}
}

function Assert-RsBuildFields($Object,[string[]]$Required,[string[]]$Optional=@()) {
    if($Object -isnot [Collections.IDictionary]){throw 'Expected an object in station specification'}
    foreach($key in $Object.Keys){if($key -cnotin ($Required+$Optional)){throw "Unknown specification field: $key"}}
    foreach($key in $Required){if(!$Object.Contains($key) -or $null -eq $Object[$key]){throw "Missing specification field: $key"}}
}

function Assert-RsBuildVector($Vector,[double]$Limit=10000,[switch]$Positive) {
    if($Vector -isnot [array] -or $Vector.Count -ne 3){throw 'Expected a vector of three numbers'}
    foreach($n in $Vector){
        if($n -isnot [ValueType] -or $n -is [bool] -or ![double]::IsFinite([double]$n) -or
            [Math]::Abs([double]$n) -gt $Limit -or ($Positive -and $n -le 0)){throw 'Invalid numeric vector'}
    }
}

function Assert-RsBuildNumber($Value,[double]$Min,[double]$Max) {
    if($Value -isnot [ValueType] -or $Value -is [bool] -or ![double]::IsFinite([double]$Value) -or $Value -lt $Min -or $Value -gt $Max){throw 'Invalid number'}
}

function Assert-RsBuildBounds($Bounds) {
    Assert-RsBuildFields $Bounds @('min','max')
    Assert-RsBuildVector $Bounds.min; Assert-RsBuildVector $Bounds.max
    for($i=0;$i -lt 3;$i++){if($Bounds.max[$i] -lt $Bounds.min[$i]){throw 'Invalid bounds ordering'}}
}

function Assert-RsBuildPose($Pose,$Frames) {
    Assert-RsBuildFields $Pose @('reference','translation','rotation') @('frame')
    Assert-RsBuildVector $Pose.translation; Assert-RsBuildVector $Pose.rotation
    if($Pose.reference -ceq 'world'){if($Pose.Contains('frame')){throw 'World pose forbids frame'}}
    elseif($Pose.reference -ceq 'frame'){
        if(!$Pose.Contains('frame') -or $Pose.frame -isnot [string] -or !$Frames.ContainsKey($Pose.frame)){throw 'Frame must reference an earlier modelling-frame key'}
    } else {throw 'Expected world or frame pose reference'}
}

function ConvertFrom-RsStrictJson([string]$Json) {
    if([Text.Encoding]::UTF8.GetByteCount($Json) -gt 262144){throw 'JSON exceeds 256 KiB'}
    # ConvertFrom-Json alone silently accepts duplicate properties. Reject them recursively first.
    $document=[Text.Json.JsonDocument]::Parse($Json)
    try {
        function Assert-UniqueJson($Element) {
            if($Element.ValueKind -eq [Text.Json.JsonValueKind]::Object){
                $names=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
                foreach($p in $Element.EnumerateObject()){
                    if(!$names.Add($p.Name)){throw 'Duplicate/case-ambiguous specification property'}
                    Assert-UniqueJson $p.Value
                }
            } elseif($Element.ValueKind -eq [Text.Json.JsonValueKind]::Array){foreach($v in $Element.EnumerateArray()){Assert-UniqueJson $v}}
        }
        Assert-UniqueJson $document.RootElement
    } finally {$document.Dispose()}
    return (ConvertFrom-Json -InputObject $Json -AsHashtable -Depth 60)
}

function Read-RsBuildSpecification([string]$Json) {
    $spec=ConvertFrom-RsStrictJson $Json
    Assert-RsBuildFields $spec @('version','name','units','station','objects') @('attachments')
    if($spec.version -isnot [long] -or $spec.version -ne 1){throw 'Unsupported specification version'}
    if($spec.name -isnot [string] -or $spec.name -cnotmatch '^[A-Za-z0-9_]{1,48}$'){throw 'Name must be 1-48 ASCII letters/digits/underscores'}
    if($spec.name.StartsWith('ST_Palletizing_80',[StringComparison]::OrdinalIgnoreCase)){throw 'Protected station name'}
    Assert-RsBuildFields $spec.units @('translation','angles')
    if($spec.units.translation -cne 'm' -or $spec.units.angles -cne 'rad'){throw 'Specification units must be m and rad'}
    if($spec.station.mode -ceq 'new'){Assert-RsBuildFields $spec.station @('mode')}
    elseif($spec.station.mode -ceq 'existing-empty'){
        Assert-RsBuildFields $spec.station @('mode','stationId','expectedStationFile')
        $id=[guid]::Empty
        if($spec.station.stationId -isnot [string] -or ![guid]::TryParse($spec.station.stationId,[ref]$id) -or
            $spec.station.expectedStationFile -isnot [string] -or ![IO.Path]::IsPathFullyQualified($spec.station.expectedStationFile)){throw 'Expected exact station GUID and absolute saved file'}
    } else {throw 'Station mode must be new or existing-empty'}
    if($spec.objects -isnot [array] -or $spec.objects.Count -lt 1 -or $spec.objects.Count -gt 64){throw 'Expected 1-64 objects'}
    $keys=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $names=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $frames=[Collections.Generic.Dictionary[string,object]]::new([StringComparer]::Ordinal)
    $robots=0
    foreach($obj in $spec.objects){
        if($obj.kind -ceq 'frame'){$required=@('key','kind','name','pose'); $optional=@()}
        elseif($obj.kind -ceq 'robot'){$required=@('key','kind','model','pose'); $optional=@(); $robots++; if($robots -gt 1){throw 'Version 1 supports one robot'}}
        elseif($obj.kind -ceq 'cad'){$required=@('key','kind','name','sourceFile','sha256','scaleFactor','expectedLocalBounds','pose'); $optional=@('expectedWorldBounds')}
        elseif($obj.kind -cin @('box','cylinder','sphere')){
            $required=@('key','kind','name','pose')+$(switch -CaseSensitive ($obj.kind){box {'size'} cylinder {'radius';'height'} sphere {'radius'}})
            $optional=@('expectedWorldBounds')
        } else {throw 'Unsupported object kind'}
        Assert-RsBuildFields $obj $required $optional
        if($obj.key -isnot [string] -or $obj.key -cnotmatch '^[A-Za-z][A-Za-z0-9_]{0,47}$' -or $obj.key -ieq 'station' -or !$keys.Add($obj.key)){throw 'Invalid/duplicate/reserved object key'}
        if($obj.Contains('name') -and ($obj.name -isnot [string] -or [string]::IsNullOrWhiteSpace($obj.name) -or $obj.name.Length -gt 128 -or !$names.Add($obj.name))){throw 'Invalid/duplicate object name'}
        Assert-RsBuildPose $obj.pose $frames
        if($obj.kind -ceq 'frame'){$frames.Add($obj.key,$obj)}
        if($obj.kind -ceq 'robot'){
            if($obj.model -isnot [string] -or [string]::IsNullOrWhiteSpace($obj.model) -or $obj.model.Length -gt 1024){throw 'Expected exact robot catalog model'}
            if($obj.pose.reference -cne 'world'){throw 'Robot pose must use world in version 1'}
        }
        if($obj.kind -ceq 'box'){Assert-RsBuildVector $obj.size 100 -Positive}
        if($obj.kind -cin @('cylinder','sphere')){Assert-RsBuildNumber $obj.radius ([double]::Epsilon) 100}
        if($obj.kind -ceq 'cylinder'){Assert-RsBuildNumber $obj.height ([double]::Epsilon) 100}
        if($obj.kind -ceq 'cad'){
            if($obj.sourceFile -isnot [string] -or $obj.sourceFile -cnotmatch '^[A-Za-z0-9_-]{1,80}\.[sS][aA][tT]$' -or
                [IO.Path]::GetFileNameWithoutExtension($obj.sourceFile) -imatch '^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])$'){throw 'Expected a supported SAT filename'}
            if($obj.sha256 -isnot [string] -or $obj.sha256 -notmatch '^[0-9A-Fa-f]{64}$'){throw 'Expected CAD SHA-256'}
            Assert-RsBuildNumber $obj.scaleFactor 0.000001 1000000
            Assert-RsBuildBounds $obj.expectedLocalBounds
        }
        if($obj.Contains('expectedWorldBounds')){Assert-RsBuildBounds $obj.expectedWorldBounds}
    }
    if($spec.Contains('attachments')){Assert-RsBuildAttachmentsSpecification $spec}
    return $spec
}

function Assert-RsBuildAttachmentsSpecification($Spec) {
    if($Spec.attachments -isnot [array] -or $Spec.attachments.Count -gt 63){throw 'Expected up to 63 static attachments'}
    $objects=[Collections.Generic.Dictionary[string,object]]::new([StringComparer]::Ordinal)
    foreach($obj in $Spec.objects){$objects.Add($obj.key,$obj)}
    $keys=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $parents=[Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    foreach($link in $Spec.attachments){
        Assert-RsBuildFields $link @('key','parent','child','mode')
        if($link.key -isnot [string] -or $link.key -cnotmatch '^[A-Za-z][A-Za-z0-9_]{0,47}$' -or !$keys.Add($link.key)){throw 'Invalid/duplicate attachment key'}
        if($link.mode -cne 'keepWorld'){throw 'Builder attachments require mode keepWorld; specify final poses on the objects'}
        foreach($key in @($link.parent,$link.child)){
            if($key -isnot [string] -or !$objects.ContainsKey($key) -or $objects[$key].kind -cnotin @('box','cylinder','sphere','cad')){throw 'Attachment endpoints must name exact Part keys'}
        }
        if($link.parent -ceq $link.child -or !$parents.TryAdd($link.child,$link.parent)){throw 'Attachment child must have one distinct parent'}
    }
    foreach($child in $parents.Keys){
        $seen=[Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        $current=$child
        while($parents.ContainsKey($current)){
            if(!$seen.Add($current)){throw 'Attachment cycles are unsupported'}
            $current=$parents[$current]
        }
    }
}

function Get-RsBuildSteps($Spec) {
    $steps=[Collections.Generic.List[object]]::new()
    if($Spec.station.mode -ceq 'new'){$steps.Add(@{key='station.create';route='/api/station/create-test'})}
    $steps.Add(@{key='station.save-as';route='/api/station/save-as'})
    foreach($obj in $Spec.objects){
        $route=switch -CaseSensitive ($obj.kind){frame {'/api/frames'} robot {'/api/robots'} cad {'/api/parts/import-cad'} default {'/api/parts/primitive'}}
        $steps.Add(@{key=($obj.key+'.create');route=$route})
        if($obj.kind -cne 'frame' -and $obj.pose.reference -ceq 'frame'){$steps.Add(@{key=($obj.key+'.place');route='/api/objects/place'})}
    }
    if($Spec.Contains('attachments')){
        foreach($link in $Spec.attachments){$steps.Add(@{key=('attachment.'+$link.key+'.create');route='/api/attachments'})}
    }
    $steps.Add(@{key='station.save';route='/api/station/save'})
    return $steps.ToArray()
}

function Assert-RsBuildPlainPath([string]$Path) {
    $item=[IO.DirectoryInfo]::new([IO.Path]::GetFullPath($Path))
    while($null -ne $item){
        if($item.Exists -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Build paths must not traverse links/junctions'}
        $item=$item.Parent
    }
}

function New-RsStationBuild {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$SpecificationPath,[Parameter(Mandatory)][string]$RunDirectory,[string]$CatalogPath)
    $json=[IO.File]::ReadAllText((Resolve-Path -LiteralPath $SpecificationPath))
    $source=ConvertFrom-RsStrictJson $json
    $catalogJson=$null;$sourceJson=$null
    if($source.version -eq 2){
        if(!$CatalogPath){throw 'Specification version 2 requires CatalogPath when preparing the build'}
        $catalogJson=[IO.File]::ReadAllText((Resolve-Path -LiteralPath $CatalogPath))
        $sourceJson=$json
        $json=ConvertTo-RsCatalogSpecification $sourceJson $catalogJson
    } elseif($CatalogPath){throw 'CatalogPath requires specification version 2'}
    $spec=Read-RsBuildSpecification $json
    $directory=[IO.Path]::GetFullPath($RunDirectory)
    $repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))+[IO.Path]::DirectorySeparatorChar
    if(($directory+[IO.Path]::DirectorySeparatorChar).StartsWith($repo,[StringComparison]::OrdinalIgnoreCase)){throw 'Keep build evidence outside the API source tree'}
    Assert-RsBuildPlainPath $directory
    if(Test-Path -LiteralPath $directory){throw 'RunDirectory must be new; resume by omitting SpecificationPath'}
    [void][IO.Directory]::CreateDirectory($directory)
    $steps=@(Get-RsBuildSteps $spec | ForEach-Object {[ordered]@{key=$_.key;route=$_.route;requestId=[guid]::NewGuid().ToString('N')}})
    $manifest=[ordered]@{
        version=1; specification=$json; specificationSha256=(Get-RsBuildHash $json); steps=$steps; createdUtc=[DateTimeOffset]::UtcNow
    }
    if($null -ne $sourceJson){
        $manifest.version=2;$manifest.sourceSpecification=$sourceJson;$manifest.sourceSha256=Get-RsBuildHash $sourceJson
        $manifest.componentCatalog=$catalogJson;$manifest.catalogSha256=Get-RsBuildHash $catalogJson
    }
    Write-RsBuildJson (Join-Path $directory 'build.json') $manifest
    return [pscustomobject]@{RunDirectory=$directory;StepCount=$steps.Count;Name=$spec.name}
}

function Read-RsBuild([string]$Directory) {
    Assert-RsBuildPlainPath $Directory
    $manifestPath=Join-Path $Directory 'build.json'
    $raw=[IO.File]::ReadAllText($manifestPath)
    $manifest=ConvertFrom-Json -InputObject $raw -AsHashtable -Depth 60
    if($manifest.version -notin @(1,2) -or (Get-RsBuildHash $manifest.specification) -cne $manifest.specificationSha256){throw 'Build specification changed'}
    if($manifest.version -eq 2){
        if((Get-RsBuildHash $manifest.sourceSpecification) -cne $manifest.sourceSha256 -or
            (Get-RsBuildHash $manifest.componentCatalog) -cne $manifest.catalogSha256 -or
            (ConvertTo-RsCatalogSpecification $manifest.sourceSpecification $manifest.componentCatalog) -cne $manifest.specification){throw 'Retained component catalog/source/expanded specification disagree'}
    }
    $spec=Read-RsBuildSpecification $manifest.specification
    $expected=@(Get-RsBuildSteps $spec)
    if($manifest.steps.Count -ne $expected.Count){throw 'Build steps changed'}
    $ids=[Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    for($i=0;$i -lt $expected.Count;$i++){
        $step=$manifest.steps[$i]
        if($step.key -cne $expected[$i].key -or $step.route -cne $expected[$i].route -or $step.requestId -cnotmatch '^[0-9a-f]{32}$' -or !$ids.Add($step.requestId)){throw 'Invalid retained build step'}
    }
    return @{manifest=$manifest;spec=$spec;hash=(Get-RsBuildHash $raw)}
}

function Get-RsBuildResource([string]$Route,[string]$TokenPath) {Get-RsApiResource -Route $Route -TokenPath $TokenPath}

function Get-RsBuildLibraryPaths([string[]]$Models,[string]$TestStationDirectory) {
    # Match the existing per-user RobotCatalog layout, independently of a redirected
    # client LOCALAPPDATA. The host reports its own fixed test directory.
    $localRoot=Split-Path -Parent (Split-Path -Parent $TestStationDirectory)
    foreach($model in $Models){
        $parts=$model.Split('/')
        if($parts.Count -ne 2 -or !$parts[0].StartsWith('ABB.RobotStudio.Models.IRB',[StringComparison]::OrdinalIgnoreCase) -or
            !$parts[1].StartsWith('IRB',[StringComparison]::OrdinalIgnoreCase) -or !$parts[1].EndsWith('.rslib',[StringComparison]::OrdinalIgnoreCase) -or
            $parts[0].IndexOfAny([IO.Path]::GetInvalidFileNameChars()) -ge 0 -or $parts[1].IndexOfAny([IO.Path]::GetInvalidFileNameChars()) -ge 0){throw 'Unsupported retained robot catalog identifier'}
        [IO.Path]::GetFullPath((Join-Path $localRoot ('ABB\DistributionPackages2\'+$parts[0]+'\RobotStudio\LibraryComponents\'+$parts[1])))
    }
}

function Assert-RsBuildHost($Context,[string]$TokenPath,[switch]$Empty,[switch]$ReadOnly) {
    $status=Get-RsBuildResource '/api/status' $TokenPath
    $projects=Get-RsBuildResource '/api/projects' $TokenPath
    if($status.mutationProtocolVersion -ne 2 -or (!$ReadOnly -and !$status.journalAvailable) -or
        $projects.simulationState -notin @('Init','Ready','Stopped') -or $projects.simulationTimeMilliseconds -ne 0){throw 'Need protocol 2, writable journal and inactive simulator at time zero'}
    if(!$Context.stationId){
        if($null -ne $status.stationId -or @($projects.projects).Count -ne 0){throw 'New build requires no open projects; existing work is never closed automatically'}
        return $status
    }
    $matches=@($projects.projects|Where-Object {$_.stationId -eq $Context.stationId -and $_.projectFile -ieq $Context.stationFile -and $_.isActive})
    if($matches.Count -ne 1 -or $matches[0].projectType -cne 'Station' -or $matches[0].projectId -ne $Context.stationId -or
        $projects.activeProjectId -ne $Context.stationId -or $matches[0].readOnly -or $matches[0].controllerCount -ne 0 -or $matches[0].transientObjectCount -ne 0 -or
        $status.stationId -ne $Context.stationId -or $status.stationFile -ine $Context.stationFile){throw 'Expected only the same writable controller-free station/file with no transient objects'}
    $models=if($Context.Contains('libraryModels')){@($Context.libraryModels)}else{@()}
    $allowed=@(Get-RsBuildLibraryPaths $models $projects.testStationDirectory)
    $seen=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach($project in $projects.projects){
        if([object]::ReferenceEquals($project,$matches[0])){continue}
        # A library can report dirty even when loaded read-only by ABB. We never
        # save/close it. Only the exact dependency of a confirmed imported robot
        # is allowed; unrelated libraries and every other project still block.
        if($project.projectType -cne 'GraphicComponentLibrary' -or $project.isActive -or !$project.readOnly -or
            $null -ne $project.stationId -or $project.projectFile -notin $allowed -or !$seen.Add($project.projectFile)){
            throw 'Unexpected open project; only the station and its expected read-only robot library may remain open'
        }
    }
    if($status.station.StartsWith('ST_Palletizing_80',[StringComparison]::OrdinalIgnoreCase) -or [IO.Path]::GetFileName($Context.stationFile).StartsWith('ST_Palletizing_80',[StringComparison]::OrdinalIgnoreCase)){throw 'Protected station'}
    $root=[IO.Path]::GetFullPath($projects.testStationDirectory)+[IO.Path]::DirectorySeparatorChar
    if(![IO.Path]::GetFullPath($Context.stationFile).StartsWith($root,[StringComparison]::OrdinalIgnoreCase)){throw 'Builds must use API TestStations files'}
    $controllers=Get-RsBuildResource '/api/controllers' $TokenPath
    $simulation=Get-RsBuildResource '/api/simulation' $TokenPath
    if($controllers.stationId -ne $Context.stationId -or @($controllers.controllers).Count -ne 0 -or
        $simulation.stationId -ne $Context.stationId -or $simulation.state -notin @('Init','Ready','Stopped') -or $simulation.timeMilliseconds -ne 0){throw 'Station/controller/simulator changed'}
    if($Empty){
        $objects=Get-RsBuildResource '/api/objects' $TokenPath; $frames=Get-RsBuildResource '/api/frames' $TokenPath
        if($status.stationDirty -or @($objects.objects).Count -ne 0 -or @($frames.frames).Count -ne 0){throw 'existing-empty requires a clean station with no graphic objects or modelling frames'}
    }
    return $status
}

function Assert-RsBuildAssets($Spec,[string]$CadDirectory,[string]$TokenPath) {
    if($Spec.Contains('attachments')){Assert-RsBuildAttachmentCapability (Get-RsBuildResource '/api/status' $TokenPath)}
    if(@($Spec.objects|Where-Object {$_.kind -cin @('cylinder','sphere')}).Count){
        $status=Get-RsBuildResource '/api/status' $TokenPath
        $version=if($status -is [Collections.IDictionary]){$status['primitiveInspectionVersion']}
            elseif($status.PSObject.Properties.Name -contains 'primitiveInspectionVersion'){$status.primitiveInspectionVersion}else{$null}
        if($version -ne 2){throw 'Curved primitive verification is unavailable: validated SDK PrimitiveSize inspection (primitiveInspectionVersion=2) is required. Inspect primitiveInspectionState; CAD inspection remains disabled pending native validation. No POST was issued.'}
    }
    $robots=@($Spec.objects|Where-Object kind -CEQ 'robot')
    if($robots.Count){
        $catalog=Get-RsBuildResource '/api/library/robots' $TokenPath
        foreach($robot in $robots){if(@($catalog.models|Where-Object model -CEQ $robot.model).Count -ne 1){throw "Robot model unavailable: $($robot.key)"}}
    }
    foreach($obj in @($Spec.objects|Where-Object kind -CEQ 'cad')){
        Assert-RsBuildPlainPath $CadDirectory
        $path=Join-Path $CadDirectory $obj.sourceFile
        $info=[IO.FileInfo]::new($path)
        if(!$info.Exists -or ($info.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $info.Length -lt 1 -or $info.Length -gt 33554432){throw "CAD missing/unsupported: $($obj.key)"}
        $stream=[IO.FileStream]::new($path,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
        try {$hash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream))} finally {$stream.Dispose()}
        if($hash -ine $obj.sha256){throw "CAD hash mismatch: $($obj.key)"}
    }
}

function Assert-RsBuildAttachmentCapability($Status) {
    $version=if($Status -is [Collections.IDictionary]){$Status['staticAttachmentVersion']}
        elseif($Status.PSObject.Properties.Name -contains 'staticAttachmentVersion'){$Status.staticAttachmentVersion}else{$null}
    if($version -ne 1){throw 'Static attachment builds require staticAttachmentVersion=1 before any POST'}
}

# Double-precision Rz*Ry*Rx, with column vectors. Compare matrices, not Euler spellings.
function Get-RsBuildTransform($Pose) {
    $x=[double]$Pose.rotation[0];$y=[double]$Pose.rotation[1];$z=[double]$Pose.rotation[2]
    $cx=[Math]::Cos($x);$sx=[Math]::Sin($x);$cy=[Math]::Cos($y);$sy=[Math]::Sin($y);$cz=[Math]::Cos($z);$sz=[Math]::Sin($z)
    return @{t=@($Pose.translation);r=@(($cz*$cy),($cz*$sy*$sx-$sz*$cx),($cz*$sy*$cx+$sz*$sx),($sz*$cy),($sz*$sy*$sx+$cz*$cx),($sz*$sy*$cx-$cz*$sx),(-$sy),($cy*$sx),($cy*$cx))}
}

function Join-RsBuildTransform($Parent,$Local) {
    $r=[double[]]::new(9);$t=[double[]]::new(3)
    for($i=0;$i -lt 3;$i++){
        $t[$i]=$Parent.t[$i]
        for($k=0;$k -lt 3;$k++){
            $t[$i]+=$Parent.r[$i*3+$k]*$Local.t[$k]
            for($j=0;$j -lt 3;$j++){$r[$i*3+$j]+=$Parent.r[$i*3+$k]*$Local.r[$k*3+$j]}
        }
    }
    return @{t=$t;r=$r}
}

function Get-RsBuildExpected($Spec) {
    $expected=@{}
    foreach($obj in $Spec.objects){
        $transform=Get-RsBuildTransform $obj.pose
        if($obj.pose.reference -ceq 'frame'){$transform=Join-RsBuildTransform $expected[$obj.pose.frame].transform $transform}
        $bounds=switch -CaseSensitive ($obj.kind){
            box {@{min=@(0,0,0);max=$obj.size}}
            cylinder {@{min=@(-$obj.radius,-$obj.radius,0);max=@($obj.radius,$obj.radius,$obj.height)}}
            sphere {@{min=@(-$obj.radius,-$obj.radius,-$obj.radius);max=@($obj.radius,$obj.radius,$obj.radius)}}
            cad {$obj.expectedLocalBounds}
            default {$null}
        }
        $expected[$obj.key]=@{transform=$transform;bounds=$bounds}
    }
    return $expected
}

function Assert-RsBuildClose($Actual,$Expected,[double]$Tolerance=0.0000001) {
    if($null -eq $Actual -or $Actual.Count -ne $Expected.Count){throw 'Missing/malformed actual numeric values'}
    for($i=0;$i -lt $Expected.Count;$i++){
        if($Actual[$i] -isnot [ValueType] -or $Actual[$i] -is [bool] -or ![double]::IsFinite([double]$Actual[$i]) -or [Math]::Abs($Actual[$i]-$Expected[$i]) -gt $Tolerance){throw 'Actual geometry/pose differs from specification'}
    }
}

function Get-RsBuildVerificationPolicy {
    return @{version=3;absoluteTolerance=0.0000001;primitiveDimensionRelativeTolerance=0.000000001;
        primitiveDimensions='SdkPrimitiveSize';curvedBounds='AnalyticEnvelope';curvedOutwardTolerance=0.0000001;primitiveInspectionVersion=2}
}

function Assert-RsBuildPrimitiveGeometry($Object,$Primitive) {
    if($null -eq $Primitive -or !$Primitive.available){throw "Primitive CAD dimensions unavailable: $($Object.key); inspect the saved body, do not retry creation"}
    if($Primitive.bodyCount -ne 1 -or $Primitive.kind -cne $Object.kind -or $Primitive.dimensionSource -cne 'SdkPrimitiveSize' -or
        $Primitive.units.size -cne 'm' -or $Primitive.units.translation -cne 'm' -or $Primitive.units.angles -cne 'rad' -or $Primitive.pose.reference -cne 'part'){
        throw "Unexpected primitive body/type/units: $($Object.key)"
    }
    $pose=Get-RsBuildTransform $Primitive.pose
    Assert-RsBuildClose $pose.t @(0,0,0);Assert-RsBuildClose $pose.r @(1,0,0,0,1,0,0,0,1)
    # This candidate contract stays gated by capability 2. The add-in still
    # advertises 0: merely changing the consumer must not enable CAD getters.
    # SDK cylinder size is [radiusX,radiusY,height]; sphere is [radius,0,0].
    # Compare both cylinder radii to reject elliptical cylinders. These are
    # SDK-maintained CAD primitive dimensions, not requested Part attributes.
    Assert-RsBuildVector $Primitive.size 1000000000
    $expected=if($Object.kind -ceq 'cylinder'){@([double]$Object.radius,[double]$Object.radius,[double]$Object.height)}else{@([double]$Object.radius,0,0)}
    $policy=Get-RsBuildVerificationPolicy
    for($i=0;$i -lt 3;$i++){
        $a=[double]$Primitive.size[$i];$e=$expected[$i]
        # No absolute floor: a wrong tiny radius must not pass. Unused sphere
        # components must be zero. Volume/area are not dimension measurements.
        if(($e -eq 0 -and $a -ne 0) -or ($e -gt 0 -and ($a -le 0 -or [Math]::Abs($a/$e-1) -gt $policy.primitiveDimensionRelativeTolerance))){
            throw "Primitive CAD dimensions differ from specification: $($Object.key), component $i"
        }
    }
}

function Assert-RsBuildLocalBounds($Object,$Actual,$Expected,$Primitive=$null) {
    $policy=Get-RsBuildVerificationPolicy
    $curved=$Object.kind -cin @('sphere','cylinder')
    if($curved){Assert-RsBuildPrimitiveGeometry $Object $Primitive}
    foreach($side in @('min','max')){Assert-RsBuildVector $Actual.$side 1000000000}
    for($i=0;$i -lt 3;$i++){
        if($Actual.min[$i] -gt $Actual.max[$i]){throw 'Invalid actual local bounds ordering'}
        $radial=$Object.kind -ceq 'sphere' -or ($Object.kind -ceq 'cylinder' -and $i -lt 2)
        # The CAD body establishes dimensions. A radial graphical AABB must be
        # noncollapsed, straddle the axis and stay inside the analytic envelope;
        # its inward approximation is not used as a radius measurement.
        $invalid=$Actual.min[$i] -lt ($Expected.min[$i]-$policy.curvedOutwardTolerance) -or $Actual.max[$i] -gt ($Expected.max[$i]+$policy.curvedOutwardTolerance)
        if($radial){$invalid=$invalid -or $Actual.min[$i] -ge 0 -or $Actual.max[$i] -le 0}
        else {$invalid=$invalid -or $Actual.min[$i] -gt ($Expected.min[$i]+$policy.absoluteTolerance) -or $Actual.max[$i] -lt ($Expected.max[$i]-$policy.absoluteTolerance)}
        if($invalid){
            throw "Actual local bounds differ from specification: $($Object.key), axis $i"
        }
    }
}

function Get-RsBuildWorldBounds($Bounds,$Transform) {
    $min=@([double]::PositiveInfinity,[double]::PositiveInfinity,[double]::PositiveInfinity)
    $max=@([double]::NegativeInfinity,[double]::NegativeInfinity,[double]::NegativeInfinity)
    for($corner=0;$corner -lt 8;$corner++){
        $p=@(0,0,0)
        for($j=0;$j -lt 3;$j++){$p[$j]=if($corner -band (1 -shl $j)){$Bounds.max[$j]}else{$Bounds.min[$j]}}
        for($i=0;$i -lt 3;$i++){
            $v=$Transform.t[$i]
            for($j=0;$j -lt 3;$j++){$v+=$Transform.r[$i*3+$j]*$p[$j]}
            $min[$i]=[Math]::Min($min[$i],$v);$max[$i]=[Math]::Max($max[$i],$v)
        }
    }
    return @{min=$min;max=$max}
}

function Read-RsBuildObjects($Spec,$Context,$Bindings,[string]$TokenPath,[switch]$Complete) {
    $expected=Get-RsBuildExpected $Spec
    $observations=[ordered]@{}
    foreach($obj in $Spec.objects){
        if(!$Bindings.Contains($obj.key)){if($Complete){throw "Missing binding: $($obj.key)"};continue}
        $actual=Get-RsBuildResource ('/api/objects/'+[uri]::EscapeDataString($Bindings[$obj.key])) $TokenPath
        $type=switch -CaseSensitive ($obj.kind){frame {'Frame'} robot {'Mechanism'} default {'Part'}}
        if($actual.stationId -ne $Context.stationId -or $actual.stationFile -ine $Context.stationFile -or $actual.objectId -ne $Bindings[$obj.key] -or $actual.parentId -ne $Context.stationId -or $actual.type -cne $type){throw "Object identity/type/parent differs: $($obj.key)"}
        if($obj.Contains('name') -and $actual.name -cne $obj.name){throw "Object name differs: $($obj.key)"}
        if($actual.units.translation -cne 'm' -or $actual.units.angles -cne 'rad' -or $actual.units.bounds -cne 'm' -or $actual.pose.world.reference -cne 'world'){throw 'Unexpected object units/reference'}
        $transform=Get-RsBuildTransform $actual.pose.world
        Assert-RsBuildClose $transform.t $expected[$obj.key].transform.t
        Assert-RsBuildClose $transform.r $expected[$obj.key].transform.r
        if($type -ceq 'Part'){
            if(!$actual.hasGeometry -or !$actual.bounds.local.available -or !$actual.bounds.world.available){throw "Geometry/bounds unavailable: $($obj.key)"}
            $bounds=$expected[$obj.key].bounds
            $primitive=if($actual -is [Collections.IDictionary]){$actual['primitive']}
                elseif($actual.PSObject.Properties.Name -contains 'primitive'){$actual.primitive}else{$null}
            Assert-RsBuildLocalBounds $obj $actual.bounds.local $bounds $primitive
            $outer=Get-RsBuildWorldBounds $bounds $expected[$obj.key].transform
            foreach($side in @('min','max')){Assert-RsBuildVector $actual.bounds.world.$side 1000000000}
            for($i=0;$i -lt 3;$i++){
                if($actual.bounds.world.min[$i] -gt $actual.bounds.world.max[$i] -or $actual.bounds.world.min[$i] -lt ($outer.min[$i]-0.0000001) -or $actual.bounds.world.max[$i] -gt ($outer.max[$i]+0.0000001)){throw 'World bounds are not contained in transformed local bounds'}
            }
            if($obj.Contains('expectedWorldBounds')){$outer=$obj.expectedWorldBounds}
            if($obj.kind -ceq 'box' -or $obj.Contains('expectedWorldBounds')){
                Assert-RsBuildClose $actual.bounds.world.min $outer.min;Assert-RsBuildClose $actual.bounds.world.max $outer.max
            }
        }
        $observations[$obj.key]=$actual
    }
    if($Complete){
        $list=Get-RsBuildResource '/api/objects' $TokenPath
        $frames=Get-RsBuildResource '/api/frames' $TokenPath
        if($list.stationId -ne $Context.stationId -or $frames.stationId -ne $Context.stationId){throw 'Inventory station changed'}
        foreach($item in $list.objects){
            if($item.id -notin @($Bindings.Values)){
                $extra=Get-RsBuildResource ('/api/objects/'+[uri]::EscapeDataString($item.id)) $TokenPath
                if($extra.parentId -eq $Context.stationId){throw 'Unexpected root graphic object in build'}
            }
        }
        $wantedFrames=@($Spec.objects|Where-Object kind -CEQ 'frame'|ForEach-Object {$Bindings[$_.key]})
        if(@($frames.frames).Count -ne $wantedFrames.Count){throw 'Unexpected modelling frame count'}
        foreach($frame in $frames.frames){if($frame.frameId -notin $wantedFrames){throw 'Unexpected modelling frame ID'}}
    }
    return $observations
}

function Get-RsBuildRelativeTransform($Parent,$Child) {
    # R_parent^T * (T_child - T_parent), R_parent^T * R_child.
    $inverse=@{t=@(0,0,0);r=@($Parent.r[0],$Parent.r[3],$Parent.r[6],$Parent.r[1],$Parent.r[4],$Parent.r[7],$Parent.r[2],$Parent.r[5],$Parent.r[8])}
    $difference=@{t=@(($Child.t[0]-$Parent.t[0]),($Child.t[1]-$Parent.t[1]),($Child.t[2]-$Parent.t[2]));r=$Child.r}
    return Join-RsBuildTransform $inverse $difference
}

function Get-RsBuildAttachmentPolicy {
    return @{version=1;staticAttachmentVersion=1;mode='keepWorld';absoluteMatrixTolerance=0.0000001;exactInventory=$true}
}

function Read-RsBuildAttachments($Spec,$Context,$Bindings,$AttachmentBindings,[string]$TokenPath,[switch]$Complete) {
    $observations=[ordered]@{}
    if(!$Spec.Contains('attachments')){return $observations}
    if($AttachmentBindings -isnot [Collections.IDictionary]){throw 'Missing retained attachment bindings'}
    if($Complete -and $AttachmentBindings.Count -ne $Spec.attachments.Count){throw 'Missing attachment bindings'}
    $wantedKeys=@($Spec.attachments|ForEach-Object {$_.key})
    $wantedIds=[Collections.Generic.HashSet[guid]]::new()
    foreach($key in $AttachmentBindings.Keys){
        $id=[guid]::Empty
        if($key -cnotin $wantedKeys -or $AttachmentBindings[$key] -isnot [string] -or
            ![guid]::TryParse($AttachmentBindings[$key],[ref]$id) -or !$wantedIds.Add($id) -or
            @($Bindings.Values|Where-Object {[guid]$_ -eq $id}).Count){throw 'Invalid retained attachment bindings'}
    }
    $inventory=Get-RsBuildResource '/api/attachments' $TokenPath
    if($inventory.stationId -ne $Context.stationId -or $inventory.stationFile -ine $Context.stationFile -or
        $inventory.units.translation -cne 'm' -or $inventory.units.angles -cne 'rad' -or $inventory.attachments -isnot [array]){throw 'Attachment inventory station/file/units differs'}
    $actuals=[Collections.Generic.Dictionary[guid,object]]::new()
    foreach($actual in $inventory.attachments){
        $id=[guid]::Empty
        if(![guid]::TryParse($actual.attachmentId,[ref]$id) -or !$wantedIds.Contains($id) -or !$actuals.TryAdd($id,$actual)){
            throw 'Unexpected or duplicate attachment in build'
        }
    }
    if($actuals.Count -ne $wantedIds.Count){throw 'Attachment inventory differs from retained bindings'}
    $expected=Get-RsBuildExpected $Spec
    foreach($link in $Spec.attachments){
        if(!$AttachmentBindings.Contains($link.key)){if($Complete){throw 'Missing attachment binding'};continue}
        $actual=$actuals[[guid]$AttachmentBindings[$link.key]]
        $parent=[guid]::Empty;$child=[guid]::Empty
        if($actual.apiManaged -isnot [bool] -or !$actual.apiManaged -or
            ![guid]::TryParse($actual.parentId,[ref]$parent) -or ![guid]::TryParse($actual.childId,[ref]$child) -or
            $parent -ne [guid]$Bindings[$link.parent] -or $child -ne [guid]$Bindings[$link.child] -or $actual.offset.reference -cne 'attachmentParent'){
            throw "Attachment endpoints/marker/reference differs: $($link.key)"
        }
        Assert-RsBuildVector $actual.offset.translation 1000000000;Assert-RsBuildVector $actual.offset.rotation
        $pose=Get-RsBuildTransform $actual.offset
        $relative=Get-RsBuildRelativeTransform $expected[$link.parent].transform $expected[$link.child].transform
        Assert-RsBuildClose $pose.t $relative.t;Assert-RsBuildClose $pose.r $relative.r
        $observations[$link.key]=$actual
    }
    return $observations
}

function Get-RsBuildBody($Step,$Spec,$Context,$Bindings) {
    $id=$Step.requestId
    if($Step.key -ceq 'station.create'){return ''}
    if($Step.key -ceq 'station.save-as'){$body=[ordered]@{requestId=$id;stationId=$Context.stationId;expectedStationFile=$Context.stationFile;name=$Spec.name}}
    elseif($Step.key -ceq 'station.save'){$body=[ordered]@{stationId=$Context.stationId;expectedStationFile=$Context.stationFile}}
    elseif($Step.route -ceq '/api/attachments'){
        $link=@($Spec.attachments|Where-Object key -CEQ $Step.key.Split('.')[1])[0]
        $body=[ordered]@{stationId=$Context.stationId;expectedStationFile=$Context.stationFile;parentId=$Bindings[$link.parent];childId=$Bindings[$link.child];mode=$link.mode}
    }
    else {
        $key=$Step.key.Substring(0,$Step.key.LastIndexOf('.'));$obj=@($Spec.objects|Where-Object key -CEQ $key)[0]
        $pose=[ordered]@{reference=$obj.pose.reference;translation=$obj.pose.translation;rotation=$obj.pose.rotation}
        if($obj.pose.reference -ceq 'frame'){$pose.frameId=$Bindings[$obj.pose.frame]}
        if($Step.route -ceq '/api/objects/place'){$body=[ordered]@{stationId=$Context.stationId;expectedStationFile=$Context.stationFile;objectId=$Bindings[$key];pose=$pose}}
        elseif($obj.kind -ceq 'frame'){$body=[ordered]@{stationId=$Context.stationId;name=$obj.name;pose=$pose}}
        elseif($obj.kind -ceq 'robot'){$body=[ordered]@{requestId=$id;stationId=$Context.stationId;model=$obj.model;translation=$obj.pose.translation;rotation=$obj.pose.rotation}}
        else {
            $translation=if($obj.pose.reference -ceq 'world'){$obj.pose.translation}else{@(0,0,0)}
            $rotation=if($obj.pose.reference -ceq 'world'){$obj.pose.rotation}else{@(0,0,0)}
            $body=[ordered]@{stationId=$Context.stationId;name=$obj.name;translation=$translation;rotation=$rotation}
            if($obj.kind -ceq 'cad'){
                $body.expectedStationFile=$Context.stationFile;$body.sourceFile=$obj.sourceFile;$body.expectedSha256=$obj.sha256;$body.scaleFactor=$obj.scaleFactor;$body.coordinateSystem='world'
            } else {
                $body.shape=$obj.kind
                foreach($field in @('size','radius','height')){if($obj.Contains($field)){$body[$field]=$obj[$field]}}
            }
        }
    }
    return ($body|ConvertTo-Json -Depth 15 -Compress)
}

function Get-RsBuildSavedHash([string]$Path) {
    Assert-RsBuildPlainPath (Split-Path -Parent $Path)
    $info=[IO.FileInfo]::new($Path)
    if(!$info.Exists -or ($info.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Saved station file unavailable or linked'}
    $stream=[IO.FileStream]::new($Path,[IO.FileMode]::Open,[IO.FileAccess]::Read,([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
    try {return [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream))} finally {$stream.Dispose()}
}

function Test-RsStationBuild {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$RunDirectory,[string]$TokenPath=(Join-Path $env:LOCALAPPDATA 'RobotStudioApiCore\token.txt'))
    $build=Read-RsBuild $RunDirectory
    $result=Get-Content -Raw -LiteralPath (Join-Path $RunDirectory 'result.json')|ConvertFrom-Json -AsHashtable -Depth 60
    if($result.version -ne 1 -or $result.buildSha256 -cne $build.hash -or $result.bindings.Count -ne $build.spec.objects.Count){throw 'Build manifest and result disagree'}
    if($build.manifest.version -eq 2 -and $result.catalogSha256 -cne $build.manifest.catalogSha256){throw 'Result catalog digest differs from the retained build'}
    $ids=[Collections.Generic.HashSet[guid]]::new()
    foreach($obj in $build.spec.objects){
        $id=[guid]::Empty
        if(!$result.bindings.Contains($obj.key) -or ![guid]::TryParse($result.bindings[$obj.key],[ref]$id) -or !$ids.Add($id)){throw 'Invalid retained object bindings'}
    }
    $context=@{stationId=$result.stationId;stationFile=$result.stationFile;libraryModels=@($build.spec.objects|Where-Object kind -CEQ 'robot'|ForEach-Object {$_.model})}
    $status=Assert-RsBuildHost $context $TokenPath -ReadOnly
    if($status.stationDirty){throw 'Saved build is now dirty'}
    if($build.spec.Contains('attachments')){Assert-RsBuildAttachmentCapability $status}
    $objects=Read-RsBuildObjects $build.spec $result $result.bindings $TokenPath -Complete
    if($build.spec.Contains('attachments')){$attachments=Read-RsBuildAttachments $build.spec $context $result.bindings $result.attachmentBindings $TokenPath -Complete}
    $hash=Get-RsBuildSavedHash $result.stationFile
    if($hash -cne $result.savedSha256){throw 'Saved station bytes changed since build'}
    $status=Assert-RsBuildHost $context $TokenPath -ReadOnly
    if($status.stationDirty){throw 'Station changed during verification'}
    $verification=[ordered]@{stationId=$result.stationId;stationFile=$result.stationFile;savedSha256=$hash;verified=$true;objects=$objects;verificationPolicy=(Get-RsBuildVerificationPolicy);readOnly=$true;jobLookups=0;reopenedVerified=$false}
    if($build.manifest.version -eq 2){$verification.catalogSha256=$build.manifest.catalogSha256}
    if($build.spec.Contains('attachments')){
        $verification.attachmentBindings=$result.attachmentBindings;$verification.attachments=$attachments
        $verification.attachmentVerificationPolicy=Get-RsBuildAttachmentPolicy
    }
    return [pscustomobject]$verification
}

function Invoke-RsStationBuild {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$RunDirectory,
        [string]$TokenPath=(Join-Path $env:LOCALAPPDATA 'RobotStudioApiCore\token.txt'),
        [string]$CadDirectory=(Join-Path $env:LOCALAPPDATA 'RobotStudioApiCore\CadImports'),
        [ValidateRange(1,3600)][int]$TimeoutSec=120)
    $directory=[IO.Path]::GetFullPath($RunDirectory)
    Assert-RsBuildPlainPath $directory
    $lock=[IO.FileStream]::new((Join-Path $directory 'run.lock'),[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
    try {
        $build=Read-RsBuild $directory;$spec=$build.spec
        if(Test-Path -LiteralPath (Join-Path $directory 'result.json')){return Test-RsStationBuild -RunDirectory $directory -TokenPath $TokenPath}
        # All input dependencies are checked before the first POST. The server independently rechecks CAD on execution.
        Assert-RsBuildAssets $spec $CadDirectory $TokenPath
        $context=@{stationId=$null;stationFile=$null;libraryModels=@()}
        if($spec.station.mode -ceq 'existing-empty'){$context.stationId=$spec.station.stationId;$context.stationFile=$spec.station.expectedStationFile}
        $bindings=[ordered]@{};$ready=[ordered]@{};$attachmentBindings=[ordered]@{}
        foreach($step in $build.manifest.steps){
            $intentPath=Join-Path $directory ($step.requestId+'.intent.json')
            $body=Get-RsBuildBody $step $spec $context $bindings
            $attempted=@(Get-ChildItem -LiteralPath $directory -Filter ($step.requestId+'.attempt-*.json')).Count -gt 0
            if(Test-Path -LiteralPath $intentPath){
                $retained=Get-Content -Raw -LiteralPath $intentPath|ConvertFrom-Json
                if($retained.route -cne $step.route -or $retained.body -cne $body){throw 'Retained step body differs; preserve evidence and inspect state'}
            } elseif($attempted){throw 'Attempt exists without intent; do not send'}
            if($attempted){
                # Never POST again, including after 404, admission rejection or process restart.
                $receipt=Receive-RsApiJob -IntentPath $intentPath -TokenPath $TokenPath -TimeoutSec $TimeoutSec
            } else {
                $empty=($step.key -ceq 'station.save-as' -and $spec.station.mode -ceq 'existing-empty')
                Assert-RsBuildHost $context $TokenPath -Empty:$empty|Out-Null
                if($ready.Count){Read-RsBuildObjects $spec $context $ready $TokenPath -Complete:($step.key -ceq 'station.save')|Out-Null}
                if($context.stationId){Read-RsBuildAttachments $spec $context $bindings $attachmentBindings $TokenPath -Complete:($step.key -ceq 'station.save')|Out-Null}
                if(!(Test-Path -LiteralPath $intentPath)){New-RsApiIntent -Directory $directory -Route $step.route -Json $body -RequestId $step.requestId|Out-Null}
                $receipt=Invoke-RsApiIntent -IntentPath $intentPath -TokenPath $TokenPath -TimeoutSec $TimeoutSec
            }
            if($receipt.Job.status -cne 'done' -or $receipt.Job.outcomeUncertain){throw "Build stopped at $($step.key), retained ID $($step.requestId). Inspect the job/state; no new-ID retry or cleanup was issued."}
            $result=$receipt.Job.result
            if($step.key -ceq 'station.create'){$context.stationId=$result.stationId;$context.stationFile=$result.stationFile}
            elseif($step.key -ceq 'station.save-as'){
                if($result.stationId -ne $context.stationId -or !$result.saved){throw 'Unexpected Save As result'}
                $context.stationFile=$result.stationFile
            } elseif($step.key -ceq 'station.save'){
                if($result.stationId -ne $context.stationId -or $result.stationFile -ine $context.stationFile -or !$result.saved -or $result.stationDirty){throw 'Unexpected save result'}
            } elseif($step.route -ceq '/api/attachments'){
                $key=$step.key.Split('.')[1];$link=@($spec.attachments|Where-Object key -CEQ $key)[0]
                $guid=[guid]::Empty
                if($result.stationId -ne $context.stationId -or $result.stationFile -ine $context.stationFile -or
                    $result.operation -cne 'attach' -or $result.mode -cne 'keepWorld' -or
                    $result.parentId -ne $bindings[$link.parent] -or $result.childId -ne $bindings[$link.child] -or
                    ![guid]::TryParse($result.attachmentId,[ref]$guid) -or $result.attachmentId -in @($attachmentBindings.Values) -or
                    $result.attachmentId -in @($bindings.Values)){throw 'Invalid attachment result/binding'}
                $attachmentBindings[$key]=$result.attachmentId
            } else {
                $key=$step.key.Substring(0,$step.key.LastIndexOf('.'))
                if($result.stationId -ne $context.stationId){throw 'Result station changed'}
                if($step.key.EndsWith('.create')){
                    $objectId=if($step.route -ceq '/api/frames'){$result.frameId}else{$result.objectId}
                    $guid=[guid]::Empty
                    if(![guid]::TryParse($objectId,[ref]$guid) -or $objectId -in @($bindings.Values)){throw 'Invalid/duplicate result object ID'}
                    $bindings[$key]=$objectId
                    $obj=@($spec.objects|Where-Object key -CEQ $key)[0]
                    if($obj.kind -ceq 'robot'){$context.libraryModels=@($obj.model)}
                    if($obj.kind -ceq 'frame' -or $obj.pose.reference -ceq 'world'){$ready[$key]=$objectId}
                } else {$ready[$key]=$bindings[$key]}
            }
            Write-Progress -Activity ('Build '+$spec.name) -Status $step.key
        }
        Assert-RsBuildHost $context $TokenPath|Out-Null
        $objects=Read-RsBuildObjects $spec $context $bindings $TokenPath -Complete
        if($spec.Contains('attachments')){$attachments=Read-RsBuildAttachments $spec $context $bindings $attachmentBindings $TokenPath -Complete}
        $status=Assert-RsBuildHost $context $TokenPath
        if($status.stationDirty){throw 'Build did not finish clean'}
        $hash=Get-RsBuildSavedHash $context.stationFile
        $final=[ordered]@{version=1;buildSha256=$build.hash;name=$spec.name;stationId=$context.stationId;stationFile=$context.stationFile;bindings=$bindings;
            objects=$objects;verificationPolicy=(Get-RsBuildVerificationPolicy);savedSha256=$hash;saved=$true;verified=$true;controllerCount=0;motionStarted=$false;collisionChecked=$false;reopenedVerified=$false;completedUtc=[DateTimeOffset]::UtcNow}
        if($build.manifest.version -eq 2){$final.catalogSha256=$build.manifest.catalogSha256}
        if($spec.Contains('attachments')){
            $final.attachmentBindings=$attachmentBindings;$final.attachments=$attachments
            $final.attachmentVerificationPolicy=Get-RsBuildAttachmentPolicy
        }
        Write-RsBuildJson (Join-Path $directory 'result.json') $final
        return [pscustomobject]$final
    } finally {$lock.Dispose();Write-Progress -Activity 'Station build' -Completed}
}

. (Join-Path $PSScriptRoot 'ComponentCatalog.ps1')
Export-ModuleMember -Function New-RsStationBuild,Invoke-RsStationBuild,Test-RsStationBuild,Get-RsComponentCatalog
