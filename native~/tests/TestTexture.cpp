#include "TextureUpload.h"

#include <vector>

using namespace CesiumForUnityNative;
using Format = CesiumImage::GpuCompressedPixelFormat;
struct Image {
  int width = 2, height = 2, channels = 4, bytesPerChannel = 1;
  Format compressedPixelFormat = Format::NONE;
  struct Level {
    size_t byteOffset, byteSize;
  };
  std::vector<Level> mipPositions;
  std::vector<uint8_t> pixelData;
};

int main() {
  Image image;
  uint8_t dst[20]{};
  image.pixelData.resize(16, 7);
  if (!copyTexture(image, dst, 16) || dst[15] != 7 ||
      copyTexture(image, dst, 15))
    return 1;
  image.pixelData.resize(20, 8);
  if (textureUploadSize(image))
    return 2;
  image.mipPositions = {{4, 16}, {0, 4}};
  if (!copyTexture(image, dst, 20) || dst[15] != 8 || dst[16] != 7 ||
      copyTexture(image, dst, 19))
    return 3;
  for (auto bad : std::vector<Image::Level>{
           {SIZE_MAX, 4},
           {0, SIZE_MAX},
           {1, 4},
           {0, 3},
           {17, 4}}) {
    image.mipPositions[1] = bad;
    if (copyTexture(image, dst, 20))
      return 4;
  }
  image.compressedPixelFormat = Format::BC1_RGB;
  image.mipPositions = {{0, 8}, {12, 8}};
  if (!copyTexture(image, dst, 16) || dst[15] != 8)
    return 5;
  image.width = 0;
  if (textureUploadSize(image))
    return 6;
  image.width = 2;
  image.compressedPixelFormat = Format::PVRTC2_4_RGBA;
  return textureUploadSize(image) != 0;
}
