#include "SharedMetalTexture.h"

#include "TextureUpload.h"

#include <CesiumUtility/Tracing.h>

#include <DotNet/CesiumForUnity/CesiumMetalTexture.h>
#include <DotNet/System/Action.h>
#import <Metal/Metal.h>

namespace CesiumForUnityNative {
using namespace DotNet;

namespace {
// Unity's texture and graphics memory counters, and its Memory Profiler,
// don't see textures created outside Unity, so these count them instead.
void countSharedTexture(long long bytes, int count) {
#ifdef CESIUM_UNITY_PROFILER_COUNTERS
  static UnityProfiler::Counter memory(
      "Cesium Metal Texture Memory",
      UnityProfiler::Counter::Unit::Bytes);
  static UnityProfiler::Counter textures(
      "Cesium Metal Texture Count",
      UnityProfiler::Counter::Unit::Count);
  memory.add(bytes);
  textures.add(count);
#else
  (void)bytes;
  (void)count;
#endif
}

// Unity's Metal device, looked up the first time a texture is shared. Unity
// keeps the same device while the app runs. Textures are only created on the
// main thread, so no locking is needed.
id<MTLDevice> unityDevice() {
  static id<MTLDevice> device = nil;
  if (!device) {
    id<MTLTexture> reference = (__bridge id<MTLTexture>)
        CesiumForUnity::CesiumMetalTexture::GetDeviceTexture();
    device = reference.device;
  }
  return device;
}
} // namespace

UnityEngine::Texture2D trySharedMetalTexture(
    const CesiumImage::ImageAsset& image,
    UnityEngine::TextureFormat format,
    bool sRGB) {
  using Bridge = CesiumForUnity::CesiumMetalTexture;
  using Format = UnityEngine::TextureFormat;
  if (!textureUploadSize(image))
    return nullptr;

  // CreateExternalTexture accepts a mip flag, not an explicit level count.
  const size_t levels = std::max<size_t>(1, image.mipPositions.size());
  size_t fullChain = 1;
  for (int n = std::max(image.width, image.height); n > 1; n >>= 1)
    ++fullChain;
  if (levels != 1 && levels != fullChain)
    return nullptr;

  MTLPixelFormat pixelFormat;
  size_t block = 1, bytes = 4;
  switch (format) {
  case Format::RGBA32:
    pixelFormat =
        sRGB ? MTLPixelFormatRGBA8Unorm_sRGB : MTLPixelFormatRGBA8Unorm;
    break;
  case Format::ASTC_4x4:
    pixelFormat =
        sRGB ? MTLPixelFormatASTC_4x4_sRGB : MTLPixelFormatASTC_4x4_LDR;
    block = 4;
    bytes = 16;
    break;
  default:
    return nullptr;
  }

  @autoreleasepool {
    id<MTLDevice> device = nil;
    {
      CESIUM_TRACE("Cesium::Texture::Metal::GetDevice");
      if (!Bridge::CanShare(format))
        return nullptr;
      device = unityDevice();
    }
    if (!device || !device.hasUnifiedMemory ||
        (block == 4 && ![device supportsFamily:MTLGPUFamilyApple2]))
      return nullptr;

    auto* descriptor =
        [MTLTextureDescriptor texture2DDescriptorWithPixelFormat:pixelFormat
                                                           width:image.width
                                                          height:image.height
                                                       mipmapped:levels > 1];
    descriptor.storageMode = MTLStorageModeShared;
    descriptor.usage = MTLTextureUsageShaderRead;
    id<MTLTexture> texture = nil;
    {
      CESIUM_TRACE("Cesium::Texture::Metal::Create");
      texture = [device newTextureWithDescriptor:descriptor];
    }
    if (!texture)
      return nullptr;

    {
      CESIUM_TRACE("Cesium::Texture::Metal::Copy");
      for (size_t level = 0; level < levels; ++level) {
        const size_t width = std::max(1, image.width >> level);
        const size_t height = std::max(1, image.height >> level);
        const size_t offset = image.mipPositions.empty()
                                  ? 0
                                  : image.mipPositions[level].byteOffset;
        [texture replaceRegion:MTLRegionMake2D(0, 0, width, height)
                   mipmapLevel:level
                     withBytes:image.pixelData.data() + offset
                   bytesPerRow:((width + block - 1) / block) * bytes];
      }
    }

    // ARC holds the texture in the callback until the managed fence passes.
    CESIUM_TRACE("Cesium::Texture::Metal::Wrap");
    const long long bytes = static_cast<long long>(texture.allocatedSize);
    auto wrapped = Bridge::Wrap(
        image.width,
        image.height,
        format,
        levels > 1,
        !sRGB,
        (__bridge void*)texture,
        System::Action([texture, bytes]() mutable {
          texture = nil;
          countSharedTexture(-bytes, -1);
        }));
    if (wrapped != nullptr)
      countSharedTexture(bytes, 1);
    return wrapped;
  }
}
} // namespace CesiumForUnityNative
