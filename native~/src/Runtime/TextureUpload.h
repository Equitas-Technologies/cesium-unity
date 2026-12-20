#pragma once

#include <CesiumImage/Ktx2TranscodeTargets.h>

#include <algorithm>
#include <cstdint>
#include <cstring>

namespace CesiumForUnityNative {
// Return the packed byte count, or zero if any level is invalid. KTX levels
// may be stored smallest first, with padding between them.
template <typename Image> size_t textureUploadSize(const Image& image) {
  using Format = CesiumImage::GpuCompressedPixelFormat;
  if (image.width <= 0 || image.height <= 0)
    return 0;

  uint64_t block = 4, minimum = 1, bytes;
  switch (image.compressedPixelFormat) {
  case Format::NONE:
    if (image.channels < 1 || image.channels > 4 || image.bytesPerChannel != 1)
      return 0;
    block = 1;
    bytes = image.channels;
    break;
  case Format::PVRTC1_4_RGB:
  case Format::PVRTC1_4_RGBA:
    if (image.width != image.height || (image.width & (image.width - 1)))
      return 0;
    minimum = 2;
    bytes = 8;
    break;
  case Format::BC1_RGB:
  case Format::BC4_R:
  case Format::ETC1_RGB:
  case Format::ETC2_EAC_R11:
    bytes = 8;
    break;
  case Format::BC3_RGBA:
  case Format::BC5_RG:
  case Format::BC7_RGBA:
  case Format::ETC2_RGBA:
  case Format::ETC2_EAC_RG11:
  case Format::ASTC_4x4_RGBA:
    bytes = 16;
    break;
  default:
    return 0;
  }

  uint64_t width = image.width, height = image.height;
  size_t total = 0;
  const size_t length = image.pixelData.size();
  for (size_t i = 0;; ++i) {
    const uint64_t size = std::max(minimum, (width + block - 1) / block) *
                          std::max(minimum, (height + block - 1) / block) *
                          bytes;
    if (size > INT32_MAX - total)
      return 0;
    if (image.mipPositions.empty())
      return length == size ? length : 0;
    const auto& mip = image.mipPositions[i];
    if (mip.byteSize != size || mip.byteOffset > length ||
        size > length - mip.byteOffset)
      return 0;
    for (size_t j = 0; j < i; ++j) {
      const auto& other = image.mipPositions[j];
      if (mip.byteOffset < other.byteOffset + other.byteSize &&
          other.byteOffset < mip.byteOffset + mip.byteSize)
        return 0;
    }
    total += size;
    if (i + 1 == image.mipPositions.size())
      return total;
    if (width == 1 && height == 1)
      return 0;
    width = std::max<uint64_t>(1, width / 2);
    height = std::max<uint64_t>(1, height / 2);
  }
}

template <typename Image>
bool copyTexture(const Image& image, uint8_t* pixels, size_t capacity) {
  const size_t required = textureUploadSize(image);
  if (!pixels || !required || required > capacity)
    return false;

  if (image.mipPositions.empty()) {
    std::memcpy(pixels, image.pixelData.data(), required);
    pixels += required;
    capacity -= required;
  } else {
    for (const auto& mip : image.mipPositions) {
      if (mip.byteSize > capacity)
        return false;
      std::memcpy(
          pixels,
          image.pixelData.data() + mip.byteOffset,
          mip.byteSize);
      pixels += mip.byteSize;
      capacity -= mip.byteSize;
    }
  }
  // The destination may be uninitialized: clear any bytes past the image.
  std::memset(pixels, 0, capacity);
  return true;
}
} // namespace CesiumForUnityNative
