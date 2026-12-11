#requires -Version 7.0
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$module=Import-Module (Join-Path $PSScriptRoot '..\scripts\StationBuilder.psm1') -Force -PassThru
$root=Join-Path ([IO.Path]::GetTempPath()) ('rs-builder-'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($root)
function Assert($Condition,[string]$Message){if(!$Condition){throw $Message}}
function Reject([scriptblock]$Action,[string]$Message){$rejected=$false;try {& $Action|Out-Null}catch{$rejected=$true};Assert $rejected $Message}
function Write-Spec($Spec,[string]$Name){$path=Join-Path $root ($Name+'.json');$Spec|ConvertTo-Json -Depth 20|Set-Content -LiteralPath $path;return $path}
try {
    $cad=Join-Path $root 'input.sat';[IO.File]::WriteAllText($cad,'mock trusted CAD bytes')
    $hash=(Get-FileHash -LiteralPath $cad -Algorithm SHA256).Hash
    $world=@{reference='world';translation=@(0,0,0);rotation=@(0,0,0)}
    $spec=@{version=1;name='StaticTest';units=@{translation='m';angles='rad'};station=@{mode='new'};objects=@(
        @{key='fixture';kind='frame';name='Fixture';pose=@{reference='world';translation=@(.5,.1,.2);rotation=@(0,0,([Math]::PI/2))}},
        @{key='block';kind='box';name='Block';size=@(.1,.05,.02);pose=@{reference='frame';frame='fixture';translation=@(.1,.02,.03);rotation=@(0,0,(-[Math]::PI/2))}},
        @{key='post';kind='cylinder';name='Post';radius=.1;height=.2;pose=@{reference='world';translation=@(1,0,0);rotation=@(0,0,0)}},
        @{key='ball';kind='sphere';name='Ball';radius=.05;pose=@{reference='world';translation=@(2,0,0);rotation=@(0,0,0)}},
        @{key='cad';kind='cad';name='Cad';sourceFile='input.sat';sha256=$hash;scaleFactor=1;expectedLocalBounds=@{min=@(0,0,0);max=@(.1,.05,.02)};pose=@{reference='world';translation=@(3,0,0);rotation=@(0,0,([Math]::PI/2))}},
        @{key='robot';kind='robot';model='ABB.RobotStudio.Models.IRB120-1.1/IRB120_3_58_G_01.rslib';pose=$world}
    )}
    $path=Write-Spec $spec 'valid'
    & $module {
        function script:Reset-Mock {
            $script:api=@{stationId=$null;file=$null;dirty=$false;objects=@{};jobs=@{};posts=0;lookups=0;failRoute=$null;missing=$false;lost=$false;lostRoute='/api/parts/primitive';catalog=$true;controllers=0;time=0;badGeometry=$false;hash=('A'*64);extraProjects=@();primitiveVersion=2;attachmentVersion=1;attachments=@{};attachmentReads=0;badAttachment=''}
        }
        function script:New-MockPrimitive($Kind,$Radius,$Height=0){
            $size=if($Kind -ceq 'cylinder'){@($Radius,$Radius,$Height)}else{@($Radius,0,0)}
            return @{available=$true;bodyCount=1;kind=$Kind;size=$size;dimensionSource='SdkPrimitiveSize';
                pose=@{reference='part';translation=@(0,0,0);rotation=@(0,0,0)};units=@{translation='m';angles='rad';size='m'}}
        }
        function script:Get-RsBuildSavedHash($Path){return $script:api.hash}
        function script:Get-RsBuildResource($Route,$TokenPath){
            $a=$script:api
            switch -CaseSensitive ($Route){
                '/api/status' {
                    $status=@{stationId=$a.stationId;stationFile=$a.file;station='Mock';stationDirty=$a.dirty;mutationProtocolVersion=2;journalAvailable=$true;primitiveInspectionVersion=$a.primitiveVersion}
                    if($null -ne $a.attachmentVersion){$status.staticAttachmentVersion=$a.attachmentVersion};return $status
                }
                '/api/attachments' {
                    $a.attachmentReads++
                    $items=@($a.attachments.Values|ForEach-Object {$_|ConvertTo-Json -Depth 10|ConvertFrom-Json -AsHashtable})
                    $inventory=@{stationId=$a.stationId;stationFile=$a.file;units=@{translation='m';angles='rad'};attachments=$items}
                    if($items.Count){
                        switch($a.badAttachment){
                            missing {$inventory.attachments=@()}
                            extra {$copy=$items[0]|ConvertTo-Json -Depth 10|ConvertFrom-Json -AsHashtable;$copy.attachmentId=[guid]::NewGuid().ToString('B');$inventory.attachments+=@($copy)}
                            duplicate {$inventory.attachments+=@($items[0])}
                            parent {$items[0].parentId=$items[0].childId}
                            child {$items[0].childId=$items[0].parentId}
                            marker {$items[0].apiManaged=$false}
                            offset {$items[0].offset.translation[0]+=.001}
                            rotation {$items[0].offset.rotation[2]+=.01}
                            units {$inventory.units.translation='mm'}
                            file {$inventory.stationFile='C:\Other.rsstn'}
                        }
                    }
                    return $inventory
                }
                '/api/projects' {
                    # Real Invoke-WebRequest JSON produces PSCustomObject entries.
                    $inventory=@{testStationDirectory='C:\MockLocal\RobotStudioApiCore\TestStations';activeProjectId=$a.stationId;simulationState='Ready';simulationTimeMilliseconds=$a.time;projects=@(if($a.stationId){@{projectId=$a.stationId;projectType='Station';stationId=$a.stationId;projectFile=$a.file;isActive=$true;readOnly=$false;controllerCount=$a.controllers;transientObjectCount=0}})+@($a.extraProjects)}
                    return ($inventory|ConvertTo-Json -Depth 10|ConvertFrom-Json)
                }
                '/api/simulation' {return @{stationId=$a.stationId;state='Ready';timeMilliseconds=$a.time}}
                '/api/controllers' {return @{stationId=$a.stationId;controllers=@(if($a.controllers){@{controllerId='must-not-start'}})}}
                '/api/library/robots' {return @{models=@(if($a.catalog){@{model='ABB.RobotStudio.Models.IRB120-1.1/IRB120_3_58_G_01.rslib'}})}}
                '/api/objects' {return @{stationId=$a.stationId;objects=@($a.objects.Values|Where-Object type -CNE 'Frame'|ForEach-Object {@{id=$_.objectId}})}}
                '/api/frames' {return @{stationId=$a.stationId;frames=@($a.objects.Values|Where-Object type -CEQ 'Frame'|ForEach-Object {@{frameId=$_.objectId}})}}
                default {
                    if(!$Route.StartsWith('/api/objects/')){throw 'Unexpected mock GET route'}
                    $id=[uri]::UnescapeDataString($Route.Substring('/api/objects/'.Length))
                    if(!$a.objects.ContainsKey($id)){throw 'Mock object not found'}
                    $value=$a.objects[$id];$value.stationFile=$a.file
                    return $value
                }
            }
        }
        function script:Invoke-RsApiIntent($IntentPath,$TokenPath,$TimeoutSec){
            $intent=Get-Content -Raw -LiteralPath $IntentPath|ConvertFrom-Json
            Write-RsBuildJson (Join-Path (Split-Path $IntentPath) ($intent.requestId+'.attempt-mock.json')) @{attempted=$true}
            $a=$script:api;$a.posts++
            $b=if($intent.body){$intent.body|ConvertFrom-Json -AsHashtable}else{@{}}
            $failed=$a.failRoute -ceq $intent.route
            if($failed){$result=$null}
            elseif($intent.route -ceq '/api/station/create-test'){
                $a.stationId='{11111111-1111-1111-1111-111111111111}';$a.file='C:\MockLocal\RobotStudioApiCore\TestStations\new\API_Core_Test_new.rsstn'
                $result=@{stationId=$a.stationId;stationFile=$a.file}
            } elseif($intent.route -ceq '/api/station/save-as'){
                $a.file='C:\MockLocal\RobotStudioApiCore\TestStations\copy\API_Core_Test_StaticTest.rsstn'
                $result=@{stationId=$a.stationId;stationFile=$a.file;saved=$true}
            } elseif($intent.route -ceq '/api/station/save'){
                $a.dirty=$false;$result=@{stationId=$a.stationId;stationFile=$a.file;saved=$true;stationDirty=$false}
            } elseif($intent.route -ceq '/api/attachments'){
                # Literal offsets from the independently accepted A/B/C poses,
                # not calculated with the production relative-transform helper.
                $parent=$a.objects[$b.parentId].name;$child=$a.objects[$b.childId].name
                if($parent -ceq 'AssemblyA' -and $child -ceq 'AssemblyB'){$offset=@{reference='attachmentParent';translation=@(.1,-.2,.1);rotation=@(0,0,(-[Math]::PI/2))}}
                elseif($parent -ceq 'AssemblyB' -and $child -ceq 'AssemblyC'){$offset=@{reference='attachmentParent';translation=@(.05,0,.1);rotation=@(0,([Math]::PI/2),0)}}
                else {throw 'Unexpected mock attachment endpoints'}
                $id=[guid]::NewGuid().ToString('B');$a.attachments[$id]=@{attachmentId=$id;parentId=$b.parentId;childId=$b.childId;apiManaged=$true;offset=$offset}
                $a.dirty=$true;$result=@{stationId=$a.stationId;stationFile=$a.file;attachmentId=$id;parentId=$b.parentId;childId=$b.childId;operation='attach';mode=$b.mode}
            } elseif($intent.route -ceq '/api/objects/place'){
                $obj=$a.objects[$b.objectId]
                # Independent known fixture: Rz(90) * ([.1,.02,.03], Rz(-90)).
                $obj.pose.world=@{reference='world';translation=@(.48,.2,.23);rotation=@(0,0,0)}
                $obj.bounds.world=@{available=$true;min=@(.48,.2,.23);max=@(.58,.25,.25)}
                $a.dirty=$true;$result=@{stationId=$a.stationId;objectId=$b.objectId}
            } else {
                $id=[guid]::NewGuid().ToString('B');$type='Part'
                $pose=if($b.Contains('pose')){$b.pose}else{@{reference='world';translation=$b.translation;rotation=$b.rotation}};$bounds=$null;$geometry=$null
                if($intent.route -ceq '/api/frames'){$type='Frame';$pose=$b.pose;$name=$b.name}
                elseif($intent.route -ceq '/api/robots'){
                    $type='Mechanism';$name='MockRobot'
                    # Inventory shape observed after live rslib import, including
                    # SDK isDirty=true on the nonactive read-only dependency.
                    $a.extraProjects=@(@{projectId='{22222222-2222-2222-2222-222222222222}';projectType='GraphicComponentLibrary';
                        projectFile='C:\MockLocal\ABB\DistributionPackages2\ABB.RobotStudio.Models.IRB120-1.1\RobotStudio\LibraryComponents\IRB120_3_58_G_01.rslib';
                        isActive=$false;isDirty=$true;readOnly=$true;stationId=$null;controllerCount=$null;transientObjectCount=$null})
                }
                else {
                    $name=$b.name;$geometry=$true
                    switch -CaseSensitive ($name){
                        Block {
                            $local=@{min=@(0,0,0);max=@(.1,.05,.02)};$wb=$local
                            if($b.translation[0] -eq .48){$wb=@{min=@(.48,.2,.23);max=@(.58,.25,.25)}}
                        }
                        # Cylinder approximation is synthetic; sphere is the
                        # tester's observed 25-mm bounds scaled to this 50-mm radius.
                        Post {$local=@{min=@(-.0995,-.0998,0);max=@(.0995,.0998,.2)};$wb=@{min=@(.9005,-.0998,0);max=@(1.0995,.0998,.2)}}
                        Ball {$local=@{min=@(-.0498292236328125,-.049659030914306644,-.05);max=@(.0498292236328125,.049659030914306644,.05)};$wb=@{min=@(1.9501707763671875,-.049659030914306644,-.05);max=@(2.0498292236328125,.049659030914306644,.05)}}
                        Cad {$local=@{min=@(0,0,0);max=@(.1,.05,.02)};$wb=@{min=@(2.95,0,0);max=@(3,.1,.02)}}
                        AssemblyA {$local=@{min=@(0,0,0);max=@(.01,.01,.01)};$wb=@{min=@(.19,.1,0);max=@(.2,.11,.01)}}
                        AssemblyB {$local=@{min=@(0,0,0);max=@(.01,.01,.01)};$wb=@{min=@(.4,.2,.1);max=@(.41,.21,.11)}}
                        AssemblyC {$local=@{min=@(0,0,0);max=@(.01,.01,.01)};$wb=@{min=@(.45,.2,.19);max=@(.46,.21,.2)}}
                        Witness {$local=@{min=@(0,0,0);max=@(.01,.01,.01)};$wb=@{min=@(1,1,0);max=@(1.01,1.01,.01)}}
                        default {throw 'Unexpected mock object'}
                    }
                    $bounds=@{local=@{available=$true;min=$local.min;max=$local.max};world=@{available=$true;min=$wb.min;max=$wb.max}}
                }
                $a.objects[$id]=@{stationId=$a.stationId;stationFile=$a.file;objectId=$id;parentId=$a.stationId;name=$name;type=$type;
                    units=@{translation='m';angles='rad';bounds='m'};pose=@{world=$pose};hasGeometry=$geometry;bounds=$bounds;primitive=$null}
                if($name -ceq 'Post'){$a.objects[$id].primitive=New-MockPrimitive 'cylinder' .1 .2}
                if($name -ceq 'Ball'){$a.objects[$id].primitive=New-MockPrimitive 'sphere' .05}
                if($a.badGeometry -and $name -ceq 'Cad'){$a.objects[$id].bounds.local.max[0]=.2}
                $a.dirty=$true
                $result=@{stationId=$a.stationId;objectId=$id;frameId=$id}
            }
            $job=@{status=$(if($failed){'failed'}else{'done'});jobId=$intent.requestId;outcomeUncertain=$failed;result=$result}
            $a.jobs[$intent.requestId]=$job
            if($a.lost -and $intent.route -ceq $a.lostRoute){$a.lost=$false;throw 'Simulated interruption after committed remote creation'}
            return @{Job=$job}
        }
        function script:Receive-RsApiJob($IntentPath,$TokenPath,$TimeoutSec){
            $intent=Get-Content -Raw -LiteralPath $IntentPath|ConvertFrom-Json
            $script:api.lookups++
            if($script:api.missing -or !$script:api.jobs.ContainsKey($intent.requestId)){throw 'Mock job unavailable; do not infer nonexecution'}
            return @{Job=$script:api.jobs[$intent.requestId]}
        }
        Reset-Mock
    }
    $run=Join-Path $root 'happy'
    $prepared=New-RsStationBuild -SpecificationPath $path -RunDirectory $run
    Assert ($prepared.StepCount -eq 10) 'Wrong step plan'
    Reject {New-RsStationBuild -SpecificationPath $path -RunDirectory $run} 'Existing run overwritten'
    $result=Invoke-RsStationBuild -RunDirectory $run -CadDirectory $root
    Assert ($result.verified -and $result.saved -and $result.bindings.Count -eq 6) 'Happy build did not verify/save all aliases'
    Assert ((& $module {$script:api.attachmentReads}) -eq 0 -and 'attachmentBindings' -notin $result.PSObject.Properties.Name) 'Legacy plan started using attachment inventory/result fields'
    $posts=& $module {$script:api.posts}
    Assert ($posts -eq 10) 'Unexpected POST count'
    Remove-Item -LiteralPath $cad
    $verified=Invoke-RsStationBuild -RunDirectory $run -CadDirectory $root
    Assert ($verified.readOnly -and $verified.jobLookups -eq 0 -and (& $module {$script:api.posts}) -eq $posts) 'Completed build issued writes or needed CAD/job history'
    & $module {$script:api.hash='B'*64}
    Reject {Test-RsStationBuild -RunDirectory $run} 'Changed saved bytes accepted'
    & $module {$script:api.hash='A'*64}
    $libraries=& $module {$script:api.extraProjects|ConvertTo-Json -Depth 10 -AsArray}
    foreach($mode in @('writable','active','foreign-model','outside-root','foreign-project','duplicate-library','same-id-station')){
        & $module {param($Json,$Mode)
            $projects=@(ConvertFrom-Json -InputObject $Json -AsHashtable)
            $intruder=@(ConvertFrom-Json -InputObject $Json -AsHashtable)
            $intruder=$intruder[0]
            switch($Mode){
                writable {$intruder.readOnly=$false;$projects=@($intruder)}
                active {$intruder.isActive=$true;$projects=@($intruder)}
                foreign-model {$intruder.projectFile=$intruder.projectFile.Replace('IRB120_3_58_G_01.rslib','IRB120T_3_58_G_01.rslib');$projects=@($intruder)}
                outside-root {$intruder.projectFile=$intruder.projectFile.Replace('C:\MockLocal','D:\Foreign');$projects=@($intruder)}
                foreign-project {$intruder.projectId='{33333333-3333-3333-3333-333333333333}';$intruder.projectType='OtherDocument';$projects+=@($intruder)}
                duplicate-library {$intruder.projectId='{33333333-3333-3333-3333-333333333333}';$projects+=@($intruder)}
                same-id-station {$intruder.projectId=$script:api.stationId;$intruder.stationId=$script:api.stationId;$intruder.projectType='Station';$intruder.projectFile='C:\OtherCopy.rsstn';$projects+=@($intruder)}
            }
            $script:api.extraProjects=$projects
        } $libraries $mode
        Reject {Test-RsStationBuild -RunDirectory $run} "Unsafe open project accepted: $mode"
    }
    & $module {param($Json)
        $script:api.extraProjects=@(ConvertFrom-Json -InputObject $Json -AsHashtable)
        $context=@{stationId=$script:api.stationId;stationFile=$script:api.file;libraryModels=@()}
        $rejected=$false;try {Assert-RsBuildHost $context 'unused'|Out-Null}catch{$rejected=$true}
        if(!$rejected){throw 'Library accepted without a confirmed robot import'}
        $script:api.extraProjects=@() # Host may unload the dependency after reopening.
    } $libraries
    Assert ((Test-RsStationBuild -RunDirectory $run).verified) 'Reopened scene required a still-open library project'
    & $module {param($Json) $script:api.extraProjects=@(ConvertFrom-Json -InputObject $Json -AsHashtable)} $libraries
    Assert ((& $module {$script:api.posts}) -eq $posts) 'Project-guard reinspection issued POST'
    & $module {$entry=@($script:api.objects.Values|Where-Object name -CEQ 'Block')[0];$entry.pose.world.translation[0]+=.01}
    Reject {Test-RsStationBuild -RunDirectory $run} 'Changed saved pose accepted'
    [IO.File]::WriteAllText($cad,'mock trusted CAD bytes')

    & $module {Reset-Mock;$script:api.lost=$true}
    $run=Join-Path $root 'interrupted';New-RsStationBuild $path $run|Out-Null
    Reject {Invoke-RsStationBuild -RunDirectory $run -CadDirectory $root} 'Interruption not surfaced'
    Assert ((& $module {$script:api.posts}) -eq 4) 'Wrong interruption point'
    $recovered=Invoke-RsStationBuild -RunDirectory $run -CadDirectory $root
    Assert ($recovered.verified -and (& $module {$script:api.posts}) -eq 10 -and (& $module {$script:api.lookups}) -eq 4) 'Interrupted create duplicated or not reconciled by same IDs'

    foreach($mode in @('uncertain','missing')){
        & $module {Reset-Mock;$script:api.failRoute='/api/parts/primitive'}
        $run=Join-Path $root $mode;New-RsStationBuild $path $run|Out-Null
        Reject {Invoke-RsStationBuild -RunDirectory $run -CadDirectory $root} 'Failed/uncertain job accepted'
        $posts=& $module {$script:api.posts}
        if($mode -eq 'missing'){& $module {$script:api.missing=$true}}
        Reject {Invoke-RsStationBuild -RunDirectory $run -CadDirectory $root} 'Failed/missing job retried'
        Assert ((& $module {$script:api.posts}) -eq $posts) 'POST after ambiguous outcome'
    }
    foreach($mode in @('catalog','hash','occupied','active-time','old-api','physical-api')){
        & $module {Reset-Mock}
        if($mode -eq 'catalog'){& $module {$script:api.catalog=$false}}
        if($mode -eq 'hash'){[IO.File]::WriteAllText($cad,'wrong CAD')}
        if($mode -eq 'occupied'){& $module {$script:api.stationId='existing';$script:api.file='C:\Other.rsstn'}}
        if($mode -eq 'active-time'){& $module {$script:api.time=1}}
        if($mode -eq 'old-api'){& $module {$script:api.primitiveVersion=0}}
        if($mode -eq 'physical-api'){& $module {$script:api.primitiveVersion=1}}
        $run=Join-Path $root $mode;New-RsStationBuild $path $run|Out-Null
        Reject {Invoke-RsStationBuild -RunDirectory $run -CadDirectory $root} 'Preflight should reject before POST'
        Assert ((& $module {$script:api.posts}) -eq 0) 'Preflight changed station'
        [IO.File]::WriteAllText($cad,'mock trusted CAD bytes')
    }
    & $module {Reset-Mock}
    $run=Join-Path $root 'locked';New-RsStationBuild $path $run|Out-Null
    $lock=[IO.FileStream]::new((Join-Path $run 'run.lock'),[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
    try {Reject {Invoke-RsStationBuild -RunDirectory $run -CadDirectory $root} 'Second executor acquired run lock'} finally {$lock.Dispose()}
    Assert ((& $module {$script:api.posts}) -eq 0) 'Concurrent execution posted'

    & $module {Reset-Mock;$script:api.badGeometry=$true}
    $run=Join-Path $root 'bad-geometry';New-RsStationBuild $path $run|Out-Null
    Reject {Invoke-RsStationBuild -RunDirectory $run -CadDirectory $root} 'Wrong imported geometry saved as success'
    Assert ((& $module {@($script:api.jobs.Values|Where-Object {$_.result -and $_.result.ContainsKey('stationDirty')}).Count}) -eq 0) 'Final save issued before geometry verification'

    $existing=Get-Content -Raw -LiteralPath $path|ConvertFrom-Json -AsHashtable
    $existing.station=@{mode='existing-empty';stationId='{11111111-1111-1111-1111-111111111111}';expectedStationFile='C:\MockLocal\RobotStudioApiCore\TestStations\empty\API_Core_Test_empty.rsstn'}
    $existingPath=Write-Spec $existing 'existing'
    & $module {Reset-Mock;$script:api.stationId='{11111111-1111-1111-1111-111111111111}';$script:api.file='C:\MockLocal\RobotStudioApiCore\TestStations\empty\API_Core_Test_empty.rsstn';$script:api.dirty=$true}
    $run=Join-Path $root 'dirty';New-RsStationBuild $existingPath $run|Out-Null
    Reject {Invoke-RsStationBuild -RunDirectory $run -CadDirectory $root} 'Dirty existing-empty station accepted'
    Assert ((& $module {$script:api.posts}) -eq 0) 'Dirty source mutated'
    & $module {$script:api.dirty=$false}
    $existingResult=Invoke-RsStationBuild -RunDirectory $run -CadDirectory $root
    Assert ($existingResult.verified -and (& $module {$script:api.posts}) -eq 9) 'Existing-empty build did not save to a separate file'

    # Robot-first reproduces the tester's failure before table.create. Simulate
    # losing the import completion locally: resume must GET that same robot ID.
    $robotFirst=Get-Content -Raw -LiteralPath $path|ConvertFrom-Json -AsHashtable
    $robotFirst.objects=@($robotFirst.objects|Where-Object kind -CEQ 'robot')+@($robotFirst.objects|Where-Object kind -CNE 'robot')
    $robotPath=Write-Spec $robotFirst 'robot-first'
    & $module {Reset-Mock;$script:api.lost=$true;$script:api.lostRoute='/api/robots'}
    $run=Join-Path $root 'robot-first';New-RsStationBuild $robotPath $run|Out-Null
    Reject {Invoke-RsStationBuild -RunDirectory $run -CadDirectory $root} 'Robot completion loss not surfaced'
    Assert ((& $module {$script:api.posts}) -eq 3) 'Import interruption should leave three accepted steps'
    $resumed=Invoke-RsStationBuild -RunDirectory $run -CadDirectory $root
    Assert ($resumed.verified -and (& $module {$script:api.posts}) -eq 10 -and (& $module {$script:api.lookups}) -eq 3) 'Read-only library blocked continuation or robot import was duplicated'

    $catalog=@{version=1;units=@{translation='m';angles='rad'};components=@(
        @{id='post';description='Synthetic test post';category='fixture';tags=@('post');origin='Base centre';geometry=@{kind='cylinder';radius=.1;height=.2};
            anchors=@(@{id='placement';translation=@(-.52,.2,.23);rotation=@(0,0,0)});provenance=@{status='declared';reference='Offline test coordinates'}},
        @{id='block';description='Test block';category='product';tags=@('block');origin='Lower corner';geometry=@{kind='box';size=@(.1,.05,.02)};
            anchors=@();provenance=@{status='declared';reference='Offline test dimensions'}}
    )}
    $v2=@{version=2;name='CatalogTest';units=$catalog.units;station=@{mode='new'};objects=@(
        @{key='post';kind='component';componentId='post';name='Post';pose=@{reference='world';translation=@(1,0,0);rotation=@(0,0,0)}},
        @{key='block';kind='component';componentId='block';name='Block';pose=@{reference='anchor';object='post';anchor='placement';translation=@(0,0,0);rotation=@(0,0,0)}}
    )}
    $catalogPath=Write-Spec $catalog 'catalog';$v2Path=Write-Spec $v2 'v2'
    & $module {Reset-Mock;$script:api.lost=$true}
    $run=Join-Path $root 'catalog-recovery';New-RsStationBuild $v2Path $run -CatalogPath $catalogPath|Out-Null
    Reject {Invoke-RsStationBuild -RunDirectory $run -CadDirectory $root} 'Catalog creation interruption not surfaced'
    Assert ((& $module {$script:api.posts}) -eq 3) 'Wrong catalog interruption point'
    Remove-Item -LiteralPath $catalogPath
    Remove-Item -LiteralPath $v2Path
    $resumed=Invoke-RsStationBuild -RunDirectory $run -CadDirectory $root
    Assert ($resumed.verified -and $resumed.bindings.Count -eq 2 -and $resumed.catalogSha256 -and (& $module {$script:api.posts}) -eq 5) 'Catalog snapshot recovery duplicated creation or needed external files'
    $verified=Invoke-RsStationBuild -RunDirectory $run
    Assert ($verified.readOnly -and $verified.catalogSha256 -ceq $resumed.catalogSha256 -and (& $module {$script:api.posts}) -eq 5) 'Completed catalog build issued writes or lost provenance'

    $assembly=@{version=1;name='AssemblyTest';units=@{translation='m';angles='rad'};station=@{mode='new'};objects=@(
        @{key='a';kind='box';name='AssemblyA';size=@(.01,.01,.01);pose=@{reference='world';translation=@(.2,.1,0);rotation=@(0,0,([Math]::PI/2))}},
        @{key='b';kind='box';name='AssemblyB';size=@(.01,.01,.01);pose=@{reference='world';translation=@(.4,.2,.1);rotation=@(0,0,0)}},
        @{key='c';kind='box';name='AssemblyC';size=@(.01,.01,.01);pose=@{reference='world';translation=@(.45,.2,.2);rotation=@(0,([Math]::PI/2),0)}},
        @{key='witness';kind='box';name='Witness';size=@(.01,.01,.01);pose=@{reference='world';translation=@(1,1,0);rotation=@(0,0,0)}}
    );attachments=@(@{key='ab';parent='a';child='b';mode='keepWorld'},@{key='bc';parent='b';child='c';mode='keepWorld'})}
    $assemblyPath=Write-Spec $assembly 'assembly'
    & $module {param($Json)
        $probe=ConvertFrom-RsStrictJson $Json
        $probe.objects[0].key='attachment';$probe.attachments[0].parent='attachment';$probe.attachments[0].key='create'
        $probe=Read-RsBuildSpecification ($probe|ConvertTo-Json -Depth 20)
        $steps=@(Get-RsBuildSteps $probe)
        if(@($steps.key|Select-Object -Unique).Count -ne $steps.Count){throw 'Object and attachment step namespaces collided'}
    } ($assembly|ConvertTo-Json -Depth 20)
    & $module {Reset-Mock;$script:api.primitiveVersion=0}
    $run=Join-Path $root 'assembly';$prepared=New-RsStationBuild $assemblyPath $run
    Assert ($prepared.StepCount -eq 9) 'Assembly steps missing'
    $result=Invoke-RsStationBuild $run
    Assert ($result.verified -and $result.attachmentBindings.Count -eq 2 -and $result.attachments.Count -eq 2 -and $result.attachmentVerificationPolicy.version -eq 1) 'Assembly did not verify/save links'
    $manifest=Get-Content -Raw -LiteralPath (Join-Path $run 'build.json')|ConvertFrom-Json
    Assert ($manifest.steps[6].key -ceq 'attachment.ab.create' -and $manifest.steps[7].key -ceq 'attachment.bc.create') 'Attachments were not scheduled after all object placements'
    & $module {$script:api.jobs=@{}}
    $verified=Test-RsStationBuild $run
    Assert ($verified.readOnly -and $verified.jobLookups -eq 0 -and $verified.attachments.Count -eq 2 -and (& $module {$script:api.posts}) -eq 9) 'Assembly VerifyOnly required jobs or issued POST'
    foreach($mode in @('missing','extra','duplicate','parent','child','marker','offset','rotation','units','file')){
        & $module {param($Mode)$script:api.badAttachment=$Mode} $mode
        Reject {Test-RsStationBuild $run} "Wrong attachment accepted: $mode"
    }
    & $module {$script:api.badAttachment=''}
    Assert ((Test-RsStationBuild $run).verified) 'Failed verification changed assembly state'
    $emptyAssembly=$assembly|ConvertTo-Json -Depth 20|ConvertFrom-Json -AsHashtable
    $emptyAssembly.attachments=@();$emptyPath=Write-Spec $emptyAssembly 'empty-attachments'
    & $module {Reset-Mock}
    $emptyRun=Join-Path $root 'empty-attachments';New-RsStationBuild $emptyPath $emptyRun|Out-Null
    $emptyResult=Invoke-RsStationBuild $emptyRun
    Assert ($emptyResult.verified -and $emptyResult.attachmentBindings.Count -eq 0 -and $emptyResult.attachments.Count -eq 0 -and (& $module {$script:api.posts}) -eq 7) 'Explicit empty attachment inventory did not verify'
    & $module {$id=[guid]::NewGuid().ToString('B');$script:api.attachments[$id]=@{attachmentId=$id}}
    Reject {Test-RsStationBuild $emptyRun} 'Explicit empty inventory accepted an unexpected attachment'
    foreach($version in @(0,$null)){
        & $module {param($Version)Reset-Mock;$script:api.attachmentVersion=$Version} $version
        $blocked=Join-Path $root ('assembly-old-api-'+[guid]::NewGuid().ToString('N'));New-RsStationBuild $assemblyPath $blocked|Out-Null
        Reject {Invoke-RsStationBuild $blocked} 'Old DLL accepted attachment build'
        Assert ((& $module {$script:api.posts}) -eq 0) 'Attachment capability failure occurred after POST'
    }
    & $module {Reset-Mock;$script:api.lost=$true;$script:api.lostRoute='/api/attachments'}
    $run=Join-Path $root 'assembly-recovery';New-RsStationBuild $assemblyPath $run|Out-Null
    Reject {Invoke-RsStationBuild $run} 'Attachment completion loss not surfaced'
    Assert ((& $module {$script:api.posts}) -eq 7) 'Wrong assembly interruption point'
    $resumed=Invoke-RsStationBuild $run
    Assert ($resumed.verified -and (& $module {$script:api.posts}) -eq 9 -and (& $module {$script:api.lookups}) -eq 7) 'Attachment resume duplicated an operation'
    foreach($mode in @('failed','bad-offset')){
        & $module {param($Mode)Reset-Mock;if($Mode -eq 'failed'){$script:api.failRoute='/api/attachments'}else{$script:api.badAttachment='offset'}} $mode
        $run=Join-Path $root ('assembly-'+$mode);New-RsStationBuild $assemblyPath $run|Out-Null
        Reject {Invoke-RsStationBuild $run} 'Invalid attachment build was saved as successful'
        $posts=& $module {$script:api.posts}
        Reject {Invoke-RsStationBuild $run} 'Invalid attachment build resumed into success'
        Assert ((& $module {$script:api.posts}) -eq $posts -and !(Test-Path -LiteralPath (Join-Path $run 'result.json'))) 'Failed attachment build issued another POST or wrote success'
    }
    foreach($mode in @('null','unknown','case','non-part','self','second-parent','cycle','duplicate-key','mode','unknown-field')){
        $bad=$assembly|ConvertTo-Json -Depth 20|ConvertFrom-Json -AsHashtable
        switch($mode){
            null {$bad.attachments=$null}
            unknown {$bad.attachments[0].parent='missing'}
            case {$bad.attachments[0].parent='A'}
            non-part {$bad.objects[0].kind='frame';$bad.objects[0].Remove('size')}
            self {$bad.attachments[0].child='a'}
            second-parent {$bad.attachments[1].child='b'}
            cycle {$bad.attachments+=@(@{key='ca';parent='c';child='a';mode='keepWorld'})}
            duplicate-key {$bad.attachments[1].key='AB'}
            mode {$bad.attachments[0].mode='mount'}
            unknown-field {$bad.attachments[0].offset=@(0,0,0)}
        }
        $badPath=Write-Spec $bad ('assembly-invalid-'+$mode)
        Reject {New-RsStationBuild $badPath (Join-Path $root ('assembly-rejected-'+$mode))} "Invalid assembly specification accepted: $mode"
    }

    $valid=Get-Content -Raw -LiteralPath $path
    foreach($bad in @(
        $valid.Replace('"version": 1','"version": 1, "version": 1'),
        $valid.Replace('"angles": "rad"','"angles": "deg"'),
        $valid.Replace('"key": "block"','"key": "fixture"'),
        $valid.Replace('"key": "block"','"key": "station"'),
        $valid.Replace('"frame": "fixture"','"frame": "futureFrame"'),
        $valid.Replace('"input.sat"','"../input.sat"'),
        $valid.Replace('"scaleFactor": 1','"scaleFactor": "1"'),
        $valid.Replace('"name": "StaticTest"','"name": "StaticTest", "typo": true')
    )){
        $badPath=Join-Path $root 'bad.json';[IO.File]::WriteAllText($badPath,$bad)
        Reject {New-RsStationBuild $badPath (Join-Path $root ('bad-'+[guid]::NewGuid().ToString('N')))} 'Malformed specification accepted'
    }
    & $module {
        # Literal bounds from the independent live report, radius 0.025 m.
        $sphere=@{key='observedSphere';kind='sphere';radius=.025}
        $ideal=@{min=@(-.025,-.025,-.025);max=@(.025,.025,.025)}
        $observed=@{min=@(-.02491461181640625,-.024829515457153322,-.025);max=@(.02491461181640625,.024829515457153322,.025)}
        $primitive=New-MockPrimitive 'sphere' .025
        Assert-RsBuildLocalBounds $sphere $observed $ideal $primitive
        # A graphical under-approximation is not a radius measurement. Correct
        # CAD dimensions allow it; wrong CAD dimensions below must still fail.
        Assert-RsBuildLocalBounds $sphere @{min=@(-.02,-.025,-.025);max=@(.02,.025,.025)} $ideal $primitive
        foreach($bad in @(
            @{min=@(-.0251,-.025,-.025);max=@(.0251,.025,.025)}, # oversized
            @{min=@(.01,-.025,-.025);max=@(-.01,.025,.025)}, # reversed
            @{min=@(0,-.025,-.025);max=@(0,.025,.025)}, # collapsed radial extent
            @{min=@([double]::NaN,-.025,-.025);max=@(.025,.025,.025)}
        )){
            $rejected=$false;try{Assert-RsBuildLocalBounds $sphere $bad $ideal $primitive}catch{$rejected=$true}
            if(!$rejected){throw 'Invalid sphere dimensions accepted'}
        }
        foreach($mode in @('missing','unavailable','wrong-kind','wrong-radius','unused-component','missing-size','nonfinite','boolean','negative','wrong-source','wrong-unit','body-offset','multiple-bodies')){
            $bad=New-MockPrimitive 'sphere' .025
            switch($mode){
                missing {$bad=$null}
                unavailable {$bad.available=$false}
                wrong-kind {$bad.kind='Unknown'}
                wrong-radius {$bad.size[0]*=.9}
                unused-component {$bad.size[1]=.025}
                missing-size {$bad.Remove('size')}
                nonfinite {$bad.size[0]=[double]::NaN}
                boolean {$bad.size[0]=$true}
                negative {$bad.size[0]=-.025}
                wrong-source {$bad.dimensionSource='RequestedDimensions'}
                wrong-unit {$bad.units.size='mm'}
                body-offset {$bad.pose.translation[0]=.001}
                multiple-bodies {$bad.bodyCount=2}
            }
            $rejected=$false;try{Assert-RsBuildLocalBounds $sphere $observed $ideal $bad}catch{$rejected=$true}
            if(!$rejected){throw "Invalid CAD primitive properties accepted: $mode"}
        }
        $cylinder=@{key='cylinder';kind='cylinder';radius=.025;height=.05}
        $ideal=@{min=@(-.025,-.025,0);max=@(.025,.025,.05)}
        $primitive=New-MockPrimitive 'cylinder' .025 .05
        Assert-RsBuildLocalBounds $cylinder @{min=@(-.0249,-.0249,0);max=@(.0249,.0249,.05)} $ideal $primitive
        foreach($component in @(0,1,2)){
            $bad=New-MockPrimitive 'cylinder' .025 .05
            $bad.size[$component]*=.9
            $rejected=$false;try{Assert-RsBuildLocalBounds $cylinder @{min=@(-.0249,-.0249,0);max=@(.0249,.0249,.05)} $ideal $bad}catch{$rejected=$true}
            if(!$rejected){throw 'Wrong cylinder CAD radius/height accepted with unchanged graphical bounds'}
        }
        $rejected=$false;try{Assert-RsBuildLocalBounds $cylinder @{min=@(-.0249,-.0249,0);max=@(.0249,.0249,.0499)} $ideal $primitive}catch{$rejected=$true}
        if(!$rejected){throw 'Wrong cylinder height accepted'}
        # Reported SupportA AABB/Volume: Volume is deliberately not a dimension
        # criterion. PrimitiveSize is synthetic here and still needs native proof.
        $support=@{key='supportA';kind='cylinder';radius=.035;height=.25}
        $primitive=New-MockPrimitive 'cylinder' .035 .25
        $primitive.volume=0.0009620837430537751
        Assert-RsBuildLocalBounds $support @{min=@(-.035,-.034468273162841796,0);max=@(.035,.034468273162841796,.25)} @{min=@(-.035,-.035,0);max=@(.035,.035,.25)} $primitive
        $tiny=@{key='tiny';kind='sphere';radius=1e-10}
        $bad=New-MockPrimitive 'sphere' 2e-10
        $rejected=$false;try{Assert-RsBuildPrimitiveGeometry $tiny $bad}catch{$rejected=$true}
        if(!$rejected){throw 'Wrong tiny radius accepted by an absolute tolerance floor'}
        # A nonplanar independent composition: Rz(90) followed by Ry(90).
        $p=Get-RsBuildTransform @{translation=@(1,2,3);rotation=@(0,0,([Math]::PI/2))}
        $l=Get-RsBuildTransform @{translation=@(1,2,3);rotation=@(0,([Math]::PI/2),0)}
        $t=Join-RsBuildTransform $p $l
        Assert-RsBuildClose $t.t @(-1,3,6)
        Assert-RsBuildClose $t.r @(0,-1,0,0,0,1,-1,0,0)
    }
    'Passed station builder: existing plans, static attachment planning/capability/offsets/exact inventory, same-ID recovery and job-free VerifyOnly; transforms, host/assets and candidate curved checks. HTTP/model outcomes are mocked; builder attachment orchestration still needs native acceptance.'
} finally {
    Remove-Module $module
    $temp=[IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')+'\'
    if([IO.Path]::GetFullPath($root).StartsWith($temp,[StringComparison]::OrdinalIgnoreCase) -and [IO.Path]::GetFileName($root).StartsWith('rs-builder-')){Remove-Item -LiteralPath $root -Recurse -Force}
}
