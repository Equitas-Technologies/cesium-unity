#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;

namespace CesiumForUnity
{
    /// <summary>
    /// Fails Web player builds that would load Cesium for Unity without native threading.
    /// </summary>
    /// <remarks>
    /// This lives outside CompileCesiumForUnityNative, which is removed from the published
    /// package, so that package users get the error at build time instead of at runtime.
    /// </remarks>
    internal class CesiumWebBuildProcessor : IPreprocessBuildWithReport
    {
        // Run before the source package stages native libraries.
        public int callbackOrder => -1;

        public void OnPreprocessBuild(BuildReport report)
        {
            CheckPlayerSettings(report.summary.platform, PlayerSettings.WebGL.threadsSupport);
        }

        internal static void CheckPlayerSettings(BuildTarget target, bool threadsSupport)
        {
            if (target == BuildTarget.WebGL && !threadsSupport)
            {
                throw new BuildFailedException(
                    "Cesium for Unity requires Enable Native C/C++ Multithreading in Web Player Settings.");
            }
        }
    }
}
#endif
