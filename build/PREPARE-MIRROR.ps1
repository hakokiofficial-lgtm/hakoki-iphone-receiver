[CmdletBinding()]
param(
    [string]$BuildRoot = 'E:\tools\.test-runtime\connect-receiver'
)
# Local development only. See the licensing notes before redistributing the runtime.
$ErrorActionPreference = 'Stop'
$base = (Resolve-Path -LiteralPath $BuildRoot).Path
$prefix = Join-Path $base 'msys64\ucrt64'
$dest = Join-Path $PSScriptRoot 'dist\mirror'
$air = Join-Path $dest 'airplay'
$expected = 'd9e4269a9b1c7597ae53046e62ab97f70fdc97b1'
if ((git -C "$base\uxplay" rev-parse HEAD) -ne $expected) { throw 'Use the documented UxPlay source revision.' }
if (git -C "$base\uxplay" status --porcelain --untracked-files=no) { throw 'Unexpected changes to UxPlay.' }
$sourceTree = Join-Path $base 'uxplay-hakoki'
New-Item -Path $sourceTree -ItemType Directory -Force | Out-Null
$gitPrefix = $sourceTree.Replace('\','/') + '/'
git -C "$base\uxplay" checkout-index --all --force "--prefix=$gitPrefix"
if ($LASTEXITCODE) { throw 'Failed to prepare pinned UxPlay sources.' }
python "$PSScriptRoot\patch_receiver.py" $sourceTree
if ($LASTEXITCODE) { throw 'AirPlay adapter patch failed.' }
Push-Location -LiteralPath $base
try {
    $env:MSYSTEM='UCRT64'
    $env:CHERE_INVOKING='1'
    & "$base\msys64\usr\bin\bash.exe" -lc 'cmake -G Ninja -S uxplay-hakoki -B output-hakoki -DNO_MARCH_NATIVE=ON -DCMAKE_BUILD_TYPE=Release && cmake --build output-hakoki -j 6'
    if ($LASTEXITCODE) { throw 'Receiver compilation failed' }
} finally { Pop-Location }
foreach($d in @('bin','lib\gstreamer-1.0','libexec\gstreamer-1.0','share')){
    New-Item -Path (Join-Path $air $d) -ItemType Directory -Force | Out-Null
}
Copy-Item -LiteralPath "$base\output-hakoki\uxplay.exe" -Destination "$air\bin"
Copy-Item -LiteralPath "$base\uxplay\LICENSE" -Destination "$air\UxPlay-LICENSE.txt"
Copy-Item -Path "$prefix\bin\*.dll" -Destination "$air\bin"
Copy-Item -Path "$prefix\lib\gstreamer-1.0\*.dll" -Destination "$air\lib\gstreamer-1.0"
Copy-Item -LiteralPath "$prefix\libexec\gstreamer-1.0\gst-plugin-scanner.exe" -Destination "$air\libexec\gstreamer-1.0"
Copy-Item -LiteralPath "$prefix\share\licenses" -Destination "$air\share" -Recurse -Force
Copy-Item -Path "$prefix\bin\gst-inspect-1.0.exe","$prefix\bin\gst-launch-1.0.exe" -Destination "$air\bin"
$archive = Join-Path $dest 'scrcpy.zip'
if (!(Test-Path -LiteralPath $archive)) {
    Invoke-WebRequest -Uri 'https://github.com/Genymobile/scrcpy/releases/download/v5.1/scrcpy-win64-v5.1.zip' -OutFile $archive
}
if ((Get-FileHash -LiteralPath $archive).Hash -ne 'c605b06a5875f54dcceecc499dcee0eca0e3102ecfacf738660c12dbcbdc78d4') { throw 'scrcpy checksum mismatch' }
Expand-Archive -LiteralPath $archive -DestinationPath $dest -Force
& "$dest\scrcpy-win64-v5.1\scrcpy.exe" --version
if ($LASTEXITCODE) { throw 'scrcpy smoke test failed' }
& "$air\bin\uxplay.exe" -h | Select-Object -First 1
if ($LASTEXITCODE) { throw 'UxPlay smoke test failed' }
