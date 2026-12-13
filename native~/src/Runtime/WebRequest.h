#pragma once

#include <cstdint>

namespace CesiumForUnityNative {
struct RequestMetaDataLengths {
  RequestMetaDataLengths() : headerLength(0u), responseUrlLength(0u) {}

  uint32_t headerLength;
  uint32_t responseUrlLength;
};

typedef void (*OnResponseCallback)(
    void* instance,
    int statusCode,
    void* data,
    uint32_t size,
    char* error,
    int webError);
typedef void (*OnProgressCallback)(
    void* instance,
    int statusCode,
    uint32_t bytes,
    uint32_t total,
    void* data,
    uint32_t size);

extern "C" {
extern uint32_t JS_WebRequest_Create(const char* url, const char* method);
extern void JS_WebRequest_SetRequestHeader(
    uint32_t request,
    const char* header,
    const char* value);
extern void JS_WebRequest_Send(
    uint32_t request,
    void* ptr,
    uint32_t length,
    void* ref,
    OnResponseCallback onresponse,
    OnProgressCallback onprogress);
extern void JS_WebRequest_GetResponseMetaDataLengths(
    uint32_t request,
    RequestMetaDataLengths* buffer);
extern void JS_WebRequest_GetResponseMetaData(
    uint32_t request,
    char* headerBuffer,
    uint32_t headerSize,
    char* responseUrlBuffer,
    uint32_t responseUrlSize);
extern void JS_WebRequest_Abort(uint32_t request);
extern void JS_WebRequest_Release(uint32_t request);
} // extern "C"

} // namespace CesiumForUnityNative
