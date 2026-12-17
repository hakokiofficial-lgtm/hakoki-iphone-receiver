# HAKOKI iPhone Receiver

The iPhone / iPad screen-mirroring receiver used by **HAKOKI Connect** on Windows.
This repository holds the complete corresponding source for that component, as required by the GNU GPL v3.

這是 HAKOKI Connect（Windows）用來接收 iPhone／iPad 畫面的元件。依 GPL v3 授權，這裡公開它完整的對應原始碼。HAKOKI 其他程式是獨立的程式，不在這裡。

## What is here

| Path | What it is |
|---|---|
| `uxplay/` | [UxPlay](https://github.com/FDH2/UxPlay) 1.74 at commit `d9e4269a9b1c7597ae53046e62ab97f70fdc97b1`, **with HAKOKI's changes already applied**. This is the exact tree that is compiled into `uxplay.exe`. |
| `hakoki-changes.patch` | The same changes as a diff against the pristine upstream commit (5 files). |
| `build/patch_receiver.py` | The script that applies those changes to a fresh upstream checkout. |
| `build/PREPARE-MIRROR.ps1` | The build script: checks out the pinned commit, applies the patch, builds with MSYS2 UCRT64, and collects the runtime files. |
| `viewer/MirrorView.cs`, `viewer/ConnectPointer.cs` | The Windows viewer window that displays the frames produced by the receiver (shared-memory frame buffers, see `uxplay/renderers/viewer_sink.h`) and the optional Bluetooth pointer for controlling the iPhone. Released here under the GPL v3 as well. |
| `pkglist.md` | Every MSYS2 package (GStreamer, FFmpeg/libav, OpenSSL, libplist, …) present in the build environment, with the exact version and a link to its source archive. The Windows runtime DLLs shipped with the receiver come from these packages. |

### HAKOKI's changes, in short
- `lib/mdnsd/mdnsd.c`: use the network adapter the user picked (`HAKOKI_AIRPLAY_IPV4`) on PCs with several adapters; Windows multicast options use `DWORD`; optional diagnostics (`HAKOKI_DIAG`).
- `lib/CMakeLists.txt`: link Winsock 2 only.
- `renderers/video_renderer.c`, `renderers/viewer_sink.h`: hand decoded frames to the local viewer window through shared memory.
- `uxplay.cpp`: stop cleanly when HAKOKI Connect signals a named Windows event (`HAKOKI_STOP`), and tell the viewer when the stream ends.

## Build

Requirements: Windows 10/11 x64, Git, Python 3, [MSYS2](https://www.msys2.org/) with the UCRT64 packages
`cmake gcc ninja pkgconf libplist openssl gstreamer gst-plugins-base gst-plugins-good gst-plugins-bad gst-libav`
(prefix `mingw-w64-ucrt-x86_64-`).

```powershell
# from a folder that contains msys64\ and a clone of FDH2/UxPlay checked out at d9e4269 in .\uxplay
./build/PREPARE-MIRROR.ps1 -BuildRoot <that folder>
```

Or build `uxplay/` directly in an MSYS2 UCRT64 shell:

```sh
cmake -G Ninja -S uxplay -B out -DNO_MARCH_NATIVE=ON -DCMAKE_BUILD_TYPE=Release
cmake --build out
```

The viewer is built with the .NET Framework 4 compiler that ships with Windows:

```powershell
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$winmd = (Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\UnionMetadata\10.*\Windows.winmd" | Sort-Object FullName | Select-Object -Last 1).FullName
& "$fw\csc.exe" /nologo /optimize+ "/reference:$fw\System.Runtime.dll" "/reference:$fw\System.Runtime.WindowsRuntime.dll" "/reference:$fw\System.Runtime.InteropServices.WindowsRuntime.dll" "/reference:$winmd" /out:ConnectPointer.exe viewer\ConnectPointer.cs viewer\MirrorView.cs
```

## License

GNU General Public License v3.0 — see [LICENSE](LICENSE). UxPlay and its included libraries keep their own copyright notices (see the files under `uxplay/`).
The third-party runtime libraries listed in `pkglist.md` are under their own licenses; their source archives are linked there.

If a link in `pkglist.md` stops working, write to **support@hakoki.com** and we will send you the corresponding source for any binary we distributed (this offer is valid for at least three years after we last distributed that binary).

AirPlay and iPhone are trademarks of Apple Inc. This project is not affiliated with or endorsed by Apple.
