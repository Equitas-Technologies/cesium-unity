#include "WorkerCleanup.h"

#include <CesiumNativeTests/SimpleTaskProcessor.h>

#include <thread>

namespace {
struct WorkerResult {
  struct Mesh {
    int disposed = 0;
    void Dispose() { ++disposed; }
  } meshDataArray;
  std::vector<int> splatDataArray{12, 34};
};
} // namespace

int main() {
  CesiumAsync::AsyncSystem async(
      std::make_shared<CesiumNativeTests::SimpleTaskProcessor>());
  const auto mainThread = std::this_thread::get_id();
  for (bool fail : {true, false}) {
    WorkerResult result;
    int calls = 0;
    bool correct = false;
    std::thread worker([&] {
      try {
        auto guard = CesiumForUnityNative::guardWorkerData(
            async,
            result,
            [&](const auto& assets) {
              ++calls;
              correct = std::this_thread::get_id() == mainThread &&
                        assets == std::vector<int>{12, 34};
            });
        if (fail)
          throw std::runtime_error("population failed");
        guard.release();
      } catch (const std::runtime_error&) {
      }
    });
    worker.join();
    if (calls || result.meshDataArray.disposed != int(fail))
      return 1;
    async.dispatchMainThreadTasks();
    if (calls != int(fail) || correct != fail)
      return 2;
  }
}
