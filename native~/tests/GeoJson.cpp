#include "GeoJsonCompletion.h"

#include <CesiumAsync/IAssetAccessor.h>
#include <CesiumNativeTests/SimpleAssetRequest.h>
#include <CesiumNativeTests/SimpleTaskProcessor.h>

#include <thread>

using namespace CesiumAsync;
using namespace CesiumNativeTests;
using namespace CesiumForUnityNative;

struct FakeAccessor : IAssetAccessor {
  int status = 0;
  std::string body;
  bool rejectEndpoint = false;

  Future<std::shared_ptr<IAssetRequest>>
  get(const AsyncSystem& async,
      const std::string& url,
      const std::vector<THeader>&) override {
    bool endpoint = url.find("endpoint") != std::string::npos;
    if (endpoint ? rejectEndpoint : status == 0) {
      auto promise = async.createPromise<std::shared_ptr<IAssetRequest>>();
      promise.reject(std::runtime_error("offline"));
      return promise.getFuture();
    }
    std::string data = endpoint ? R"({"type":"GEOJSON","url":"data"})" : body;
    auto bytes = std::as_bytes(std::span(data));
    return async.createResolvedFuture<std::shared_ptr<IAssetRequest>>(
        std::make_shared<SimpleAssetRequest>(
            "GET",
            url,
            HttpHeaders{},
            std::make_unique<SimpleAssetResponse>(
                endpoint ? 200 : status,
                "application/json",
                HttpHeaders{},
                std::vector<std::byte>(bytes.begin(), bytes.end()))));
  }
  Future<std::shared_ptr<IAssetRequest>> request(
      const AsyncSystem&,
      const std::string&,
      const std::string&,
      const std::vector<THeader>&,
      const std::span<const std::byte>&) override {
    throw std::logic_error("Unexpected request");
  }
  void tick() noexcept override {}
};

int main() {
  AsyncSystem async(std::make_shared<SimpleTaskProcessor>());
  auto accessor = std::make_shared<FakeAccessor>();
  const auto mainThread = std::this_thread::get_id();
  for (bool ion : {false, true}) {
    for (int test = 0; test < (ion ? 5 : 4); ++test) {
      accessor->status = test == 0 ? 0 : test == 1 ? 404 : 200;
      accessor->rejectEndpoint = test == 4;
      accessor->body =
          test == 2 ? "invalid" : R"({"type":"Point","coordinates":[1,2]})";
      int calls = 0;
      bool correct = false;
      auto done = completeGeoJson(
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
            correct = std::this_thread::get_id() == mainThread &&
                      result.value.has_value() == (test == 3);
            throw std::runtime_error("callback");
          });
      async.dispatchMainThreadTasks();
      if (!done.isReady() || !correct || calls != 1)
        return 1;
      try {
        done.wait();
        return 2;
      } catch (const std::exception&) {
      }
    }
  }
}
