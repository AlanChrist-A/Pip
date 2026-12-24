# Compiles DeskPip and a test harness without starting Pip. Usage: build-check.ps1 [-Out DeskPip.new.exe]
param([string]$Out = "$env:TEMP\DeskPip.check.exe")
Set-Location $PSScriptRoot
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$gac = "$env:WINDIR\Microsoft.NET\assembly\GAC_MSIL"
function Find-Dll($n) { (Get-ChildItem "$gac\$n" -Recurse -Filter "$n.dll" | Select-Object -First 1).FullName }
$meta = "$env:WINDIR\System32\WinMetadata"
$refs = '/r:System.dll','/r:System.Drawing.dll','/r:System.Windows.Forms.dll','/r:System.Security.dll',"/r:$(Find-Dll System.Speech)",'/define:GSMTC;UIA',
  "/r:$meta\Windows.Media.winmd","/r:$meta\Windows.Foundation.winmd","/r:$(Find-Dll System.Runtime)","/r:$(Find-Dll UIAutomationClient)","/r:$(Find-Dll UIAutomationTypes)","/r:$(Find-Dll WindowsBase)"
& $csc /nologo /target:winexe /optimize+ /platform:anycpu "/out:$Out" /win32icon:pip.ico /win32manifest:app.manifest $refs src\*.cs
if ($LASTEXITCODE) { exit 1 }
$src = Get-ChildItem src\*.cs | Where-Object Name -ne 'Program.cs' | ForEach-Object FullName
$t = "$env:TEMP\deskpip-phonetests.exe"
& $csc /nologo "/out:$t" $refs /main:DeskPip.PhoneTests $src tests\PhoneTests.cs
if ($LASTEXITCODE) { exit 1 }
& $t; exit $LASTEXITCODE
