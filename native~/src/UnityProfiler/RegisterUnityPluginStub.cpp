// Built into iOS and visionOS libraries that leave out the Unity Profiler
// bridge (CESIUM_UNITY_PROFILER=OFF). A Development player built with such a
// library still calls this from NativePluginRegistration.cs, and there is
// nothing to register.
extern "C" __attribute__((visibility("default"))) void
CesiumForUnity_RegisterUnityPlugin() {}
