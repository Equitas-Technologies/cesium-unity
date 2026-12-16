#include "TestGltfModelImpl.h"

#include "CesiumFeatureIdAttributeImpl.h"
#include "CesiumFeatureIdTextureImpl.h"
#include "CesiumFeaturesMetadataUtility.h"

#include <CesiumGltf/FeatureIdTexture.h>
#include <CesiumGltf/PropertyTablePropertyView.h>

#include <DotNet/CesiumForUnity/CesiumFeatureIdAttribute.h>
#include <DotNet/CesiumForUnity/CesiumFeatureIdTexture.h>
#include <DotNet/CesiumForUnity/CesiumMetadataValue.h>
#include <DotNet/CesiumForUnity/CesiumMetadataValueType.h>
#include <DotNet/CesiumForUnity/CesiumPropertyArray.h>
#include <DotNet/CesiumForUnity/CesiumPropertyTableProperty.h>
#include <DotNet/System/Array1.h>
#include <DotNet/Unity/Mathematics/float2.h>
#include <DotNet/Unity/Mathematics/float2x2.h>
#include <DotNet/Unity/Mathematics/float3.h>
#include <DotNet/Unity/Mathematics/float3x3.h>
#include <DotNet/Unity/Mathematics/float4.h>
#include <DotNet/Unity/Mathematics/float4x4.h>

#include <cstdint>
#include <functional>
#include <numeric>
#include <string>
#include <string_view>
#include <vector>

using namespace DotNet;

