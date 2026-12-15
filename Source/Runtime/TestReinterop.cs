using Reinterop;

namespace CesiumForUnity
{
    // The default marshaler expands the bool and moves the backing field.
    internal struct TestManagedLayout
    {
        public bool flag;
        public byte Value { get; set; }
    }

    /// <summary>
    /// Internal helpers for testing Reinterop functionality.
    /// </summary>
    [ReinteropNativeImplementation("CesiumForUnityNative::TestReinteropImpl", "TestReinteropImpl.h", true)]
    internal partial class TestReinterop
    {
        public partial bool CallThrowAnExceptionFromCppAndCatchIt();
        public partial bool CallThrowAnExceptionFromCppAndDontCatchIt();
        public partial bool ThrowCppStdException();
        public partial bool ThrowOtherCppExceptionType();

        public static partial TestManagedLayout EchoLayout(TestManagedLayout value);
        public static partial void SetInvalidIndex(int[] values);
        public static partial void AllocateArray(int size);

        public static void ThrowAnException()
        {
            throw new System.Exception("Test Exception!");
        }
    }

    [ReinteropNativeImplementation("CesiumForUnityNative::ThrowingTestImpl", "TestReinteropImpl.h")]
    internal partial class ThrowingTest
    {
        public partial void Invoke();
    }
}
