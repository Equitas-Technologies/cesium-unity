# Developer Setup {#developer-setup}

This is a summary of the setup and workflows for developers who want to modify the Cesium for Unity plugin. If you just want to use Cesium for Unity in your own applications, see the main [README](../README.md).
<!--! [TOC] -->

## 🖥️ Building Cesium for Unity

### Prerequisites

* CMake v3.18 or later (the latest version is recommended)
* [.NET SDK 10](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) matching [global.json](../global.json)
* If you're using Visual Studio, you need Visual Studio 2022.
* No matter what compiler you're using, it needs to have solid support for C++20.
* Unity 2022.3+ (the latest version of the Unity 2022.3 LTS release is recommended)
* On Windows, support for long file paths must be enabled, or you are likely to see build errors. See [Maximum Path Length Limitation](https://learn.microsoft.com/en-us/windows/win32/fileio/maximum-file-path-limitation?tabs=registry#enable-long-paths-in-windows-10-version-1607-and-later).
* For best JPEG-decoding performance, you must have [nasm](https://www.nasm.us/) installed so that CMake can find it. Everything will work fine without it, just slower.

Unity must be able to find the .NET SDK when building from source. Set `DOTNET_ROOT` or add `dotnet` to the Editor process's PATH. Projects using the released package do not need this SDK.

To make sure things are set up correctly, open a command-prompt (PowerShell is a good choice on Windows) and run:

* `dotnet --version` and verify that it matches the SDK feature band in `global.json` from the package directory
* `cmake --version` and verify that it reports 3.18 or later

### Setting up the development environment

Clone the [`cesium-unity-samples`](https://github.com/CesiumGS/cesium-unity-samples) (game) project anywhere you like:

```
git clone --recurse-submodules git@github.com:CesiumGS/cesium-unity-samples.git
```

Then, clone the `cesium-unity` (plugin) project to a folder named `com.cesium.unity` inside its `Packages` folder:

```
cd cesium-unity-samples/Packages
git clone --recurse-submodules git@github.com:CesiumGS/cesium-unity.git com.cesium.unity
```

Be sure to also clone the submodules. If you forgot the `--recurse-submodules` option when you cloned, run `git submodule update --init --recursive` inside the `com.cesium.unity` folder.

## Reinterop {#reinterop-guide}

The Reinterop Roslyn analyzer generates C# wrappers and records which members the C++ bridge needs. After script compilation, Unity invokes the [standalone native generator](../ReinteropGenerate~/README.md) on the compiled assembly and its references. It checks the ABI before publishing the C++ bindings.

To build Reinterop and publish it next to `CesiumForUnity.asmdef`, run the following from the `Packages/com.cesium.unity` directory. Unity runs the analyzer only on `CesiumForUnity` and the assemblies that reference it, not on every assembly in the project:

```
dotnet publish Reinterop~ -o Source
```

This should be repeated if you modify Reinterop, or if you pull new changes that modify it.

For more details, see the [Reinterop README](../Reinterop~/README.md).

> [!IMPORTANT] 
> A common mistake is to open Unity before doing this step, which will cause Unity to delete the `Source/Reinterop.dll.meta` file because the `Reinterop.dll` file does not yet exist. Then, even after you publish `Reinterop.dll`, the `Reinterop.dll.meta` that Unity creates will be missing important information, and you'll get errors when Unity attemps to compile Cesium for Unity. If this happens to you, executing `git restore Source/Reinterop.dll.meta` should fix it. Checkouts from before the analyzer moved may still have `Reinterop.dll`, `Reinterop.pdb` and `Reinterop.deps.json` at the package root. Delete them, or Unity imports that copy as a plug-in for every assembly.

## Build for the Editor

To start the Cesium for Unity build process, open the `cesium-unity-samples` project in the Unity Editor. Unity will automatically compile the Cesium for Unity C# source code, then generate the Editor bindings after scripts reload.

At this point, you can open the sample scene and you will see GameObjects with Cesium3DTileset and other Cesium behaviors attached to them. However, the Cesium functionality will not actually work yet. Instead, you'll see errors like this in the console:

```
DllNotFoundException: CesiumForUnityNative assembly:<unknown assembly> type:<unknown type> member:(null)
NotImplementedException: The native implementation is missing so OnValidate cannot be invoked.
```

This is because the C++ code has not yet been compiled. To compile the C++ code for use by the Editor, run:

```
cd cesium-unity-samples/Packages/com.cesium.unity/native~
cmake -B build -S . -DCMAKE_BUILD_TYPE=Debug
cmake --build build -j14 --target install --config Debug
```

The `-j14` tells CMake to build using 14 threads. A higher or lower number may be more suitable for your system.

To build a release build, use these commands instead:

```
cd cesium-unity-samples/Packages/com.cesium.unity/native~
cmake -B build -S . -DCMAKE_BUILD_TYPE=RelWithDebInfo
cmake --build build -j14 --target install --config RelWithDebInfo
```

Once this build/install completes, Cesium for Unity should work the next time Unity loads Cesium for Unity. You can get it to do so by either restarting the Editor, or by making a small change to any Cesium for Unity script (.cs) file in `Packages/com.cesium.unity/Runtime`.

> [!NOTE]
> If you receive compilation errors such as, 
> ```
> IonTokenTroubleshootingWindowImpl.h:3:10: fatal error: 'DotNet/System/String.h' file not found
> ```
> Check for `native~/generated-Editor/src/initializeReinterop.cpp` and `native~/generated-Editor/include/DotNet`. Look for “Generated Reinterop bindings” in the Unity log. If generation failed, correct the reported error and recompile the scripts or [run the tool manually](../ReinteropGenerate~/README.md).

## Building and Running Games

When you build and run a standalone game (i.e. with File -> Build Settings... or File -> Build and Run in the Unity Editor), Unity will automatically compile Cesium for Unity for the target platform. Before CMake runs, the post-compilation hook generates C++ bindings from the player assembly once for all CPU architectures of that target. This can take a few minutes, and during that time Unity's progress bar will display a message stating the location of the build log file.

For source builds, **Project Settings → Cesium Native Player** selects the
native player profile. Set `CESIUM_NATIVE_PROFILE=Speed` or
`CESIUM_NATIVE_PROFILE=Size` to override the project setting in CI.

| Profile | Development player | Other players |
|---|---|---|
| Existing (default) | Debug | Release |
| Speed | RelWithDebInfo | Release |
| Size | RelWithDebInfo | MinSizeRel |
| Debug | Debug | not allowed |

Players that aren't Development builds are always optimized (`-O3` or `-Os`;
`/O2` or `/O1` with MSVC) and carry no debug symbols. They also leave out the
Unity Profiler markers (`CESIUM_UNITY_PROFILER=OFF`). The Editor and
Development players include the markers, which show Cesium's work in the
**Cesium** category of the Profiler.

To see every call from the native plugin into C#, configure the Editor build
with `-DCESIUM_UNITY_TRACE_INTEROP=ON`. Each call then gets its own marker,
named after the C# member, such as `C# UnityEngine::Material::SetFloat`. A
flight over a photorealistic city makes about 500 such calls per frame, which
adds about 15 µs per frame while the Profiler records. The marker adds about
30 ns to each call, so calls shorter than about 0.2 µs look slower than they
are. The option is off by default.

macOS player builds and the package builder target macOS 11.0 (Big Sur) for
both slices, because Xcode 27 no longer builds for Catalina. Set
`CESIUM_MACOS_DEPLOYMENT_TARGET` to a newer version before launching Unity or
the package builder to raise it. For a direct CMake build on Intel, pass
`-DCMAKE_OSX_DEPLOYMENT_TARGET=11.0` to the macOS configure command.
Intel dependencies for this target use a separate vcpkg triplet.

You can view build progress on Windows using the following PowerShell command:

```
cd cesium-unity-samples/Packages/com.cesium.unity
Get-Content -Path native~/build-Standalone-*/build.log -Wait
```

For a specific architecture and profile, use the exact build log path in the progress window.

Or on Linux or macOS:

```
cd cesium-unity-samples/Packages/com.cesium.unity
tail -f native~/build-Standalone-*/build.log
```

If the log indicates that CMake cannot be found, make sure it is installed and in your path. Restarting Unity to pick up path changes may help. If all else fails, change `"cmake"` in `CompileCesiumForUnityNative.cs` to the full path of your CMake executable.

## Running the Samples

The cesium-unity-samples project has several scenes that help you to quickly get running with Cesium for Unity. Go to `File -> Open Scene`, navigate to the `Scenes` directory, and select one of the sample scenes.

## Packaging Cesium for Unity

To create a release package of Cesium for Unity, suitable to be installed with the Unity Package Manager, do the following (adjust the Unity path for your system):

```
$ENV:UNITY="C:\Program Files\Unity\Hub\Editor\2022.3.41f1\Editor\Unity.exe"
mkdir -p c:\cesium\CesiumForUnityBuildProject\Packages
cd c:\cesium\CesiumForUnityBuildProject\Packages
git clone --recurse-submodules git@github.com:CesiumGS/cesium-unity.git com.cesium.unity
cd com.cesium.unity
dotnet publish Reinterop~ -o Source
dotnet run --project Build~
```

On success, the built .tar.gz package is found in the root directory of the project (e.g. `c:\cesium\CesiumForUnityBuildProject`).

## Running Tests

In the Unity Editor, go to Window -> General -> Test Runner. Switch to the "Play Mode" tests and click "Run All".

You can also run the Cesium for Unity tests when the plugin is installed from the Package Manager. In this case, the tests won't show up in the Test Runner by default, though. To make them appear, edit the project's `Packages/manifest.json` file and add the following property to the JSON:

```
"testables": ["com.cesium.unity"]
```


## Building the visionOS player plug-ins {#building-visionos}

For visionOS builds, use Unity 6 with the visionOS Build Support module,
Apple silicon, Xcode 27.2 with both visionOS SDKs installed, and CMake 3.28 or
newer. Build or obtain the macOS editor plug-in for the same Cesium revision
first, using the macOS toolchain. Xcode 27.2 is for the visionOS player
builds and is not used to build the macOS 10.15 editor plug-in. Select Xcode
in the shell before launching the visionOS packager:

```bash
export DEVELOPER_DIR=/Applications/Xcode.app/Contents/Developer
xcrun --sdk xros --show-sdk-version
xcrun --sdk xrsimulator --show-sdk-version
dotnet run --project Build~ package --unity-version 6000.6.11f1 --platform visionOS
```

The `visionOS` packaging option exports and links both the Device and
Simulator configurations. It includes separate ARM64 native archives under
`Plugins/VisionOS/xros` and `Plugins/VisionOS/xrsimulator`. Unity selects the
matching archives from the Player Settings SDK selection. Do not reuse iOS
libraries for either SDK.

## Packages for more than one Editor {#combining-packages}

A package carries generated Reinterop bindings in place of the generator, and
each slice of them is guarded for the Editor or player it was built for.
`--platform Editor` produces only the Editor of the machine that runs it:
bindings guarded by `UNITY_EDITOR_OSX` and `libCesiumForUnityNative.dylib` on
macOS, `UNITY_EDITOR_WIN` and `CesiumForUnityNative.dll` on Windows. A package
built only on a Mac therefore fails to compile in the Windows Editor, with
hundreds of missing-type errors.

To support another Editor, build its package on that OS from the same commit,
then merge the packages. The first package is the base: its files win, and the
other packages add their own files and append their generated bindings.

```bash
dotnet run --project Build~ combine-packages \
  --output com.cesium.unity-combined.tgz \
  --editor macOS --editor Windows --player visionOS \
  com.cesium.unity-macos-visionos.tgz com.cesium.unity-windows-editor.tgz
```

The `--editor` and `--player` options name what the result must support.
`combine-packages` refuses to merge packages that both contain the same Editor
or player, and writes a `.meta` file for an Editor native library that lacks
one. It then checks the merged package before writing it: every requested
Editor and player must have its generated bindings and a native library with a
`.meta` file, and the Editors' bindings must match, which they only do when the
packages were built from the same commit. To check a package you already have, including one embedded
in a project's `Packages` folder, use:

```bash
dotnet run --project Build~ verify-package path/to/com.cesium.unity \
  --editor macOS --editor Windows --player visionOS
```

`package` runs the same check on its own output, and CI runs it on the
combined package for every Editor and player.
