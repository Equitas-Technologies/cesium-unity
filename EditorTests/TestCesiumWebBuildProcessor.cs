using CesiumForUnity;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Build;

public class TestCesiumWebBuildProcessor
{
    [Test]
    public void RejectsWebBuildsWithoutNativeThreading()
    {
        var error = Assert.Throws<BuildFailedException>(
            () => CesiumWebBuildProcessor.CheckPlayerSettings(BuildTarget.WebGL, false));
        StringAssert.Contains("Enable Native C/C++ Multithreading", error.Message);
    }

    [Test]
    public void AllowsWebBuildsWithNativeThreading()
    {
        Assert.DoesNotThrow(() => CesiumWebBuildProcessor.CheckPlayerSettings(BuildTarget.WebGL, true));
    }

    [Test]
    public void IgnoresThreadingForOtherPlatforms()
    {
        Assert.DoesNotThrow(() => CesiumWebBuildProcessor.CheckPlayerSettings(BuildTarget.StandaloneOSX, false));
        Assert.DoesNotThrow(() => CesiumWebBuildProcessor.CheckPlayerSettings(BuildTarget.VisionOS, false));
    }

    [Test]
    public void RunsBeforeOtherBuildProcessors()
    {
        Assert.Less(new CesiumWebBuildProcessor().callbackOrder, 0);
    }
}
