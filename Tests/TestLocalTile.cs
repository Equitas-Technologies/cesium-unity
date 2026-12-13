#if UNITY_EDITOR || UNITY_STANDALONE
using CesiumForUnity;
using NUnit.Framework;
using System;
using System.Collections;
using System.IO;
using System.Linq;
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
        {'attributes':{'POSITION':0,'NORMAL':99,'TEXCOORD_0':99,'_CESIUMOVERLAY_0':99,'TEXCOORD_1':6},'material':1}";

    private static void WriteTile(string directory, string primitives)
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

    private static IEnumerator Load(bool batch, int count)
    {
        bool previous = Helpers.batchPrimitives;
        string path = Directory.CreateDirectory(Path.Combine(Application.temporaryCachePath,
            Guid.NewGuid().ToString())).FullName;
        var scene = SceneManager.CreateScene("Local tile");
        var root = new GameObject("Local tile test");
        SceneManager.MoveGameObjectToScene(root, scene);
        int before = Resources.FindObjectsOfTypeAll<Gsplat.GsplatAssetSpark>().Length;
        try
        {
            Helpers.batchPrimitives = batch;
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
            child.SetActive(true);
            double end = Time.realtimeSinceStartupAsDouble + 15;
            while (!tile && Time.realtimeSinceStartupAsDouble < end)
                yield return null;
            Assert.IsNotNull(tile);
            Assert.AreEqual(scene, tile.scene);
            Assert.AreEqual(count == 0 ? 3 : count, tile.transform.childCount);
            if (count == 0)
            {
                var meshes = tile.GetComponentsInChildren<MeshFilter>(true);
                Assert.AreEqual(2, meshes.Length);
                foreach (var filter in meshes)
                {
                    Assert.AreEqual(3, filter.sharedMesh.normals.Length);
                    Assert.AreEqual(3, filter.sharedMesh.uv.Length);
                    Assert.AreEqual(0, filter.sharedMesh.uv2.Length);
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
            SceneManager.UnloadSceneAsync(scene);
            Directory.Delete(path, true);
        }
    }
}
#endif
