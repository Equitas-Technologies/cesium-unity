# Generate native Reinterop bindings

In source checkouts, Unity runs this tool after Editor script reloads that change bridge inputs. Unity builds the tool into `ReinteropGenerate~/bin/editor` and starts it with `dotnet exec`. It rebuilds only when the generator sources, `global.json` or the `dotnet` host change. During play, it defers the check until returning to Edit Mode. The session cache tracks the compiled assembly contents, reference and generator file paths, sizes and modification times, and the last successful publication. Explicit Editor builds always run generation.

Each player build runs generation before computing its native build key. Unity passes the generation digest to CMake for every architecture. If another project replaces the bindings before configuration, retry the Unity player build once publication has finished. Released packages contain the managed wrappers and compiled plug-ins. They require no generator.

For a manual build, use the SDK pinned in `global.json`. Compile with the matching Reinterop analyzer first. Save the compiler reference paths for that target in a text file, one absolute DLL path per line without quotes or compiler switches. Include framework references and project dependencies. Use the unstripped assembly from that same compilation.

```sh
dotnet run --project ReinteropGenerate~ -c Release -- \
  path/to/CesiumForUnity.dll --references references.txt \
  --output native~/generated-Editor
```

You can repeat `--reference path/to/dependency.dll` to specify individual references. Keep each target in its own output directory.

The analyzer embeds a versioned selection of types, members, accessors and configuration in `Reinterop.NativePlan.V1`. The tool reads metadata without executing the assembly, resolves those selections, and reconstructs the ABI using the shared lowering rules. It compares the fingerprint and slot count with the compiled initializer before publishing any files. Missing selections, incompatible inputs and publication failures produce a nonzero exit code. Resolve the reported error and rerun generation before building C++. The next successful publication recovers any pending transaction.

For a detailed comparison of managed and native contracts, see the [inspector](../ReinteropInspect~/README.md).

## Concurrent native builds

CMake copies only the headers and sources listed in the published `reinterop-inventory.txt` into a content-addressed directory under `<build>/reinterop`. Each native build reads a single snapshot. A publication during compilation takes effect on the next build. The generator changes `.reinterop-generation` before replacing any files, so configuration can detect a publication that starts and finishes during the copy. The build also compares the live generation with the one selected during configuration. If configuration reports a concurrent change or the build reports a stale snapshot, rerun CMake configuration after generation finishes, then build again. Keep older snapshots until all builds using the build tree have stopped. Removing the build directory also removes those snapshots.
