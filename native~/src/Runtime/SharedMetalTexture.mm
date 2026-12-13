#include "SharedMetalTexture.h"

#include "TextureUpload.h"

#include <DotNet/CesiumForUnity/CesiumMetalTexture.h>
#include <DotNet/System/Action.h>
#import <Metal/Metal.h>

namespace CesiumForUnityNative {
using namespace DotNet;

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
    id<MTLTexture> reference =
        (__bridge id<MTLTexture>)Bridge::GetDeviceTexture(format);
    id<MTLDevice> device = reference.device;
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
    id<MTLTexture> texture = [device newTextureWithDescriptor:descriptor];
    if (!texture)
      return nullptr;

    for (size_t level = 0; level < levels; ++level) {
      const size_t width = std::max(1, image.width >> level);
      const size_t height = std::max(1, image.height >> level);
      const size_t offset =
          image.mipPositions.empty() ? 0 : image.mipPositions[level].byteOffset;
      [texture replaceRegion:MTLRegionMake2D(0, 0, width, height)
                 mipmapLevel:level
                   withBytes:image.pixelData.data() + offset
                 bytesPerRow:((width + block - 1) / block) * bytes];
    }

    // ARC holds the texture in the callback until the managed fence passes.
    return Bridge::Wrap(
        image.width,
        image.height,
        format,
        levels > 1,
        !sRGB,
        (__bridge void*)texture,
        System::Action([texture]() mutable { texture = nil; }));
  }
}
} // namespace CesiumForUnityNative
