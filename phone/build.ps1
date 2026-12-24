# Builds PipPhone.apk. Add -Install to put it on the phone connected over USB.
param([switch]$Install)
$ErrorActionPreference = 'Continue'
Set-Location $PSScriptRoot
$sdk = "$env:LOCALAPPDATA\Android\Sdk"
$bt = (Get-ChildItem "$sdk\build-tools" | Sort-Object Name | Select-Object -Last 1).FullName
$jar = (Get-ChildItem "$sdk\platforms\*\android.jar" | Select-Object -Last 1).FullName
$bin = "$((Get-ChildItem "$sdk\ndk" | Select-Object -Last 1).FullName)\toolchains\llvm\prebuilt\windows-x86_64\bin"
function Step($name) { if ($LASTEXITCODE) { throw "$name failed" } }

# clang.exe directly: the NDK's .cmd wrapper breaks on quoted linker arguments
$env:CARGO_TARGET_ARMV7_LINUX_ANDROIDEABI_LINKER = "$bin\clang.exe"
$env:CARGO_TARGET_ARMV7_LINUX_ANDROIDEABI_RUSTFLAGS = '-Clink-arg=--target=armv7a-linux-androideabi21'
$env:CC_armv7_linux_androideabi = "$bin\armv7a-linux-androideabi21-clang.cmd"
$env:AR_armv7_linux_androideabi = "$bin\llvm-ar.exe"
cargo build --release --target armv7-linux-androideabi; Step cargo

$o = "$PSScriptRoot\target\apk"
if (Test-Path $o) { Remove-Item $o -Recurse -Force }
New-Item -ItemType Directory "$o\classes", "$o\lib\armeabi-v7a" | Out-Null
$td = (cargo metadata --format-version 1 --no-deps | ConvertFrom-Json).target_directory
Copy-Item "$td\armv7-linux-androideabi\release\libpip.so" "$o\lib\armeabi-v7a\"
javac -nowarn --release 8 -classpath $jar -d "$o\classes" (Get-ChildItem java -Recurse -Filter *.java).FullName; Step javac
& "$bt\d8.bat" --release --min-api 21 --lib $jar --output $o (Get-ChildItem "$o\classes" -Recurse -Filter *.class).FullName; Step d8
& "$bt\aapt2.exe" compile --dir res -o "$o\res.zip"; Step aapt2
& "$bt\aapt2.exe" link --manifest AndroidManifest.xml -I $jar -o "$o\base.apk" "$o\res.zip"; Step aapt2
Push-Location $o
& "$bt\aapt.exe" add base.apk classes.dex lib/armeabi-v7a/libpip.so | Out-Null; Step aapt
Pop-Location
& "$bt\zipalign.exe" -f 4 "$o\base.apk" "$o\aligned.apk"; Step zipalign
# A local signing key, made once. Losing it only means reinstalling the app.
$ks = "$PSScriptRoot\debug.keystore"
if (-not (Test-Path $ks)) {
  $jh = ((java -XshowSettings:properties -version 2>&1 | Select-String 'java.home') -split '= ')[1].Trim()
  & "$jh\bin\keytool.exe" -genkeypair -keystore $ks -storepass android -alias pip -keyalg RSA -keysize 2048 -validity 10000 -dname "CN=PipPhone"
}
& "$bt\apksigner.bat" sign --ks $ks --ks-pass pass:android --min-sdk-version 21 --out PipPhone.apk "$o\aligned.apk"; Step apksigner
"Built PipPhone.apk ($([math]::Round((Get-Item PipPhone.apk).Length/1KB)) KB)"
if ($Install) { & "$sdk\platform-tools\adb.exe" -d install -r PipPhone.apk; Step install }
