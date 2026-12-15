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

#if UNITY_VISIONOS
    internal class CesiumVisionOSXcodeProcessor : IPostprocessBuildWithReport
    {
        public int callbackOrder => 0;

        public void OnPostprocessBuild(BuildReport report)
        {
            if (report.summary.platform == BuildTarget.VisionOS)
                EnableRtti(report.summary.outputPath);
        }

        // Unity compiles UnityFramework without RTTI. Its objects then define a private
        // std::exception type_info that Cesium's handlers bind to, so exceptions derived from
        // the system std::exception no longer match catch (std::exception&).
        internal static void EnableRtti(string buildPath)
        {
            string projectPath = System.IO.Path.Combine(buildPath, "Unity-VisionOS.xcodeproj", "project.pbxproj");
            if (!System.IO.File.Exists(projectPath))
                throw new BuildFailedException($"Cesium could not find the visionOS Xcode project at {projectPath}.");

            var project = new UnityEditor.iOS.Xcode.PBXProject();
            project.ReadFromFile(projectPath);
            project.SetBuildProperty(project.GetUnityFrameworkTargetGuid(), "GCC_ENABLE_CPP_RTTI", "YES");
            project.WriteToFile(projectPath);
        }
    }
#endif
}
#endif
