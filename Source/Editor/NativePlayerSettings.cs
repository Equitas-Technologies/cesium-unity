#if UNITY_EDITOR
using System;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace CesiumForUnity
{
    [FilePath("ProjectSettings/CesiumNativeBuild.asset", FilePathAttribute.Location.ProjectFolder)]
    internal class NativePlayerSettings : ScriptableSingleton<NativePlayerSettings>
    {
        internal enum Optimization { Existing, Speed, Size }
        [SerializeField] private Optimization _optimization;

        [SettingsProvider]
        private static SettingsProvider CreateProvider()
        {
            return new SettingsProvider("Project/Cesium Native Player", SettingsScope.Project)
            {
                guiHandler = _ =>
                {
                    var selected = (Optimization)EditorGUILayout.EnumPopup(new GUIContent("Player profile", "Non-Development players build Release (Speed, Existing) or MinSizeRel (Size), without debug symbols or profiler markers. Development players build Debug (Existing, Debug) or RelWithDebInfo (Speed, Size)."), instance._optimization);
                    if (selected != instance._optimization)
                    {
                        instance._optimization = selected;
                        instance.Save(true);
                    }
                }
            };
        }

        internal static string Configuration(bool development, string profile)
        {
            if (String.IsNullOrEmpty(profile))
                profile = instance._optimization.ToString();

            string configuration;
            switch (profile)
            {
                case "Existing": configuration = "Debug"; break;
                case "Speed":
                case "Size": configuration = "RelWithDebInfo"; break;
                case "Debug" when development: configuration = "Debug"; break;
                default: throw new BuildFailedException(
                    "Set CESIUM_NATIVE_PROFILE to Speed, Size, Existing, or Debug (Development only).");
            }

            // A non-Development player is always an optimized build without debug
            // symbols or Unity Profiler markers: Release (-O3, or /O2 with MSVC),
            // or MinSizeRel (-Os, or /O1) for the Size profile.
            if (!development)
                return profile == "Size" ? "MinSizeRel" : "Release";
            return configuration;
        }
    }
}
#endif
