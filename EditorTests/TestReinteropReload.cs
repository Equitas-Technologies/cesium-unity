using NUnit.Framework;
using System.Collections;
using UnityEditor;
using UnityEngine.TestTools;

public class TestReinteropReload
{
    [UnityTest]
    public IEnumerator ReinitializesCallbacksAfterScriptReload()
    {
        Assert.IsTrue(new CesiumForUnity.TestReinterop().CallThrowAnExceptionFromCppAndCatchIt());
        EditorUtility.RequestScriptReload();
        yield return new WaitForDomainReload();
        Assert.IsTrue(new CesiumForUnity.TestReinterop().CallThrowAnExceptionFromCppAndCatchIt());
        Assert.Throws<System.IndexOutOfRangeException>(
            () => CesiumForUnity.TestReinterop.SetInvalidIndex(new int[1]));
    }
}
