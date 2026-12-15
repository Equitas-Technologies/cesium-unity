#pragma once

#include <CesiumImpl.h>

namespace DotNet::CesiumForUnity {
struct TestManagedLayout;
class TestReinterop;
class ThrowingTest;
} // namespace DotNet::CesiumForUnity

namespace DotNet::System {
template <typename T> class Array1;
}

namespace CesiumForUnityNative {

class ThrowingTestImpl : public CesiumImpl<ThrowingTestImpl> {
public:
  explicit ThrowingTestImpl(const DotNet::CesiumForUnity::ThrowingTest&);
  void Invoke(const DotNet::CesiumForUnity::ThrowingTest&) {}
};

class TestReinteropImpl {
public:
  static DotNet::CesiumForUnity::TestManagedLayout
  EchoLayout(const DotNet::CesiumForUnity::TestManagedLayout& value);
  static void SetInvalidIndex(const DotNet::System::Array1<int32_t>& values);
  static void AllocateArray(int32_t size);
  static bool CallThrowAnExceptionFromCppAndCatchIt(
      const DotNet::CesiumForUnity::TestReinterop& instance);
  static bool CallThrowAnExceptionFromCppAndDontCatchIt(
      const DotNet::CesiumForUnity::TestReinterop& instance);
  static bool
  ThrowCppStdException(const DotNet::CesiumForUnity::TestReinterop& instance);
  static bool ThrowOtherCppExceptionType(
      const DotNet::CesiumForUnity::TestReinterop& instance);
};

} // namespace CesiumForUnityNative
