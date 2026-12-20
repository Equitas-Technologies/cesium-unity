#if UNITY_EDITOR
using Unity.Profiling;
using Unity.Profiling.Editor;

namespace CesiumForUnity
{
    // A Profiler window module for Cesium's own counters. Textures the plugin
    // creates directly in Metal don't appear in Unity's Texture Memory or the
    // Memory Profiler, so they're counted separately; Unity's own texture
    // counters are shown alongside for the textures Unity creates.
    [ProfilerModuleMetadata("Cesium")]
    internal sealed class CesiumProfilerModule : ProfilerModule
    {
        private static readonly ProfilerCounterDescriptor[] Counters =
        {
            new ProfilerCounterDescriptor("Cesium Metal Texture Memory", ProfilerCategory.Memory),
            new ProfilerCounterDescriptor("Cesium Metal Texture Count", ProfilerCategory.Memory),
            new ProfilerCounterDescriptor("Texture Memory", ProfilerCategory.Memory),
            new ProfilerCounterDescriptor("Texture Count", ProfilerCategory.Memory),
        };

        public CesiumProfilerModule() : base(Counters) { }
    }
}
#endif
