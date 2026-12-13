#include "BufferedUpload.h"
#include "GeoJsonCompletion.h"
#include "UnityEmscriptenAssetAccessor.h"
#include "WebRequest.h"

#include <CesiumNativeTests/SimpleTaskProcessor.h>

#include <array>
#include <string_view>

using namespace CesiumForUnityNative;
using namespace CesiumNativeTests;
using namespace CesiumAsync;

namespace {
struct Buffer {
  int indexCount = 3, indexFormat = 16, vertexCount = 3;
  std::array<uint8_t, 6> indices{0, 0, 2, 0, 1, 0};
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
enum class Failure { None, Endpoint, Data };
Failure failure = Failure::None;
constexpr uint32_t endpointId = 1, dataId = 2;
} // namespace

namespace CesiumForUnityNative {
extern "C" {
uint32_t JS_WebRequest_Create(const char* url, const char*) {
  return std::string_view(url).find("endpoint") != std::string_view::npos
             ? endpointId
             : dataId;
}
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
    uint32_t id,
    void*,
    uint32_t,
    void* context,
    void (*done)(void*, int, void*, uint32_t, char*, int),
    void (*progress)(void*, int, uint32_t, uint32_t, void*, uint32_t)) {
  char error[] = "offline";
  const bool endpoint = id == endpointId;
  const bool offline =
      failure == (endpoint ? Failure::Endpoint : Failure::Data);
  std::string body = endpoint ? R"({"type":"GEOJSON","url":"data"})"
                              : R"({"type":"Point","coordinates":[1,2]})";
  const auto length = static_cast<uint32_t>(body.size());
  if (!offline) {
    progress(context, 200, 8, length, body.data(), 8);
    progress(context, 200, length, length, body.data() + 8, length - 8);
  }
  done(context, offline ? 0 : 200, nullptr, 0, error, offline);
}
}

} // namespace CesiumForUnityNative
int main() {
  Buffer data;
  data.vertices.back() = 42;
  Writer writer;
  applyBufferedMeshData(data, writer);
  if (writer.subMesh != -1 || writer.indices[2] != 0)
    return 1;
  data.subMesh = 7;
  applyBufferedMeshData(data, writer);
  if (writer.indices != data.indices || writer.vertices != data.vertices ||
      writer.subMesh != 7)
    return 2;

  AsyncSystem async(std::make_shared<SimpleTaskProcessor>());
  auto accessor = std::make_shared<UnityEmscriptenAssetAccessor>();
  for (bool ion : {false, true}) {
    for (auto error : {Failure::None, Failure::Data, Failure::Endpoint}) {
      if (!ion && error == Failure::Endpoint)
        continue;
      failure = error;
      released = 0;
      int calls = 0;
      bool success = false;
      auto complete = completeGeoJson(
          ion ? CesiumVectorData::GeoJsonDocument::fromCesiumIonAsset(
                    async,
                    accessor,
                    1,
                    "token",
                    "https://fake/")
              : CesiumVectorData::GeoJsonDocument::fromUrl(
                    async,
                    accessor,
                    "data"),
          [&](GeoJsonResult&& result) {
            ++calls;
            success = result.value.has_value();
          });
      async.dispatchMainThreadTasks();
      const int requests = ion && error != Failure::Endpoint ? 2 : 1;
      if (!complete.isReady() || calls != 1 || released != requests ||
          success != (error == Failure::None))
        return 3;
    }
  }
}
