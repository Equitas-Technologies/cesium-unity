#include "TestReinteropImpl.h"

#include <DotNet/CesiumForUnity/TestManagedLayout.h>
#include <DotNet/CesiumForUnity/TestReinterop.h>
#include <DotNet/System/Array1.h>

#include <stdexcept>

namespace CesiumForUnityNative {

ThrowingTestImpl::ThrowingTestImpl(
    const DotNet::CesiumForUnity::ThrowingTest&) {
  throw std::runtime_error("Native constructor failed");
}

DotNet::CesiumForUnity::TestManagedLayout TestReinteropImpl::EchoLayout(
    const DotNet::CesiumForUnity::TestManagedLayout& value) {
  static_assert(sizeof(value) == 2);
  return value;
}

void TestReinteropImpl::SetInvalidIndex(
    const DotNet::System::Array1<int32_t>& values) {
  auto copy = values;
  copy.Item(-1, 42);
}

void TestReinteropImpl::AllocateArray(int32_t size) {
  DotNet::System::Array1<int32_t> values(size);
}

bool TestReinteropImpl::CallThrowAnExceptionFromCppAndCatchIt(
    const DotNet::CesiumForUnity::TestReinterop& instance) {
  try {
    instance.ThrowAnException();
  } catch (...) {
    return true;
  }

  return false;
}

bool TestReinteropImpl::CallThrowAnExceptionFromCppAndDontCatchIt(
    const DotNet::CesiumForUnity::TestReinterop& instance) {
  instance.ThrowAnException();
  return false;
}

bool TestReinteropImpl::ThrowCppStdException(
    const DotNet::CesiumForUnity::TestReinterop& instance) {
  throw std::runtime_error("An exceptional hello from C++!");
}

bool TestReinteropImpl::ThrowOtherCppExceptionType(
    const DotNet::CesiumForUnity::TestReinterop& instance) {
  throw "This is a dodgy exception.";
}

} // namespace CesiumForUnityNative
