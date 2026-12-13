#if UNITY_EDITOR
using CesiumForUnity;
using NUnit.Framework;
using System;
using System.Collections;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

public class TestTerrainUpload
{
    // The pinned fixture is the western hemisphere root tile. Restrict the
    // terrain to level zero and imagery to level one so there is no network dependency.
    private const string Terrain =
        "Packages/com.cesium.unity/native~/extern/cesium-native/Cesium3DTilesSelection/test/data/quantized-mesh/tile.terrain";

    [UnityTest, Explicit("Requires the native test fixture and shared Metal textures")]
    public IEnumerator CompareRasterUploads()
    {
        bool previous = CesiumMetalTexture.enabled;
        string directory = Directory.CreateDirectory(Path.Combine(Application.temporaryCachePath,
            Guid.NewGuid().ToString())).FullName;
        try
        {
            File.Copy(Terrain, Path.Combine(directory, "tile.terrain"));
            File.WriteAllText(Path.Combine(directory, "layer.json"),
                @"{""format"":""quantized-mesh-1.0"",""version"":""1.0.0"",
                ""projection"":""EPSG:4326"",""scheme"":""tms"",""tiles"":[""tile.terrain""],
                ""minzoom"":0,""maxzoom"":0,""available"":[[{""startX"":0,""startY"":0,""endX"":0,""endY"":0}]]}");
            var image = new Texture2D(256, 256, TextureFormat.RGBA32, false);
            image.SetPixels32(Enumerable.Repeat(new Color32(190, 80, 10, 255), 256 * 256).ToArray());
            image.Apply();
            File.WriteAllBytes(Path.Combine(directory, "overlay.png"), image.EncodeToPNG());
            UnityEngine.Object.Destroy(image);

            foreach (bool shared in new[] { false, true })
            {
                CesiumMetalTexture.enabled = shared;
                for (int pass = 0; pass < 2; ++pass)
                {
                    Debug.Log($"CesiumTerrainStart,{shared},{pass}");
                    yield return Load(directory);
                    double end = Time.realtimeSinceStartupAsDouble + 10;
                    while (CesiumMetalTexture.pendingReleases != 0)
                    {
                        Assert.Less(Time.realtimeSinceStartupAsDouble, end);
                        yield return null;
                    }
                }
            }
        }
        finally
        {
            CesiumMetalTexture.enabled = previous;
            Directory.Delete(directory, true);
        }
    }

    private static IEnumerator Load(string directory)
    {
        var scene = SceneManager.CreateScene(Guid.NewGuid().ToString());
        var root = new GameObject("Quantized terrain");
        SceneManager.MoveGameObjectToScene(root, scene);
        AsyncOperation unload;
        try
        {
            root.AddComponent<CesiumGeoreference>().SetOriginLongitudeLatitudeHeight(-90, 0, 0);
            var camera = new GameObject().AddComponent<Camera>();
            camera.transform.SetParent(root.transform, false);
            camera.transform.localPosition = Vector3.up * 500000;
            camera.transform.localRotation = Quaternion.Euler(90, 0, 0);
            camera.farClipPlane = 15000000;
            var child = new GameObject();
            child.SetActive(false);
            child.transform.SetParent(root.transform, false);
            child.AddComponent<CesiumCameraManager>().additionalCameras.Add(camera);
            var tileset = child.AddComponent<Cesium3DTileset>();
            tileset.tilesetSource = CesiumDataSource.FromUrl;
            tileset.url = new Uri(Path.Combine(directory, "layer.json")).AbsoluteUri;
            tileset.createPhysicsMeshes = false;
            tileset.maximumScreenSpaceError = 100000;
            var overlay = child.AddComponent<CesiumUrlTemplateRasterOverlay>();
            overlay.projection = CesiumUrlTemplateRasterOverlayProjection.Geographic;
            overlay.templateUrl = new Uri(Path.Combine(directory, "overlay.png")).AbsoluteUri;
            overlay.maximumLevel = 1;
            child.SetActive(true);

            double deadline = Time.realtimeSinceStartupAsDouble + 20;
            Texture texture = null;
            while (!texture)
            {
                Assert.Less(Time.realtimeSinceStartupAsDouble, deadline, "Raster overlay did not attach");
                yield return null;
                texture = child.GetComponentsInChildren<MeshRenderer>(true)
                    .Select(r => r.sharedMaterial.GetTexture("_overlayTexture_0"))
                    .FirstOrDefault(t => t && t.width >= 256);
            }
            Assert.AreEqual(1 + Mathf.FloorToInt(Mathf.Log(Mathf.Max(texture.width, texture.height), 2)), texture.mipmapCount);
            Assert.AreEqual(TextureWrapMode.Clamp, texture.wrapMode);
            Assert.AreEqual(FilterMode.Trilinear, texture.filterMode);
            Assert.AreEqual(CesiumMetalTexture.enabled, CesiumMetalTexture.pendingReleases > 0);

            // Leave the tile visible for steady-state sampling. Some Editor
            // versions do not report GPU timings, so omit unavailable samples.
            var target = RenderTexture.GetTemporary(256, 256);
            try
            {
                SampleOverlay(texture, target);
                yield return MeasureSampling(texture, target);
                // Evict immediately after submitting another draw.
                Graphics.Blit(texture, target);
            }
            finally
            {
                RenderTexture.ReleaseTemporary(target);
            }
        }
        finally
        {
            unload = SceneManager.UnloadSceneAsync(scene);
        }
        yield return unload;
    }

    private static void SampleOverlay(Texture texture, RenderTexture target)
    {
        var previous = RenderTexture.active;
        var pixel = new Texture2D(1, 1, TextureFormat.RGBA32, false);
        try
        {
            Graphics.Blit(texture, target);
            RenderTexture.active = target;
            pixel.ReadPixels(new Rect(128, 128, 1, 1), 0, 0);
            Color sample = pixel.GetPixel(0, 0);
            Assert.Greater(sample.r, sample.g);
            Assert.Greater(sample.g, sample.b);
            Assert.AreEqual(1.0f, sample.a, 0.01f);
        }
        finally
        {
            RenderTexture.active = previous;
            UnityEngine.Object.Destroy(pixel);
        }
    }

    private static IEnumerator MeasureSampling(Texture texture, RenderTexture target)
    {
        var frame = new FrameTiming[1];
        int samples = 0;
        double gpu = 0;
        ulong lastFrame = 0;
        long peakResidentBytes = 0;
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        for (int i = 0; i < 1200 && samples < 60; ++i)
        {
            process.Refresh();
            peakResidentBytes = Math.Max(peakResidentBytes, process.WorkingSet64);
            Graphics.Blit(texture, target);
            FrameTimingManager.CaptureFrameTimings();
            yield return null;
            if (i >= 20 && FrameTimingManager.GetLatestTimings(1, frame) > 0 &&
                frame[0].frameStartTimestamp > lastFrame && frame[0].gpuFrameTime > 0)
            {
                lastFrame = frame[0].frameStartTimestamp;
                gpu += frame[0].gpuFrameTime;
                ++samples;
            }
        }
        Debug.Log($"CesiumTerrainMemory,{texture.width},{texture.height},{peakResidentBytes}");
        Debug.Log($"CesiumTerrainGpu,{CesiumMetalTexture.enabled},{samples},{(samples > 0 ? gpu / samples : double.NaN)}");
    }
}
#endif
