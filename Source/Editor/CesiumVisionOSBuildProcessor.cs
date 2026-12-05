#if UNITY_EDITOR && UNITY_6000_0_OR_NEWER
using System;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;

namespace CesiumForUnity
{
    internal class CesiumVisionOSBuildProcessor : IPreprocessBuildWithReport
    {
        private const string PluginRoot = "Packages/com.cesium.unity/Plugins/VisionOS/";

        internal static string Sdk => PlayerSettings.VisionOS.sdkVersion == VisionOSSdkVersion.Simulator
            ? "xrsimulator"
            : "xros";

        // Run after the source package creates and imports its native plug-in placeholder.
        public int callbackOrder => 1;

        public void OnPreprocessBuild(BuildReport report)
        {
            if (report.summary.platform == BuildTarget.VisionOS)
                ConfigurePluginSelection();
        }

        internal static void ConfigurePluginSelection()
        {
            // Device and simulator are both ARM64, but their Mach-O platforms differ.
            foreach (PluginImporter importer in PluginImporter.GetAllImporters())
            {
                if (importer.assetPath.StartsWith(PluginRoot, StringComparison.Ordinal))
                {
                    importer.SetIncludeInBuildDelegate(path =>
                        path.Replace('\\', '/').StartsWith(PluginRoot + Sdk + "/", StringComparison.Ordinal));
                }
            }
        }
    }
}
#endif
