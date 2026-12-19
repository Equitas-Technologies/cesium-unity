using CesiumForUnity;
using NUnit.Framework;
using System;
using System.Collections;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine.TestTools;
using Builder = CesiumForUnity.CompileCesiumForUnityNative;

public class TestNativeProfiles
{
    [TestCase(true, "Existing", "Debug")]
    [TestCase(false, "Existing", "Release")]
    [TestCase(true, "Speed", "RelWithDebInfo")]
    [TestCase(true, "Size", "RelWithDebInfo")]
    [TestCase(true, "Debug", "Debug")]
    [TestCase(false, "Speed", "Release")]
    [TestCase(false, "Size", "MinSizeRel")]
    public void SelectsPlayerConfiguration(bool development, string setting, string expected)
    {
        Assert.AreEqual(expected, NativePlayerSettings.Configuration(development, setting));
    }

    [Test]
    public void PlayerBuildDirectoriesStayShort()
    {
        string name = Builder.PlayerBuildDirectory("build-Standalone", "Release", "132487DA8110CDC23D56");
        Assert.AreEqual("build-Standalone-Release-132487DA", name);
        // The longest group, SDK and CPU combination, with the longest configuration.
        Assert.LessOrEqual(Builder.PlayerBuildDirectory("build-VisionOS-xrsimulator-x86_64", "RelWithDebInfo", "132487DA8110CDC23D56").Length, 60);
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

    [TestCase(false)]
    [TestCase(true)]
    public void ContainerRemovesPriorPlayerOutputsBeforeConfigure(bool clean)
    {
        const string variant = "build-Standalone-Release-0123ABCD";
        string script = LinuxContainerBuild.CreateBuildScript("-S .", "--build .", variant, clean);
        string removal = clean ? "find . -mindepth 1 ! -path ./build.log -delete" : "rm -rf -- ./artifacts";
        StringAssert.Contains($"cd ./{variant} && {removal}", script);
        Assert.Less(script.IndexOf(removal, StringComparison.Ordinal), script.IndexOf("cmake -S", StringComparison.Ordinal));
        StringAssert.DoesNotContain(removal, LinuxContainerBuild.CreateBuildScript("-S .", "--build ."));
        Assert.Throws<ArgumentException>(() =>
            LinuxContainerBuild.CreateBuildScript("-S .", "--build .", "build-../other", clean));

#if UNITY_EDITOR_OSX || UNITY_EDITOR_LINUX
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString())).FullName;
        try
        {
            string build = Directory.CreateDirectory(Path.Combine(root, variant)).FullName;
            string cache = Path.Combine(build, "CMakeCache.txt");
            string log = Path.Combine(build, "build.log");
            File.WriteAllText(log, "open");
            string cleanup = script.Substring(0, script.IndexOf("dnf install", StringComparison.Ordinal));
            for (int i = 0; i < 2; i++)
            {
                File.WriteAllText(cache, "configured");
                string artifacts = Directory.CreateDirectory(Path.Combine(build, "artifacts")).FullName;
                File.WriteAllText(Path.Combine(artifacts, "old.so"), "stale");
                using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("/bin/bash")
                {
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    WorkingDirectory = root
                });
                process.StandardInput.Write(cleanup);
                process.StandardInput.Close();
                Assert.IsTrue(process.WaitForExit(5000));
                Assert.AreEqual(0, process.ExitCode);
                Assert.IsFalse(Directory.Exists(artifacts));
                Assert.AreEqual(!clean, File.Exists(cache));
                Assert.AreEqual("open", File.ReadAllText(log));
            }
        }
        finally
        {
            Directory.Delete(root, true);
        }