namespace CesiumForUnityNative {

TestGltfModelImpl::TestGltfModelImpl(
    const DotNet::CesiumForUnity::TestGltfModel& model)
    : _nativeModel(CesiumGltf::Model()) {}

TestGltfModelImpl::~TestGltfModelImpl() {}

DotNet::CesiumForUnity::CesiumFeatureIdAttribute
TestGltfModelImpl::AddFeatureIdAttribute(
    const DotNet::CesiumForUnity::TestGltfModel& model,
    const DotNet::System::Array1<std::uint16_t>& featureIds,
    const int64_t featureCount) {
  const int32_t featureIdsLength = featureIds.Length();
  CesiumGltf::Buffer& buffer = this->_nativeModel.buffers.emplace_back();
  buffer.byteLength = featureIdsLength * sizeof(std::uint16_t);
  buffer.cesium.data.resize(buffer.byteLength);

  std::uint16_t* pFeatureId =
      reinterpret_cast<std::uint16_t*>(buffer.cesium.data.data());
  for (int32_t i = 0; i < featureIdsLength; i++) {
    *pFeatureId = featureIds[i];
    pFeatureId++;
  }

  CesiumGltf::BufferView& bufferView =
      this->_nativeModel.bufferViews.emplace_back();
  bufferView.buffer =
      static_cast<int32_t>(this->_nativeModel.buffers.size() - 1);
  bufferView.byteLength = buffer.byteLength;

  CesiumGltf::Accessor& accessor = this->_nativeModel.accessors.emplace_back();
  accessor.bufferView =
      static_cast<int32_t>(this->_nativeModel.bufferViews.size() - 1);
  accessor.count = featureIds.Length();
  accessor.type = CesiumGltf::Accessor::Type::SCALAR;
  accessor.componentType = CesiumGltf::Accessor::ComponentType::UNSIGNED_SHORT;

  CesiumGltf::Mesh& mesh = this->_nativeModel.meshes.emplace_back();
  CesiumGltf::MeshPrimitive& meshPrimitive = mesh.primitives.emplace_back();
  meshPrimitive.attributes.emplace(
      "_FEATURE_ID_0",
      static_cast<std::int32_t>(this->_nativeModel.accessors.size() - 1));

  return CesiumFeatureIdAttributeImpl::CreateAttribute(
      this->_nativeModel,
      meshPrimitive,
      featureCount,
      0);
}

DotNet::CesiumForUnity::CesiumFeatureIdTexture
TestGltfModelImpl::AddFeatureIdTexture(
    const DotNet::CesiumForUnity::TestGltfModel& model,
    const DotNet::System::Array1<std::uint16_t>& featureIds,
    const int64_t featureCount,
    const DotNet::System::Array1<DotNet::Unity::Mathematics::float2>& uvs) {
  const int32_t featureIdsLength = featureIds.Length();
  assert(featureIdsLength == 4);

  // Copy feature IDs to texture.
  CesiumGltf::Image& image = this->_nativeModel.images.emplace_back();
  image.pAsset.emplace();
  image.pAsset->width = 2;
  image.pAsset->height = 2;
  image.pAsset->bytesPerChannel = 1;
  image.pAsset->channels = 2;
  image.pAsset->pixelData.resize(featureIdsLength * sizeof(std::uint16_t));

  std::uint16_t* pFeatureId =
      reinterpret_cast<std::uint16_t*>(image.pAsset->pixelData.data());
  for (int32_t i = 0; i < featureIdsLength; i++) {
    *pFeatureId = featureIds[i];
    pFeatureId++;
  }

  this->_nativeModel.samplers.emplace_back();

  CesiumGltf::Texture& texture = this->_nativeModel.textures.emplace_back();
  texture.sampler =
      static_cast<int32_t>(this->_nativeModel.samplers.size() - 1);
  texture.source = static_cast<int32_t>(this->_nativeModel.images.size() - 1);

  // Copy texture coordinates to mesh.
  const int uvsLength = uvs.Length();
  CesiumGltf::Buffer& buffer = this->_nativeModel.buffers.emplace_back();
  buffer.byteLength = uvsLength * sizeof(glm::vec2);
  buffer.cesium.data.resize(buffer.byteLength);
  glm::vec2* pTexCoord =
      reinterpret_cast<glm::vec2*>(buffer.cesium.data.data());
  for (int64_t i = 0; i < uvsLength; i++) {
    DotNet::Unity::Mathematics::float2 uv = uvs[i];
    *pTexCoord = glm::vec2(uv[0], uv[1]);
    pTexCoord++;
  }

  CesiumGltf::BufferView& bufferView =
      this->_nativeModel.bufferViews.emplace_back();
  bufferView.buffer =
      static_cast<int32_t>(this->_nativeModel.buffers.size() - 1);
  bufferView.byteLength = buffer.byteLength;

  CesiumGltf::Accessor& accessor = this->_nativeModel.accessors.emplace_back();
  accessor.bufferView =
      static_cast<int32_t>(this->_nativeModel.bufferViews.size() - 1);
  accessor.count = uvs.Length();
  accessor.type = CesiumGltf::Accessor::Type::VEC2;
  accessor.componentType = CesiumGltf::Accessor::ComponentType::FLOAT;

  CesiumGltf::Mesh& mesh = this->_nativeModel.meshes.emplace_back();
  CesiumGltf::MeshPrimitive& meshPrimitive = mesh.primitives.emplace_back();
  meshPrimitive.attributes.emplace(
      "TEXCOORD_0",
      static_cast<std::int32_t>(this->_nativeModel.accessors.size() - 1));

  CesiumGltf::FeatureIdTexture featureIdTexture;
  featureIdTexture.index = 0;
  featureIdTexture.texCoord = 0;
  featureIdTexture.channels = {0, 1};

  return CesiumFeatureIdTextureImpl::CreateTexture(
      this->_nativeModel,
      meshPrimitive,
      featureCount,
      featureIdTexture);
}

DotNet::CesiumForUnity::CesiumPropertyTableProperty
TestGltfModelImpl::AddBooleanPropertyTableProperty(
    const DotNet::CesiumForUnity::TestGltfModel& model,
    const DotNet::System::Array1<bool>& values) {
  int64_t size = values.Length();
  size_t numBytes =
      static_cast<size_t>(std::ceil(static_cast<float>(size) / 8.0f));
  std::vector<uint8_t> compressedValues;
  compressedValues.resize(numBytes);

  for (int64_t i = 0; i < size; i++) {
    bool value = values[i];
    size_t byteIndex = static_cast<size_t>(i / 8);
    int64_t bitIndex = i % 8;
    compressedValues[byteIndex] =
        static_cast<uint8_t>((value << bitIndex) | compressedValues[byteIndex]);
  }

  CesiumGltf::Buffer& buffer = this->_nativeModel.buffers.emplace_back();
  buffer.byteLength = compressedValues.size();
  buffer.cesium.data.resize(buffer.byteLength);
  std::memcpy(
      buffer.cesium.data.data(),
      compressedValues.data(),
      compressedValues.size());

  CesiumGltf::PropertyTableProperty property;
  CesiumGltf::ClassProperty classProperty;
  classProperty.type = CesiumGltf::ClassProperty::Type::BOOLEAN;

  CesiumGltf::PropertyTablePropertyView<bool> propertyView(
      property,
      classProperty,
      size,
      std::span<const std::byte>(
          buffer.cesium.data.data(),
          buffer.cesium.data.size()));

  return CesiumFeaturesMetadataUtility::makePropertyTableProperty(propertyView);
}

DotNet::CesiumForUnity::CesiumPropertyTableProperty
TestGltfModelImpl::AddIntPropertyTableProperty(
    const DotNet::CesiumForUnity::TestGltfModel& model,
    const DotNet::System::Array1<std::int32_t>& values,
    bool normalized) {
  int64_t size = values.Length();

  CesiumGltf::Buffer& buffer = this->_nativeModel.buffers.emplace_back();
  buffer.byteLength = size * sizeof(std::int32_t);
  buffer.cesium.data.resize(buffer.byteLength);
  std::int32_t* pValue =
      reinterpret_cast<std::int32_t*>(buffer.cesium.data.data());
  for (int64_t i = 0; i < size; i++) {
    *pValue = values[i];
    pValue++;
  }

  CesiumGltf::PropertyTableProperty property;
  CesiumGltf::ClassProperty classProperty;
  classProperty.type = CesiumGltf::ClassProperty::Type::SCALAR;
  classProperty.componentType = CesiumGltf::ClassProperty::ComponentType::INT32;
  classProperty.normalized = normalized;

  if (!normalized) {
    CesiumGltf::PropertyTablePropertyView<std::int32_t, false> propertyView(
        property,
        classProperty,
        size,
        std::span<const std::byte>(
            buffer.cesium.data.data(),
            buffer.cesium.data.size()));

    return CesiumFeaturesMetadataUtility::makePropertyTableProperty(
        propertyView);
  }

  CesiumGltf::PropertyTablePropertyView<std::int32_t, true> propertyView(
      property,
      classProperty,
      size,
      std::span<const std::byte>(
          buffer.cesium.data.data(),
          buffer.cesium.data.size()));

  return CesiumFeaturesMetadataUtility::makePropertyTableProperty(propertyView);
}

DotNet::CesiumForUnity::CesiumPropertyTableProperty
TestGltfModelImpl::AddDoublePropertyTableProperty(
    const DotNet::CesiumForUnity::TestGltfModel& model,
    const DotNet::System::Array1<double>& values) {
  int64_t size = values.Length();

  CesiumGltf::Buffer& buffer = this->_nativeModel.buffers.emplace_back();
  buffer.byteLength = size * sizeof(double);
  buffer.cesium.data.resize(buffer.byteLength);
  double* pValue = reinterpret_cast<double*>(buffer.cesium.data.data());
  for (int64_t i = 0; i < size; i++) {
    *pValue = values[i];
    pValue++;
  }

  CesiumGltf::PropertyTableProperty property;
  CesiumGltf::ClassProperty classProperty;
  classProperty.type = CesiumGltf::ClassProperty::Type::SCALAR;
  classProperty.componentType =
      CesiumGltf::ClassProperty::ComponentType::FLOAT64;

  CesiumGltf::PropertyTablePropertyView<double> propertyView(
      property,
      classProperty,
      size,
      std::span<const std::byte>(
          buffer.cesium.data.data(),
          buffer.cesium.data.size()));

  return CesiumFeaturesMetadataUtility::makePropertyTableProperty(propertyView);
}

DotNet::CesiumForUnity::CesiumPropertyTableProperty
TestGltfModelImpl::AddVec2PropertyTableProperty(
    const DotNet::CesiumForUnity::TestGltfModel& model,
    const DotNet::System::Array1<DotNet::Unity::Mathematics::float2>& values) {
  int64_t size = values.Length();

  CesiumGltf::Buffer& buffer = this->_nativeModel.buffers.emplace_back();
  buffer.byteLength = size * sizeof(glm::vec2);
  buffer.cesium.data.resize(buffer.byteLength);
  glm::vec2* pValue = reinterpret_cast<glm::vec2*>(buffer.cesium.data.data());
  for (int64_t i = 0; i < size; i++) {
    DotNet::Unity::Mathematics::float2 float2Value = values[i];
    *pValue = glm::vec2(float2Value[0], float2Value[1]);
    pValue++;
  }

  CesiumGltf::PropertyTableProperty property;
  CesiumGltf::ClassProperty classProperty;
  classProperty.type = CesiumGltf::ClassProperty::Type::VEC2;
  classProperty.componentType =
      CesiumGltf::ClassProperty::ComponentType::FLOAT32;

  CesiumGltf::PropertyTablePropertyView<glm::vec2> propertyView(
      property,
      classProperty,
      size,
      std::span<const std::byte>(
          buffer.cesium.data.data(),
          buffer.cesium.data.size()));

  return CesiumFeaturesMetadataUtility::makePropertyTableProperty(propertyView);
}

DotNet::CesiumForUnity::CesiumPropertyTableProperty
TestGltfModelImpl::AddVec3PropertyTableProperty(
    const DotNet::CesiumForUnity::TestGltfModel& model,
    const DotNet::System::Array1<DotNet::Unity::Mathematics::float3>& values) {
  int64_t size = values.Length();

  CesiumGltf::Buffer& buffer = this->_nativeModel.buffers.emplace_back();
  buffer.byteLength = size * sizeof(glm::vec3);
  buffer.cesium.data.resize(buffer.byteLength);
  glm::vec3* pValue = reinterpret_cast<glm::vec3*>(buffer.cesium.data.data());
  for (int64_t i = 0; i < size; i++) {
    DotNet::Unity::Mathematics::float3 float3Value = values[i];
    *pValue = glm::vec3(float3Value[0], float3Value[1], float3Value[2]);
    pValue++;
  }

  CesiumGltf::PropertyTableProperty property;
  CesiumGltf::ClassProperty classProperty;
  classProperty.type = CesiumGltf::ClassProperty::Type::VEC3;
  classProperty.componentType =
      CesiumGltf::ClassProperty::ComponentType::FLOAT32;

  CesiumGltf::PropertyTablePropertyView<glm::vec3> propertyView(
      property,
      classProperty,
      size,
      std::span<const std::byte>(
          buffer.cesium.data.data(),
          buffer.cesium.data.size()));

  return CesiumFeaturesMetadataUtility::makePropertyTableProperty(propertyView);
}

DotNet::CesiumForUnity::CesiumPropertyTableProperty
TestGltfModelImpl::AddVec4PropertyTableProperty(
    const DotNet::CesiumForUnity::TestGltfModel& model,
    const DotNet::System::Array1<DotNet::Unity::Mathematics::float4>& values) {
  int64_t size = values.Length();

  CesiumGltf::Buffer& buffer = this->_nativeModel.buffers.emplace_back();
  buffer.byteLength = size * sizeof(glm::vec4);
  buffer.cesium.data.resize(buffer.byteLength);
  glm::vec4* pValue = reinterpret_cast<glm::vec4*>(buffer.cesium.data.data());
  for (int64_t i = 0; i < size; i++) {
    DotNet::Unity::Mathematics::float4 float4Value = values[i];
    *pValue = glm::vec4(
        float4Value[0],
        float4Value[1],
        float4Value[2],
        float4Value[3]);
    pValue++;
  }

  CesiumGltf::PropertyTableProperty property;
  CesiumGltf::ClassProperty classProperty;
  classProperty.type = CesiumGltf::ClassProperty::Type::VEC4;
  classProperty.componentType =
      CesiumGltf::ClassProperty::ComponentType::FLOAT32;

  CesiumGltf::PropertyTablePropertyView<glm::vec4> propertyView(
      property,
      classProperty,
      size,
      std::span<const std::byte>(
          buffer.cesium.data.data(),
          buffer.cesium.data.size()));

  return CesiumFeaturesMetadataUtility::makePropertyTableProperty(propertyView);
}

DotNet::CesiumForUnity::CesiumPropertyTableProperty
TestGltfModelImpl::AddMat2PropertyTableProperty(
    const DotNet::CesiumForUnity::TestGltfModel& model,
    const DotNet::System::Array1<DotNet::Unity::Mathematics::float2x2>&
        values) {
  int64_t size = values.Length();

  CesiumGltf::Buffer& buffer = this->_nativeModel.buffers.emplace_back();
  buffer.byteLength = size * sizeof(glm::mat2);
  buffer.cesium.data.resize(buffer.byteLength);
  glm::mat2* pValue = reinterpret_cast<glm::mat2*>(buffer.cesium.data.data());
  for (int64_t i = 0; i < size; i++) {
    DotNet::Unity::Mathematics::float2x2 value = values[i];
    // clang-format off
    *pValue = glm::mat2(
        value[0][0], value[0][1],
        value[1][0], value[1][1]);
    // clang-format on
    pValue++;
  }

  CesiumGltf::PropertyTableProperty property;
  CesiumGltf::ClassProperty classProperty;
  classProperty.type = CesiumGltf::ClassProperty::Type::MAT2;
  classProperty.componentType =
      CesiumGltf::ClassProperty::ComponentType::FLOAT32;

  CesiumGltf::PropertyTablePropertyView<glm::mat2> propertyView(
      property,
      classProperty,
      size,
      std::span<const std::byte>(
          buffer.cesium.data.data(),
          buffer.cesium.data.size()));

  return CesiumFeaturesMetadataUtility::makePropertyTableProperty(propertyView);
}

DotNet::CesiumForUnity::CesiumPropertyTableProperty
TestGltfModelImpl::AddMat3PropertyTableProperty(
    const DotNet::CesiumForUnity::TestGltfModel& model,
    const DotNet::System::Array1<DotNet::Unity::Mathematics::float3x3>&
        values) {
  int64_t size = values.Length();

  CesiumGltf::Buffer& buffer = this->_nativeModel.buffers.emplace_back();
  buffer.byteLength = size * sizeof(glm::mat3);
  buffer.cesium.data.resize(buffer.byteLength);
  glm::mat3* pValue = reinterpret_cast<glm::mat3*>(buffer.cesium.data.data());
  for (int64_t i = 0; i < size; i++) {
    DotNet::Unity::Mathematics::float3x3 value = values[i];
    // clang-format off
    *pValue = glm::mat3(
       value[0][0], value[0][1], value[0][2],
       value[1][0], value[1][1], value[1][2],
       value[2][0], value[2][1], value[2][2]);
    // clang-format on
    pValue++;
  }

  CesiumGltf::PropertyTableProperty property;
  CesiumGltf::ClassProperty classProperty;
  classProperty.type = CesiumGltf::ClassProperty::Type::MAT3;
  classProperty.componentType =
      CesiumGltf::ClassProperty::ComponentType::FLOAT32;

  CesiumGltf::PropertyTablePropertyView<glm::mat3> propertyView(
      property,
      classProperty,
      size,
      std::span<const std::byte>(
          buffer.cesium.data.data(),
          buffer.cesium.data.size()));

  return CesiumFeaturesMetadataUtility::makePropertyTableProperty(propertyView);
}

DotNet::CesiumForUnity::CesiumPropertyTableProperty
TestGltfModelImpl::AddMat4PropertyTableProperty(
    const DotNet::CesiumForUnity::TestGltfModel& model,
    const DotNet::System::Array1<DotNet::Unity::Mathematics::float4x4>&
        values) {
  int64_t size = values.Length();

  CesiumGltf::Buffer& buffer = this->_nativeModel.buffers.emplace_back();
  buffer.byteLength = size * sizeof(glm::mat4);
  buffer.cesium.data.resize(buffer.byteLength);
  glm::mat4* pValue = reinterpret_cast<glm::mat4*>(buffer.cesium.data.data());
  for (int64_t i = 0; i < size; i++) {
    DotNet::Unity::Mathematics::float4x4 value = values[i];
    // clang-format off
    *pValue = glm::mat4(
        value[0][0], value[0][1], value[0][2], value[0][3],
        value[1][0], value[1][1], value[1][2], value[1][3],
        value[2][0], value[2][1], value[2][2], value[2][3],
        value[3][0], value[3][1], value[3][2], value[3][3]);
    // clang-format on
    pValue++;
  }

  CesiumGltf::PropertyTableProperty property;
  CesiumGltf::ClassProperty classProperty;
  classProperty.type = CesiumGltf::ClassProperty::Type::MAT4;
  classProperty.componentType =
      CesiumGltf::ClassProperty::ComponentType::FLOAT32;

  CesiumGltf::PropertyTablePropertyView<glm::mat4> propertyView(
      property,
      classProperty,
      size,
      std::span<const std::byte>(
          buffer.cesium.data.data(),
          buffer.cesium.data.size()));

  return CesiumFeaturesMetadataUtility::makePropertyTableProperty(propertyView);
}

DotNet::CesiumForUnity::CesiumPropertyTableProperty
TestGltfModelImpl::AddStringPropertyTableProperty(
    const DotNet::CesiumForUnity::TestGltfModel& model,
    const DotNet::System::Array1<DotNet::System::String>& values) {
  int64_t size = values.Length();

  // Size the buffer from the UTF-8 encoding that is copied into it. A
  // System.String's Length counts UTF-16 code units, which is smaller than the
  // UTF-8 byte count for any non-ASCII string.
  std::vector<std::string> utf8Values;
  utf8Values.reserve(size_t(size));
  for (int64_t i = 0; i < size; i++) {
    utf8Values.emplace_back(values[i].ToStlString());
  }
  const size_t totalByteSize = std::transform_reduce(
      utf8Values.begin(),
      utf8Values.end(),
      size_t{0},
      std::plus<>{},
      [](const std::string& value) { return value.size(); });

  this->_nativeModel.buffers.emplace_back();
  size_t stringBufferIndex = this->_nativeModel.buffers.size() - 1;

  this->_nativeModel.buffers.emplace_back();
  size_t offsetBufferIndex = this->_nativeModel.buffers.size() - 1;

  CesiumGltf::Buffer& stringBuffer =
      this->_nativeModel.buffers[stringBufferIndex];
  stringBuffer.byteLength = int64_t(totalByteSize);
  stringBuffer.cesium.data.resize(totalByteSize);

  // Use 32-bit offsets so that test strings may total more than 255 bytes.
  CesiumGltf::Buffer& offsetBuffer =
      this->_nativeModel.buffers[offsetBufferIndex];
  offsetBuffer.byteLength = int64_t((size + 1) * sizeof(uint32_t));
  offsetBuffer.cesium.data.resize(size_t(offsetBuffer.byteLength));

  uint32_t currentOffset = 0;
  for (int64_t i = 0; i < size; i++) {
    const std::string& value = utf8Values[size_t(i)];
    std::memcpy(
        stringBuffer.cesium.data.data() + currentOffset,
        value.data(),
        value.size());
    std::memcpy(
        offsetBuffer.cesium.data.data() + i * sizeof(uint32_t),
        &currentOffset,
        sizeof(uint32_t));
    currentOffset += static_cast<uint32_t>(value.size());
  }
  std::memcpy(
      offsetBuffer.cesium.data.data() + size * sizeof(uint32_t),
      &currentOffset,
      sizeof(uint32_t));

  CesiumGltf::PropertyTableProperty property;
  CesiumGltf::ClassProperty classProperty;
  classProperty.type = CesiumGltf::ClassProperty::Type::STRING;

  CesiumGltf::PropertyTablePropertyView<std::string_view> propertyView(
      property,
      classProperty,
      size,
      std::span<const std::byte>(
          stringBuffer.cesium.data.data(),
          stringBuffer.cesium.data.size()),
      std::span<const std::byte>(),
      std::span<const std::byte>(
          offsetBuffer.cesium.data.data(),
          offsetBuffer.cesium.data.size()),
      CesiumGltf::PropertyComponentType::None,
      CesiumGltf::PropertyComponentType::Uint32);

  return CesiumFeaturesMetadataUtility::makePropertyTableProperty(propertyView);
}

DotNet::CesiumForUnity::CesiumPropertyTableProperty
TestGltfModelImpl::AddFixedLengthArrayPropertyTableProperty(
    const DotNet::CesiumForUnity::TestGltfModel& model,
    const DotNet::System::Array1<double>& values,
    std::int64_t count) {
  int64_t numValues = values.Length();

  CesiumGltf::Buffer& buffer = this->_nativeModel.buffers.emplace_back();
  buffer.byteLength = numValues * sizeof(double);
  buffer.cesium.data.resize(buffer.byteLength);

  double* pValue = reinterpret_cast<double*>(buffer.cesium.data.data());
  for (int64_t i = 0; i < numValues; i++) {
    *pValue = values[i];
    pValue++;
  }

  CesiumGltf::PropertyTableProperty property;
  CesiumGltf::ClassProperty classProperty;
  classProperty.type = CesiumGltf::ClassProperty::Type::SCALAR;
  classProperty.componentType =
      CesiumGltf::ClassProperty::ComponentType::FLOAT64;
  classProperty.array = true;
  classProperty.count = count;

  CesiumGltf::PropertyTablePropertyView<CesiumGltf::PropertyArrayView<double>>
      propertyView(
          property,
          classProperty,
          numValues / count,
          std::span<const std::byte>(
              buffer.cesium.data.data(),
              buffer.cesium.data.size()));

  return CesiumFeaturesMetadataUtility::makePropertyTableProperty(propertyView);
}

DotNet::CesiumForUnity::CesiumPropertyTableProperty
TestGltfModelImpl::AddVariableLengthArrayPropertyTableProperty(
    const DotNet::CesiumForUnity::TestGltfModel& model,
    const DotNet::System::Array1<double>& values,
    const DotNet::System::Array1<std::uint16_t>& offsets) {
  int64_t size = offsets.Length() - 1;

  this->_nativeModel.buffers.emplace_back();
  size_t bufferIndex = this->_nativeModel.buffers.size() - 1;

  this->_nativeModel.buffers.emplace_back();
  size_t offsetBufferIndex = this->_nativeModel.buffers.size() - 1;

  CesiumGltf::Buffer& buffer = this->_nativeModel.buffers[bufferIndex];
  buffer.byteLength = values.Length() * sizeof(double);
  buffer.cesium.data.resize(buffer.byteLength);

  CesiumGltf::Buffer& offsetBuffer =
      this->_nativeModel.buffers[offsetBufferIndex];
  offsetBuffer.byteLength = offsets.Length() * sizeof(std::uint16_t);
  offsetBuffer.cesium.data.resize(offsetBuffer.byteLength);

  double* pValue = reinterpret_cast<double*>(buffer.cesium.data.data());
  for (int64_t i = 0; i < values.Length(); i++) {
    *pValue = values[i];
    pValue++;
  }

  std::uint16_t* pOffset =
      reinterpret_cast<std::uint16_t*>(offsetBuffer.cesium.data.data());
  for (int64_t i = 0; i < offsets.Length(); i++) {
    *pOffset = offsets[i];
    pOffset++;
  }

  CesiumGltf::PropertyTableProperty property;
  CesiumGltf::ClassProperty classProperty;
  classProperty.type = CesiumGltf::ClassProperty::Type::SCALAR;
  classProperty.componentType =
      CesiumGltf::ClassProperty::ComponentType::FLOAT64;
  classProperty.array = true;

  CesiumGltf::PropertyTablePropertyView<CesiumGltf::PropertyArrayView<double>>
      propertyView(
          property,
          classProperty,
          size,
          std::span<const std::byte>(
              buffer.cesium.data.data(),
              buffer.cesium.data.size()),
          std::span<const std::byte>(
              offsetBuffer.cesium.data.data(),
              offsetBuffer.cesium.data.size()),
          std::span<const std::byte>(),
          CesiumGltf::PropertyComponentType::Uint16,
          CesiumGltf::PropertyComponentType::None);

  return CesiumFeaturesMetadataUtility::makePropertyTableProperty(propertyView);
}

} // namespace CesiumForUnityNative
