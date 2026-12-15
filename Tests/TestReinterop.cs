using NUnit.Framework;

public class TestReinterop
{
    [Test]
    public void TestADotNetExceptionCanBeCaughtInCpp()
    {
        CesiumForUnity.TestReinterop o = new CesiumForUnity.TestReinterop();
        Assert.IsTrue(o.CallThrowAnExceptionFromCppAndCatchIt());
    }

    [Test]
    public void TestADotNetExceptionCanPropagateThroughCpp()
    {
        CesiumForUnity.TestReinterop o = new CesiumForUnity.TestReinterop();
        var e = Assert.Catch<System.Exception>(() => o.CallThrowAnExceptionFromCppAndDontCatchIt());
        Assert.AreEqual("Test Exception!", e.Message);
    }

    [Test]
    public void TestACppStdExceptionCanBeCaughtInCSharp()
    {
        CesiumForUnity.TestReinterop o = new CesiumForUnity.TestReinterop();
        var e = Assert.Catch<System.Exception>(() => o.ThrowCppStdException());
        Assert.AreEqual("An exceptional hello from C++!", e.Message);
    }

    [Test]
    public void TestAGeneralCppExceptionCanBeCaughtInCSharp()
    {
        CesiumForUnity.TestReinterop o = new CesiumForUnity.TestReinterop();
        var e = Assert.Catch<System.Exception>(() => o.ThrowOtherCppExceptionType());
        Assert.AreEqual("An unknown native exception occurred.", e.Message);
    }

    [Test]
    public void TestArrayExceptionsCrossBothBoundaries()
    {
        Assert.Throws<System.IndexOutOfRangeException>(
            () => CesiumForUnity.TestReinterop.SetInvalidIndex(new int[1]));
        Assert.Throws<System.OverflowException>(() => CesiumForUnity.TestReinterop.AllocateArray(-1));
    }

    [Test]
    public void TestPrivateBackingFieldAfterBool()
    {
        var value = new CesiumForUnity.TestManagedLayout { flag = true, Value = 42 };
        var result = CesiumForUnity.TestReinterop.EchoLayout(value);
        Assert.IsTrue(result.flag);
        Assert.AreEqual(42, result.Value);
    }

    [Test]
    public void TestNativeConstructorException()
    {
        var e = Assert.Catch<System.Exception>(() => new CesiumForUnity.ThrowingTest());
        Assert.AreEqual("Native constructor failed", e.Message);
    }
}
