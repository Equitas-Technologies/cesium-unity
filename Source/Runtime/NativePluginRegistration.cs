#if (UNITY_IOS || UNITY_VISIONOS) && !UNITY_EDITOR && DEVELOPMENT_BUILD
using System.Runtime.InteropServices;
using UnityEngine;

namespace CesiumForUnity
{
    // Unity hands a native plugin its interfaces, including the profiler, by
    // calling the plugin's UnityPluginLoad when it loads the library. On iOS
    // and visionOS the plugin is a static library linked into the app, so
    // nothing loads it, and the plugin registers itself with Unity instead.
    // Only Development players have the profiler, so only they register.
    internal static class NativePluginRegistration
    {
        [DllImport("__Internal")]
        private static extern void CesiumForUnity_RegisterUnityPlugin();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Register()
        {
            CesiumForUnity_RegisterUnityPlugin();
        }
    }
}
#endif
