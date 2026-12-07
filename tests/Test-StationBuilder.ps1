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
        @{key='robot';kind='robot';model='mock/model.rslib';pose=$world}
    )}
    $path=Write-Spec $spec 'valid'
    & $module {
        function script:Reset-Mock {
            $script:api=@{stationId=$null;file=$null;dirty=$false;objects=@{};jobs=@{};posts=0;lookups=0;failRoute=$null;missing=$false;lost=$false;catalog=$true;controllers=0;time=0;badGeometry=$false;hash=('A'*64)}
        }
        function script:Get-RsBuildSavedHash($Path){return $script:api.hash}
        function script:Get-RsBuildResource($Route,$TokenPath){
            $a=$script:api
            switch -CaseSensitive ($Route){
                '/api/status' {return @{stationId=$a.stationId;stationFile=$a.file;station='Mock';stationDirty=$a.dirty;mutationProtocolVersion=2;journalAvailable=$true}}
                '/api/projects' {return @{testStationDirectory='C:\MockTestStations';simulationState='Ready';simulationTimeMilliseconds=$a.time;projects=@(if($a.stationId){@{stationId=$a.stationId;projectFile=$a.file;isActive=$true;readOnly=$false;controllerCount=$a.controllers;transientObjectCount=0}})}}
                '/api/simulation' {return @{stationId=$a.stationId;state='Ready';timeMilliseconds=$a.time}}
                '/api/controllers' {return @{stationId=$a.stationId;controllers=@(if($a.controllers){@{controllerId='must-not-start'}})}}
                '/api/library/robots' {return @{models=@(if($a.catalog){@{model='mock/model.rslib'}})}}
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
                $a.stationId='{11111111-1111-1111-1111-111111111111}';$a.file='C:\MockTestStations\new\API_Core_Test_new.rsstn'
                $result=@{stationId=$a.stationId;stationFile=$a.file}
            } elseif($intent.route -ceq '/api/station/save-as'){
                $a.file='C:\MockTestStations\copy\API_Core_Test_StaticTest.rsstn'
                $result=@{stationId=$a.stationId;stationFile=$a.file;saved=$true}
            } elseif($intent.route -ceq '/api/station/save'){
                $a.dirty=$false;$result=@{stationId=$a.stationId;stationFile=$a.file;saved=$true;stationDirty=$false}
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
                elseif($intent.route -ceq '/api/robots'){$type='Mechanism';$name='MockRobot'}
                else {
                    $name=$b.name;$geometry=$true
                    switch -CaseSensitive ($name){
                        Block {$local=@{min=@(0,0,0);max=@(.1,.05,.02)};$wb=$local}
                        Post {$local=@{min=@(-.1,-.1,0);max=@(.1,.1,.2)};$wb=@{min=@(.9,-.1,0);max=@(1.1,.1,.2)}}
                        Ball {$local=@{min=@(-.05,-.05,-.05);max=@(.05,.05,.05)};$wb=@{min=@(1.95,-.05,-.05);max=@(2.05,.05,.05)}}
                        Cad {$local=@{min=@(0,0,0);max=@(.1,.05,.02)};$wb=@{min=@(2.95,0,0);max=@(3,.1,.02)}}
                        default {throw 'Unexpected mock object'}
                    }
                    $bounds=@{local=@{available=$true;min=$local.min;max=$local.max};world=@{available=$true;min=$wb.min;max=$wb.max}}
                }
                $a.objects[$id]=@{stationId=$a.stationId;stationFile=$a.file;objectId=$id;parentId=$a.stationId;name=$name;type=$type;
                    units=@{translation='m';angles='rad';bounds='m'};pose=@{world=$pose};hasGeometry=$geometry;bounds=$bounds}
                if($a.badGeometry -and $name -ceq 'Cad'){$a.objects[$id].bounds.local.max[0]=.2}
                $a.dirty=$true
                $result=@{stationId=$a.stationId;objectId=$id;frameId=$id}
            }
            $job=@{status=$(if($failed){'failed'}else{'done'});jobId=$intent.requestId;outcomeUncertain=$failed;result=$result}
            $a.jobs[$intent.requestId]=$job
            if($a.lost -and $intent.route -ceq '/api/parts/primitive'){$a.lost=$false;throw 'Simulated interruption after committed remote creation'}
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
    $posts=& $module {$script:api.posts}
    Assert ($posts -eq 10) 'Unexpected POST count'
    Remove-Item -LiteralPath $cad
    $verified=Invoke-RsStationBuild -RunDirectory $run -CadDirectory $root
    Assert ($verified.readOnly -and $verified.jobLookups -eq 0 -and (& $module {$script:api.posts}) -eq $posts) 'Completed build issued writes or needed CAD/job history'
    & $module {$script:api.hash='B'*64}
    Reject {Test-RsStationBuild -RunDirectory $run} 'Changed saved bytes accepted'
    & $module {$script:api.hash='A'*64}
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
    foreach($mode in @('catalog','hash','occupied','active-time')){
        & $module {Reset-Mock}
        if($mode -eq 'catalog'){& $module {$script:api.catalog=$false}}
        if($mode -eq 'hash'){[IO.File]::WriteAllText($cad,'wrong CAD')}
        if($mode -eq 'occupied'){& $module {$script:api.stationId='existing';$script:api.file='C:\Other.rsstn'}}
        if($mode -eq 'active-time'){& $module {$script:api.time=1}}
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
    $existing.station=@{mode='existing-empty';stationId='{11111111-1111-1111-1111-111111111111}';expectedStationFile='C:\MockTestStations\empty\API_Core_Test_empty.rsstn'}
    $existingPath=Write-Spec $existing 'existing'
    & $module {Reset-Mock;$script:api.stationId='{11111111-1111-1111-1111-111111111111}';$script:api.file='C:\MockTestStations\empty\API_Core_Test_empty.rsstn';$script:api.dirty=$true}
    $run=Join-Path $root 'dirty';New-RsStationBuild $existingPath $run|Out-Null
    Reject {Invoke-RsStationBuild -RunDirectory $run -CadDirectory $root} 'Dirty existing-empty station accepted'
    Assert ((& $module {$script:api.posts}) -eq 0) 'Dirty source mutated'
    & $module {$script:api.dirty=$false}
    $existingResult=Invoke-RsStationBuild -RunDirectory $run -CadDirectory $root
    Assert ($existingResult.verified -and (& $module {$script:api.posts}) -eq 9) 'Existing-empty build did not save to a separate file'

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
        # A nonplanar independent composition: Rz(90) followed by Ry(90).
        $p=Get-RsBuildTransform @{translation=@(1,2,3);rotation=@(0,0,([Math]::PI/2))}
        $l=Get-RsBuildTransform @{translation=@(1,2,3);rotation=@(0,([Math]::PI/2),0)}
        $t=Join-RsBuildTransform $p $l
        Assert-RsBuildClose $t.t @(-1,3,6)
        Assert-RsBuildClose $t.r @(0,-1,0,0,0,1,-1,0,0)
    }
    'Passed station builder: strict specification, independent transforms/bounds, all static kinds, aliases, save, same-ID recovery without duplicate POST, uncertain/missing stop, dependency/host preflight, read-only reinspection without CAD/jobs, concurrent-run lock.'
} finally {
    Remove-Module $module
    $temp=[IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')+'\'
    if([IO.Path]::GetFullPath($root).StartsWith($temp,[StringComparison]::OrdinalIgnoreCase) -and [IO.Path]::GetFileName($root).StartsWith('rs-builder-')){Remove-Item -LiteralPath $root -Recurse -Force}
}
