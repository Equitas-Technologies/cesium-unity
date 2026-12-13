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
                    var selected = (Optimization)EditorGUILayout.EnumPopup("Player profile", instance._optimization);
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

            // Retain existing defaults until player links are verified on all ABIs.
            switch (profile)
            {
                case "Existing": return development ? "Debug" : "RelWithDebInfo";
                case "Speed": return development ? "RelWithDebInfo" : "Release";
                case "Size": return development ? "RelWithDebInfo" : "MinSizeRel";
                case "Debug" when development: return "Debug";
                default: throw new BuildFailedException(
                    "Set CESIUM_NATIVE_PROFILE to Speed, Size, Existing, or Debug (Development only).");
            }
        }
    }
}
#endif
