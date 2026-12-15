# Inspect a Reinterop bridge

The inspector reads .NET PE metadata without loading the target or running its code. It uses the same ABI records and layout checks as the generator. It writes JSON to standard output and exits nonzero on inspection or comparison failure.

The [native generator](../ReinteropGenerate~/README.md) uses the selection metadata embedded in every source build. The optional detailed contract below is only needed for inspection.

## Inspect a normal build

Publish the analyzer from the repository root and let Unity recompile the scripts. Run the second command from the consuming project with the path to this inspector, or replace the example paths with absolute paths.

```sh
dotnet publish Reinterop~ -c Release -o Source
dotnet run --project ReinteropInspect~ -c Release -- \
  Library/ScriptAssemblies/CesiumForUnity.dll \
  --native Packages/com.cesium.unity/native~/generated-Editor > bridge.json
```

A normal report lists the assembly, v3 fingerprint, slot count, native implementation attributes, P/Invoke entries and callback delegate signatures. Use an unstripped managed DLL built with this generator. The optional `--native` check reads the generated `src/initializeReinterop.cpp`, rejects pending publication, and compares its fingerprint and slot count. It does not load or verify the linked plug-in.

## Compare the detailed contract

For a diagnostic compilation, add the scripting define `REINTEROP_EMIT_CONTRACT` to the assembly that runs Reinterop. With a C# compiler response file, pass `-define:REINTEROP_EMIT_CONTRACT` when compiling. The generator embeds a compressed contract in an initializer constant. Ordinary builds omit this payload.

Pass one `--reference` per assembly that defines a direct layout. Use the same target and SDK as the input DLL. A missing dependency is reported by assembly name.

```sh
dotnet run --project ReinteropInspect~ -c Release -- \
  "$MANAGED_DLL" --native "$GENERATED_DIR" \
  --reference "$SCRIPT_ASSEMBLIES/Unity.Mathematics.dll" \
  --reference "$SCRIPT_ASSEMBLIES/Unity.Collections.dll" \
  --reference "$UNITY_MANAGED/UnityEngine.CoreModule.dll" \
  --reference "$UNITY_MANAGED/UnityEngine.MathematicsModule.dll" > bridge.json
```

The inspector recomputes the contract fingerprint and slot count, checks export names and arities and callback field membership, and compares direct layouts with compiled field order, types and layout metadata. Runtime probes still establish platform-specific sizes, alignments and actual offsets. The report also contains the decoded managed and native signatures for further comparison.

## Build responsibilities

Roslyn discovers the API and emits managed sources and selection metadata. After compilation, ReinteropGenerate resolves those selections against the target DLL and its references, checks the reconstructed ABI, and publishes C++ sources. The shared contract drives native export declarations, both initializer tables, typed layout probes and the v3 fingerprint. CMake checks for an interrupted publication at configure time and before the target builds. The inspector is read-only and has no role in normal player startup.
