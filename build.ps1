param([string]$Test,[switch]$Release)
$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
$src='src'
$csc="$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$binary='DownloadsOrganizer.exe'
$files=@(Get-ChildItem "$src\*.cs" -Exclude Installer.cs | ForEach-Object FullName)
$opts=@('/nologo','/optimize+','/platform:anycpu','/r:Microsoft.VisualBasic.dll','/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:Microsoft.CSharp.dll','/codepage:65001','/warnaserror')
$ico='base\icons\Documents.ico'
if($Test){
 & $csc @opts "/main:$Test" "/out:tests\$Test.exe" "/win32icon:$ico" @files "tests\$Test.cs"
 if($LASTEXITCODE){throw 'test build'}
 Copy-Item "base\$binary.config" "tests\$Test.exe.config"
 exit
}
& $csc @opts '/target:winexe' "/out:$binary" "/win32icon:$ico" @files
if($LASTEXITCODE){throw 'app build'}
Copy-Item "base\$binary.config" "$binary.config"
if($Release){
 New-Item -ItemType Directory -Force -Path pack | Out-Null
 $resources=@("/resource:$binary,Payload0","/resource:$binary.config,Payload1")
 $i=2
 foreach($item in @("Documents","Images","Audio","Videos","Archives","Other","Folders","Folders-fit")){
    $resources+="/resource:base\icons\$item.ico,Payload$i";$i++
 }
 & $csc @opts '/target:winexe' '/out:pack\Setup.exe' "/win32icon:$ico" @resources src\Installer.cs src\SessionStop.cs
 if($LASTEXITCODE){throw 'installer build'}
}

