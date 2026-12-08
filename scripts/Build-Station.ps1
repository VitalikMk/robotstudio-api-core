#requires -Version 7.0
[CmdletBinding()]
param(
    [string]$SpecificationPath,
    [string]$CatalogPath,
    [Parameter(Mandatory)][string]$RunDirectory,
    [switch]$PrepareOnly,
    [switch]$VerifyOnly,
    [string]$TokenPath=(Join-Path $env:LOCALAPPDATA 'RobotStudioApiCore\token.txt'),
    [string]$CadDirectory=(Join-Path $env:LOCALAPPDATA 'RobotStudioApiCore\CadImports'),
    [ValidateRange(1,3600)][int]$TimeoutSec=120
)
$ErrorActionPreference='Stop'
Import-Module (Join-Path $PSScriptRoot 'StationBuilder.psm1') -Force
if($VerifyOnly -and ($PrepareOnly -or $SpecificationPath -or $CatalogPath)){throw 'VerifyOnly takes an existing RunDirectory only'}
if($CatalogPath -and !$SpecificationPath){throw 'CatalogPath is only used when preparing a new specification'}
if($SpecificationPath){New-RsStationBuild -SpecificationPath $SpecificationPath -RunDirectory $RunDirectory -CatalogPath $CatalogPath | Out-Null}
if($PrepareOnly){if(!$SpecificationPath){throw 'PrepareOnly requires SpecificationPath'}; return}
if($VerifyOnly){Test-RsStationBuild -RunDirectory $RunDirectory -TokenPath $TokenPath}
else {Invoke-RsStationBuild -RunDirectory $RunDirectory -TokenPath $TokenPath -CadDirectory $CadDirectory -TimeoutSec $TimeoutSec}
