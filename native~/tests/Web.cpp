#include "BufferedUpload.h"
#include "GeoJsonCompletion.h"
#include "UnityEmscriptenAssetAccessor.h"
#include "WebRequest.h"

#include <CesiumNativeTests/SimpleTaskProcessor.h>

#include <array>

using namespace CesiumForUnityNative;
using namespace CesiumNativeTests;
using namespace CesiumAsync;

namespace {
struct Buffer {
  int indexCount = 3, indexFormat = 16, vertexCount = 3;
  std::array<uint8_t, 6> indices{0, 2, 1};
  std::array<int, 1> attributes{12};
  std::array<uint8_t, 36> vertices{0, 1, 2, 3, 4, 5, 6, 7, 8};
  std::optional<int> subMesh;
};

struct Writer {
  std::array<uint8_t, 6> indices{};
  std::array<uint8_t, 36> vertices{};
  int subMesh = -1;
  void* setIndexBuffer(int count, int format) {
    if (count != 3 || format != 16)
      throw std::logic_error("Incorrect indices");
    return indices.data();
  }
  uint8_t* setVertexBuffer(int count, const int* attributes, int length) {
    if (count != 3 || length != 1 || *attributes != 12)
      throw std::logic_error("Incorrect vertices");
    return reinterpret_cast<uint8_t*>(vertices.data());
  }
  void setSubMesh(int value) { subMesh = value; }
};

int released = 0;
bool offline = false;
} // namespace

namespace CesiumForUnityNative {
extern "C" {
uint32_t JS_WebRequest_Create(const char*, const char*) { return 1; }
void JS_WebRequest_SetRequestHeader(uint32_t, const char*, const char*) {}
void JS_WebRequest_GetResponseMetaDataLengths(
    uint32_t,
    RequestMetaDataLengths*) {}
void JS_WebRequest_GetResponseMetaData(
    uint32_t,
    char*,
    uint32_t,
    char*,
    uint32_t) {}
void JS_WebRequest_Release(uint32_t) { ++released; }
void JS_WebRequest_Send(
    uint32_t,
    void*,
    uint32_t,
    void* context,
    void (*done)(void*, int, void*, uint32_t, char*, int),
    void (*progress)(void*, int, uint32_t, uint32_t, void*, uint32_t)) {
  char error[] = "offline";
  char body[] = R"({"type":"Point","coordinates":[1,2]})";
  if (!offline) {
    progress(context, 200, 8, 12, body, 8);
    progress(context, 200, sizeof(body) - 1, 12, body + 8, sizeof(body) - 9);
  }
  done(context, offline ? 0 : 200, nullptr, 0, error, offline);
}
}

} // namespace CesiumForUnityNative
int main() {
  Buffer data;
  Writer writer;
  applyBufferedMeshData(data, writer);
  if (writer.subMesh != -1 || writer.indices[1] != 0)
    return 1;
  data.subMesh = 7;
  applyBufferedMeshData(data, writer);
  if (writer.indices != data.indices || writer.vertices != data.vertices ||
      writer.subMesh != 7)
    return 2;

  AsyncSystem async(std::make_shared<SimpleTaskProcessor>());
  auto accessor = std::make_shared<UnityEmscriptenAssetAccessor>();
  for (int i = 0; i < 2; ++i) {
    offline = i == 1;
    int calls = 0;
    auto complete = completeGeoJson(
        CesiumVectorData::GeoJsonDocument::fromUrl(async, accessor, "data"),
        [&](GeoJsonResult&& result) {
          if (result.value.has_value() != offline)
            ++calls;
        });
    async.dispatchMainThreadTasks();
    if (!complete.isReady() || calls != 1 || released != i + 1)
      return 3;
  }
}
