using CesiumForUnity;
using NUnit.Framework;
using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using Builder = CesiumForUnity.CompileCesiumForUnityNative;

public class TestNativeProfiles
{
    [TestCase(true, "Existing", "Debug")]
    [TestCase(false, "Existing", "RelWithDebInfo")]
    [TestCase(true, "Speed", "RelWithDebInfo")]
    [TestCase(true, "Size", "RelWithDebInfo")]
    [TestCase(true, "Debug", "Debug")]
    [TestCase(false, "Speed", "Release")]
    [TestCase(false, "Size", "MinSizeRel")]
    public void SelectsPlayerConfiguration(bool development, string setting, string expected)
    {
        Assert.AreEqual(expected, NativePlayerSettings.Configuration(development, setting));
    }

    [TestCase("Editor/Data", "Editor/Data/PlaybackEngines")]
    [TestCase("Unity.app/Contents", "PlaybackEngines")]
    public void FindsWebSdkInWindowsAndMacHubLayouts(string contents, string engines)
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        try
        {
            var sdk = Directory.CreateDirectory(Path.Combine(root, engines, "WebGLSupport", "BuildTools", "Emscripten"));
            Assert.AreEqual(sdk.FullName, Builder.FindEmscripten(Path.Combine(root, contents)));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Test]
    public void RejectsInvalidProfiles()
    {
        Assert.Throws<BuildFailedException>(() => NativePlayerSettings.Configuration(false, "Debug"));
        Assert.Throws<BuildFailedException>(() => NativePlayerSettings.Configuration(true, "Small"));
    }

    [Test]
    public void StagesOnlyMatchingArchivesAcrossProfileSwitches()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        var library = new Builder.LibraryToBuild {
            SourceDirectory = root,
            GeneratedDirectoryName = "generated-WebGL",
            InstallDirectory = Path.Combine(root, "Plugins"),
            Platform = BuildTarget.WebGL
        };
        var generated = Directory.CreateDirectory(Path.Combine(root, library.GeneratedDirectoryName, "src"));
        string input = Path.Combine(generated.FullName, "initializeReinterop.cpp");
        try
        {
            Assert.Throws<BuildFailedException>(() => Builder.VariantKey(library));
            File.WriteAllText(input, "a");
            var initial = Builder.VariantKey(library);
            File.WriteAllText(input, "b");
            Assert.AreNotEqual(initial, Builder.VariantKey(library));
            File.WriteAllText(input, "a");
            foreach (string profile in new[] { "RelWithDebInfo", "Release", "MinSizeRel", "RelWithDebInfo" })
            {
                library.Configuration = profile;
                string key = Builder.VariantKey(library);
                Assert.AreEqual(profile == "RelWithDebInfo", key == initial);
                library.CacheDirectory = Directory.CreateDirectory(Path.Combine(root, key)).FullName;
                string plugin = "libCesiumForUnityNative.a";
                File.WriteAllText(Path.Combine(library.CacheDirectory, plugin), profile);
                File.WriteAllText(Path.Combine(library.CacheDirectory, profile + ".a"), profile);
                Builder.StagePlayer(library);
                Assert.AreEqual(profile, File.ReadAllText(Path.Combine(library.InstallDirectory, plugin)));
                Assert.IsTrue(File.Exists(Path.Combine(library.InstallDirectory, profile + ".a")));
                Assert.AreEqual(2, Directory.GetFiles(library.InstallDirectory).Length);
            }
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
