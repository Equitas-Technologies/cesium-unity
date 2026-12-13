#pragma once

#include <CesiumImage/ImageAsset.h>

#include <DotNet/UnityEngine/Texture2D.h>
#include <DotNet/UnityEngine/TextureFormat.h>

namespace CesiumForUnityNative {
DotNet::UnityEngine::Texture2D trySharedMetalTexture(
    const CesiumImage::ImageAsset& image,
    DotNet::UnityEngine::TextureFormat format,
    bool sRGB);
}
