#if UNITY_EDITOR || UNITY_STANDALONE
using CesiumForUnity;
using NUnit.Framework;
using System;
using System.Collections;
using System.IO;
using System.Linq;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

// No ion credentials or remote tiles. Exercise the real worker, mesh upload,
// material fallback, and main-thread scene traversal together.
public class TestLocalTile
{
    private const string Tileset = @"{
      'asset':{'version':'1.1'},'geometricError':100,
      'root':{'geometricError':0,'refine':'REPLACE',
      'transform':[1,0,0,0,0,1,0,0,0,0,1,0,6378137,0,0,1],
      'boundingVolume':{'sphere':[0,0,0,100]},
      'content':{'uri':'tile.glb'}}}";

    private const string Triangle = @"{'attributes':{'POSITION':0},'indices':1}";
    private const string Mixed = @"{'attributes':{'POSITION':0},'indices':2},
        {'attributes':{'POSITION':0},'indices':3},
        {'mode':0,'attributes':{'POSITION':0},'extensions':{'KHR_gaussian_splatting':{}}},
        {'attributes':{'POSITION':0,'NORMAL':4,'TEXCOORD_0':5,'_CESIUMOVERLAY_0':5,'TEXCOORD_1':6},'indices':1,'material':0},
        {'mode':0,'attributes':{'POSITION':0,'COLOR_0':7,'KHR_gaussian_splatting:ROTATION':7,'KHR_gaussian_splatting:SCALE':8},'extensions':{'KHR_gaussian_splatting':{}}},
        {'attributes':{'POSITION':0,'NORMAL':4,'TEXCOORD_0':5,'_CESIUMOVERLAY_0':5,'TEXCOORD_1':6},'material':0},
        {'attributes':{'POSITION':0,'NORMAL':99,'TEXCOORD_0':99,'_CESIUMOVERLAY_0':99,'TEXCOORD_1':6},'indices':1,'material':1},
        {'attributes':{'POSITION':0,'NORMAL':99,'TEXCOORD_0':99,'_CESIUMOVERLAY_0':99,'TEXCOORD_1':6},'material':1}";

    private static void WriteTile(string directory, string primitives, string texture = null)
    {
        File.WriteAllText(Path.Combine(directory, "tileset.json"), Tileset.Replace('\'', '"'));
        const string model = @"{
          'asset':{'version':'2.0'},'scene':0,'scenes':[{'nodes':[0]}],'nodes':[{'mesh':0}],
          'buffers':[{'byteLength':160}],'bufferViews':[{'buffer':0,'byteLength':160}],
          'accessors':[
            {'bufferView':0,'componentType':5126,'count':3,'type':'VEC3','min':[0,0,0],'max':[1,1,0]},
            {'bufferView':0,'byteOffset':36,'componentType':5123,'count':3,'type':'SCALAR'},
            {'bufferView':0,'byteOffset':36,'componentType':5123,'count':4,'type':'SCALAR'},
            {'bufferView':0,'byteOffset':42,'componentType':5123,'count':3,'type':'SCALAR'},
            {'bufferView':0,'componentType':5126,'count':2,'type':'VEC3'},
            {'bufferView':0,'componentType':5126,'count':2,'type':'VEC2'},
            {'bufferView':0,'byteOffset':48,'componentType':5126,'count':3,'type':'VEC2'},
            {'bufferView':0,'byteOffset':72,'componentType':5126,'count':3,'type':'VEC4'},
            {'bufferView':0,'byteOffset':120,'componentType':5126,'count':3,'type':'VEC3'}],
          'images':[{'uri':'data:image/png;base64,AQIDBA=='}],'samplers':[{'minFilter':9987}],
          'textures':[{'source':0,'sampler':0},{'source':0}],
          'materials':[{'pbrMetallicRoughness':{'baseColorTexture':{'index':0,'texCoord':1}}},
                       {'pbrMetallicRoughness':{'baseColorTexture':{'index':1,'texCoord':1}}}],
          'meshes':[{'primitives':[PRIMITIVES]}]}";
        string json = model.Replace("PRIMITIVES", primitives).Replace('\'', '"');
        if (texture != null)
            json = json.Replace("data:image/png;base64,AQIDBA==", texture);
        json = json.PadRight((json.Length + 3) & ~3);
        using var writer = new BinaryWriter(File.Create(Path.Combine(directory, "tile.glb")));
        writer.Write(0x46546C67);
        writer.Write(2);
        writer.Write(28 + json.Length + 160);
        writer.Write(json.Length);
        writer.Write(0x4E4F534A);
        writer.Write(System.Text.Encoding.UTF8.GetBytes(json));
        writer.Write(160);
        writer.Write(0x004E4942);
        foreach (float f in new float[] { 0,0,0, 1,0,0, 0,1,0 })
            writer.Write(f);
        foreach (ushort index in new ushort[] { 0,1,2, 0,1,3 })
            writer.Write(index);
        foreach (float f in new float[] { 0,0, 1,0, 0,1, 0,0,0,1, 0,0,0,1, 0,0,0,1 })
            writer.Write(f);
        for (int i = 0; i < 10; i++)
            writer.Write(1.0f);
    }

    [UnityTest]
    public IEnumerator MalformedNeighborsDoNotHideValidMeshesAndSplats()
    {
        return Load(true, 0);
    }

    [UnityTest, Explicit("Run with CESIUM_PROFILE_UPLOADS in an isolated player or Editor")]
    public IEnumerator ProfileBatches()
    {
        foreach (int count in new[] { 4, 256 })
        {
            for (int repeat = 0; repeat < 6; ++repeat)
            {
                yield return Load(false, count);
                yield return Load(true, count);
            }
        }
    }

    [UnityTest, Explicit("Requires the shared Metal texture prototype")]
    public IEnumerator ProfileMetalEviction()
    {
        return ProfileTexture(null);
    }

    [UnityTest, Explicit("Requires shared Metal textures, ASTC and the Cesium Native test data")]
    public IEnumerator ProfileKtxEviction()
    {
        const string fixture = "Packages/com.cesium.unity/native~/extern/cesium-native/CesiumImage/test/data/ktx2/kota-mipmaps.ktx2";
        Assert.IsTrue(File.Exists(fixture));
        return ProfileTexture(fixture);
    }

    private static IEnumerator ProfileTexture(string fixture)
    {
        bool previous = CesiumMetalTexture.enabled;
        try
        {
            for (int repeat = 0; repeat < 6; ++repeat)
            {
                foreach (bool shared in new[] { false, true })
                {
                    CesiumMetalTexture.enabled = shared;
                    yield return Load(false, 1, fixture);
                    double end = Time.realtimeSinceStartupAsDouble + 10;
                    while (CesiumMetalTexture.pendingReleases > 0)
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
        }
    }

    // Tile primitives get pooled material instances: one per primitive while
    // loaded, returned to the pool when the tileset unloads, and reused by the
    // next load. Moving the origin re-places every primitive from its anchor.
    [UnityTest]
    public IEnumerator TilePrimitivesReusePooledMaterialsAndFollowTheOrigin()
    {
        bool previous = Helpers.batchPrimitives;
        string path = Directory.CreateDirectory(Path.Combine(Application.temporaryCachePath,
            Guid.NewGuid().ToString())).FullName;
        var root = new GameObject("Pooled material test");
        try
        {
            Helpers.batchPrimitives = false;
            CesiumMaterialPool.Clear();
            WriteTile(path, string.Join(",", Enumerable.Repeat(Triangle, 3)));
            var georeference = root.AddComponent<CesiumGeoreference>();
            georeference.SetOriginLongitudeLatitudeHeight(0, 0, 0);
            var camera = new GameObject().AddComponent<Camera>();
            camera.transform.SetParent(root.transform, false);
            camera.transform.localPosition = new Vector3(0, 0, -5);
            var child = new GameObject();
            child.SetActive(false);
            child.transform.SetParent(root.transform, false);
            child.AddComponent<CesiumCameraManager>().additionalCameras.Add(camera);
            var tileset = child.AddComponent<Cesium3DTileset>();
            tileset.tilesetSource = CesiumDataSource.FromUrl;
            tileset.url = new Uri(Path.Combine(path, "tileset.json")).AbsoluteUri;
            tileset.createPhysicsMeshes = false;
            GameObject tile = null;
            tileset.OnTileGameObjectCreated += go => tile = go;

            IEnumerator WaitForTile()
            {
                tile = null;
                child.SetActive(true);
                double end = Time.realtimeSinceStartupAsDouble + 15;
                while (!tile && Time.realtimeSinceStartupAsDouble < end)
                    yield return null;
                Assert.IsNotNull(tile);
            }

            yield return WaitForTile();
            Material[] first = tile.GetComponentsInChildren<MeshRenderer>(true)
                .Select(renderer => renderer.sharedMaterial).ToArray();
            Assert.AreEqual(3, first.Length);
            Assert.AreEqual(3, first.Distinct().Count(), "Each primitive needs its own instance.");
            foreach (Material material in first)
                Assert.AreEqual(HideFlags.HideAndDontSave, material.hideFlags);

            // Moving the origin places each primitive from its unchanged globe-fixed matrix.
            georeference.SetOriginLongitudeLatitudeHeight(0.0001, 0.0001, 25.0);
            foreach (var anchor in tile.GetComponentsInChildren<CesiumGlobeAnchor>(true))
            {
                double4x4 anchorToLocal = math.mul(georeference.ecefToLocalMatrix, anchor.localToGlobeFixedMatrix);
                Vector3 expected = new Vector3(
                    (float)anchorToLocal.c3.x, (float)anchorToLocal.c3.y, (float)anchorToLocal.c3.z);
                Assert.Less((anchor.transform.localPosition - expected).magnitude, 1e-3f);
            }

            // Unloading returns every instance to the pool instead of destroying it.
            child.SetActive(false);
            yield return null;
            Assert.AreEqual(3, CesiumMaterialPool.CountInactive);
            foreach (Material material in first)
                Assert.IsTrue(material != null);

            // The next load reuses them.
            yield return WaitForTile();
            Material[] second = tile.GetComponentsInChildren<MeshRenderer>(true)
                .Select(renderer => renderer.sharedMaterial).ToArray();
            CollectionAssert.AreEquivalent(first, second);
            Assert.AreEqual(0, CesiumMaterialPool.CountInactive);
        }
        finally
        {
            Helpers.batchPrimitives = previous;
            UnityEngine.Object.Destroy(root);
            Directory.Delete(path, true);
        }
        yield return null;
        CesiumMaterialPool.Clear();
    }

    // Tile colliders are cooked with the tileset's options, and the default
    // matches Unity's own default for a new MeshCollider.
    [UnityTest]
    public IEnumerator TileCollidersUseTheTilesetCookingOptions()
    {
        bool previous = Helpers.batchPrimitives;
        string path = Directory.CreateDirectory(Path.Combine(Application.temporaryCachePath,
            Guid.NewGuid().ToString())).FullName;
        var root = new GameObject("Cooking options test");
        try
        {
            var probe = new GameObject("Default collider").AddComponent<MeshCollider>();
            var defaults = probe.cookingOptions;
            UnityEngine.Object.Destroy(probe.gameObject);

            Helpers.batchPrimitives = false;
            WriteTile(path, string.Join(",", Enumerable.Repeat(Triangle, 2)));
            root.AddComponent<CesiumGeoreference>().SetOriginLongitudeLatitudeHeight(0, 0, 0);
            var camera = new GameObject().AddComponent<Camera>();
            camera.transform.SetParent(root.transform, false);
            camera.transform.localPosition = new Vector3(0, 0, -5);
            var child = new GameObject();
            child.SetActive(false);
            child.transform.SetParent(root.transform, false);
            child.AddComponent<CesiumCameraManager>().additionalCameras.Add(camera);
            var tileset = child.AddComponent<Cesium3DTileset>();
            Assert.AreEqual(defaults, tileset.physicsMeshCookingOptions);

            tileset.tilesetSource = CesiumDataSource.FromUrl;
            tileset.url = new Uri(Path.Combine(path, "tileset.json")).AbsoluteUri;
            tileset.createPhysicsMeshes = true;
            tileset.physicsMeshCookingOptions = MeshColliderCookingOptions.UseFastMidphase;
            GameObject tile = null;
            tileset.OnTileGameObjectCreated += go => tile = go;
            child.SetActive(true);
            double end = Time.realtimeSinceStartupAsDouble + 15;
            while (!tile && Time.realtimeSinceStartupAsDouble < end)
                yield return null;
            Assert.IsNotNull(tile);

            MeshCollider[] colliders = tile.GetComponentsInChildren<MeshCollider>(true);
            Assert.AreEqual(2, colliders.Length);
            foreach (MeshCollider collider in colliders)
            {
                Assert.AreEqual(MeshColliderCookingOptions.UseFastMidphase, collider.cookingOptions);
                Assert.IsNotNull(collider.sharedMesh);
                Assert.AreSame(collider.GetComponent<MeshFilter>().sharedMesh, collider.sharedMesh);
            }
        }
        finally
        {
            Helpers.batchPrimitives = previous;
            UnityEngine.Object.Destroy(root);
            Directory.Delete(path, true);
        }
        yield return null;
    }

    private static IEnumerator Load(bool batch, int count, string fixture = null)
    {
        bool previous = Helpers.batchPrimitives;
        string path = Directory.CreateDirectory(Path.Combine(Application.temporaryCachePath,
            Guid.NewGuid().ToString())).FullName;
        var scene = SceneManager.CreateScene("Local tile " + Path.GetFileName(path));
        AsyncOperation unload;
        var root = new GameObject("Local tile test");
        SceneManager.MoveGameObjectToScene(root, scene);
        int before = Resources.FindObjectsOfTypeAll<Gsplat.GsplatAssetSpark>().Length;
        try
        {
            Helpers.batchPrimitives = batch;
            if (count == 1)
            {
                string file = fixture == null ? "texture.png" : "texture.ktx2";
                if (fixture != null)
                    File.Copy(fixture, Path.Combine(path, file));
                else
                {
                    var texture = new Texture2D(1024, 1024, TextureFormat.RGBA32, false);
                    var pixels = texture.GetRawTextureData<Color32>();
                    for (int i = 0; i < pixels.Length; ++i)
                        pixels[i] = new Color32(255, 32, 64, 255);
                    File.WriteAllBytes(Path.Combine(path, "texture.png"), texture.EncodeToPNG());
                    UnityEngine.Object.Destroy(texture);
                }
                WriteTile(path, @"{'attributes':{'POSITION':0,'TEXCOORD_1':6},'indices':1,'material':0}", file);
            }
            else
                WriteTile(path, count == 0 ? Mixed : string.Join(",", Enumerable.Repeat(Triangle, count)));
            root.AddComponent<CesiumGeoreference>().SetOriginLongitudeLatitudeHeight(0, 0, 0);
            var camera = new GameObject().AddComponent<Camera>();
            camera.transform.SetParent(root.transform, false);
            camera.transform.localPosition = new Vector3(0, 0, -5);
            var child = new GameObject();
            child.SetActive(false);
            child.transform.SetParent(root.transform, false);
            var manager = child.AddComponent<CesiumCameraManager>();
            manager.additionalCameras.Add(camera);
            var tileset = child.AddComponent<Cesium3DTileset>();
            tileset.tilesetSource = CesiumDataSource.FromUrl;
            tileset.url = new Uri(Path.Combine(path, "tileset.json")).AbsoluteUri;
            tileset.createPhysicsMeshes = false;
            GameObject tile = null;
            tileset.OnTileGameObjectCreated += go => tile = go;
            if (count == 0)
                LogAssert.Expect(LogType.Error, "Mesh primitive has no 'KHR_gaussian_splatting:SH_DEGREE_0_COEF_0' attribute and no 'COLOR_0' fallback");
            double maxFrame = 0;
            double last = Time.realtimeSinceStartupAsDouble;
            child.SetActive(true);
            double end = Time.realtimeSinceStartupAsDouble + 15;
            while (!tile && Time.realtimeSinceStartupAsDouble < end)
            {
                yield return null;
                double now = Time.realtimeSinceStartupAsDouble;
                maxFrame = Math.Max(maxFrame, now - last);
                last = now;
            }
            Debug.Log($"CesiumTileFrame,{count},{batch},{maxFrame * 1000:F3}");
            Assert.IsNotNull(tile);
            Assert.AreEqual(scene, tile.scene);
            Assert.AreEqual(count == 0 ? 5 : count, tile.transform.childCount);
            if (count > 1)
            {
                // Sample after the timed interval. Keep readable buffer bytes
                // separate from Unity's total allocation for the mesh objects.
                long readableBytes = 0, meshBytes = 0;
                foreach (var filter in tile.GetComponentsInChildren<MeshFilter>(true))
                {
                    Mesh mesh = filter.sharedMesh;
                    meshBytes += UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(mesh);
                    if (!mesh.isReadable)
                        continue;
                    for (int stream = 0; stream < mesh.vertexBufferCount; ++stream)
                        readableBytes += (long)mesh.GetVertexBufferStride(stream) * mesh.vertexCount;
                    int stride = mesh.indexFormat == UnityEngine.Rendering.IndexFormat.UInt16 ? 2 : 4;
                    readableBytes += (long)mesh.GetIndexCount(0) * stride;
                }
                Debug.Log($"CesiumMeshMemory,{count},{batch},{readableBytes},{meshBytes}");
            }
            if (count == 1)
            {
                var material = tile.GetComponentInChildren<MeshRenderer>(true).sharedMaterial;
                Texture uploaded = material.GetTexture("_baseColorTexture");
                Assert.IsNotNull(uploaded);
                Assert.AreEqual(fixture == null ? 11 : 9, uploaded.mipmapCount);
                if (fixture != null)
                    Assert.AreEqual(TextureFormat.ASTC_4x4, ((Texture2D)uploaded).format);
                if (CesiumMetalTexture.enabled && !CesiumMetalTexture.requested)
                    Assert.Ignore("The native plugin was built without CESIUM_SHARED_METAL_TEXTURES");
                Assert.AreEqual(CesiumMetalTexture.enabled ? 1 : 0, CesiumMetalTexture.pendingReleases);
                // Submit a draw, then evict without waiting for GPU completion.
                var target = RenderTexture.GetTemporary(64, 64);
                Graphics.Blit(uploaded, target);
                RenderTexture.ReleaseTemporary(target);
            }
            if (count == 0)
            {
                var meshes = tile.GetComponentsInChildren<MeshFilter>(true);
                Assert.AreEqual(4, meshes.Length);
                foreach (var filter in meshes)
                {
                    Assert.AreEqual(3, filter.sharedMesh.normals.Length);
                    foreach (var normal in filter.sharedMesh.normals)
                        Assert.AreEqual(1.0f, Mathf.Abs(normal.z), 0.00001f);
                    Assert.AreEqual(3, filter.sharedMesh.uv.Length);
                    Assert.AreEqual(0, filter.sharedMesh.uv2.Length);

                    // Bounds and the vertex range come from the worker thread,
                    // so check them against the vertices Unity actually holds.
                    Mesh mesh = filter.sharedMesh;
                    Vector3[] vertices = mesh.vertices;
                    var expected = new Bounds(vertices[0], Vector3.zero);
                    foreach (var vertex in vertices)
                        expected.Encapsulate(vertex);
                    var subMesh = mesh.GetSubMesh(0);
                    Assert.AreEqual(0, subMesh.firstVertex);
                    Assert.AreEqual(mesh.vertexCount, subMesh.vertexCount);
                    foreach (var actual in new[] { mesh.bounds, subMesh.bounds })
                    {
                        Assert.Less((actual.center - expected.center).magnitude, 1e-6f);
                        Assert.Less((actual.extents - expected.extents).magnitude, 1e-6f);
                    }
                }
                var splat = tile.GetComponentInChildren<Gsplat.GsplatRenderer>(true);
                Assert.AreEqual(3, splat.GsplatAsset.SplatCount);
                yield return null;
                Assert.AreEqual(before + 1, Resources.FindObjectsOfTypeAll<Gsplat.GsplatAssetSpark>().Length);
            }
        }
        finally
        {
            Helpers.batchPrimitives = previous;
            unload = SceneManager.UnloadSceneAsync(scene);
            Directory.Delete(path, true);
        }
        yield return unload;
    }
}
#endif
