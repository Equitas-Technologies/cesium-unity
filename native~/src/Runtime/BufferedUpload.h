#pragma once

#include "UploadProfile.h"

#include <cstdint>
#include <cstring>

namespace CesiumForUnityNative {
template <typename Data, typename Writer>
void applyBufferedMeshData(const Data& data, Writer&& writer) {
  if (!data.subMesh) {
    return;
  }

#ifdef CESIUM_PROFILE_UPLOADS
  UploadProfile profile{"web-copy", data.indices.size() + data.vertices.size()};
#endif
  void* pIndices = writer.setIndexBuffer(data.indexCount, data.indexFormat);
  std::memcpy(pIndices, data.indices.data(), data.indices.size());

  uint8_t* pVertices = writer.setVertexBuffer(
      data.vertexCount,
      data.attributes.data(),
      int32_t(data.attributes.size()));
  std::memcpy(pVertices, data.vertices.data(), data.vertices.size());

  writer.setSubMesh(*data.subMesh);
}
} // namespace CesiumForUnityNative