#endif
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

    [Test]
    public void RejectsAnotherPlayersGenerationBeforeSelectingVariant()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var library = new Builder.LibraryToBuild { SourceDirectory = root, GeneratedDirectoryName = "generated-Test" };
        string output = Path.Combine(root, library.GeneratedDirectoryName);
        try
        {
            Directory.CreateDirectory(Path.Combine(output, "src"));
            File.WriteAllText(Path.Combine(output, "src", "initializeReinterop.cpp"), "first");
            string marker = Path.Combine(output, ".reinterop-generation");
            File.WriteAllText(marker, "first");
            using var sha = System.Security.Cryptography.SHA256.Create();
            string pin = BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(marker))).Replace("-", "").ToLowerInvariant();
            Assert.IsNotEmpty(Builder.VariantKey(library, pin));
            File.WriteAllText(marker, "second");
            Assert.Throws<BuildFailedException>(() => Builder.VariantKey(library, pin));
        }
        finally { Directory.Delete(root, true); }
    }

    [Test]
    public void EditorKeyTracksAssemblyReferencesAndGeneratorOnly()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "Reinterop~"));
            Directory.CreateDirectory(Path.Combine(root, "ReinteropGenerate~"));
            string input = Path.Combine(root, "CesiumForUnity.dll");
            string reference = Path.Combine(root, "Reference.dll");
            string generator = Path.Combine(root, "ReinteropGenerate~", "NativeGenerator.cs");
            File.WriteAllText(input, "a");
            File.WriteAllText(reference, "ref");
            File.WriteAllText(generator, "generator");
            string Key() => Builder.EditorInputKey(root, input, new[] { reference });
            string initial = Key();
            File.WriteAllText(Path.Combine(root, "Game.dll"), "game");
            Assert.AreEqual(initial, Key());
            File.WriteAllText(input, "b");
            string changed = Key();
            Assert.AreNotEqual(initial, changed);
            File.AppendAllText(reference, "changed");
            string dependency = Key();
            Assert.AreNotEqual(changed, dependency);
            File.AppendAllText(generator, "changed");
            Assert.AreNotEqual(dependency, Key());
        }
        finally { Directory.Delete(root, true); }
    }

    [Test]
    public void GeneratorIsBuiltOnceAndReused()
    {
        string package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(Builder).Assembly).resolvedPath;
        if (!Directory.Exists(Path.Combine(package, "ReinteropGenerate~")))
            Assert.Ignore("Released packages have no generator project.");
        string dotnet = Builder.FindDotnet();
        string stamp = Path.Combine(package, "ReinteropGenerate~", "bin", "editor", "build.stamp");
        if (File.Exists(stamp))
            File.Delete(stamp);

        string dll = Builder.EnsureGeneratorBuilt(package, dotnet);
        Assert.IsTrue(File.Exists(dll));
        Assert.IsTrue(File.Exists(stamp));
        DateTime built = File.GetLastWriteTimeUtc(stamp);

        var timer = System.Diagnostics.Stopwatch.StartNew();
        Assert.AreEqual(dll, Builder.EnsureGeneratorBuilt(package, dotnet));
        Assert.Less(timer.ElapsedMilliseconds, 500, "An unchanged generator should not be rebuilt.");
        Assert.AreEqual(built, File.GetLastWriteTimeUtc(stamp));
    }

    [UnityTest]
    public IEnumerator DefersReloadUntilEditMode()
    {
        bool reload = !EditorSettings.enterPlayModeOptionsEnabled ||
            (EditorSettings.enterPlayModeOptions & EnterPlayModeOptions.DisableDomainReload) == 0;
        yield return new EnterPlayMode(reload);
        SessionState.EraseString(Builder.EditorBindingCache);
        Builder.OnScriptsReloaded();
        Builder.OnScriptsReloaded();
        Assert.IsEmpty(SessionState.GetString(Builder.EditorBindingCache, ""));
        yield return new ExitPlayMode();
        Assert.IsNotEmpty(SessionState.GetString(Builder.EditorBindingCache, ""));
    }

    [Test]
    public void UnchangedReloadSkipsGenerator()
    {
        Builder.OnScriptsReloaded();
        Assert.IsNotEmpty(SessionState.GetString(Builder.EditorBindingCache, ""));
        const string variable = "DOTNET_HOST_PATH";
        string previous = Environment.GetEnvironmentVariable(variable);
        try
        {
            Environment.SetEnvironmentVariable(variable, Path.Combine(Path.GetTempPath(), "missing-dotnet-" + Guid.NewGuid()));
            Builder.OnScriptsReloaded();
        }
        finally { Environment.SetEnvironmentVariable(variable, previous); }
    }
}
