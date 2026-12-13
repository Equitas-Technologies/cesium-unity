using CesiumForUnity;
using NUnit.Framework;
using System.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

public class TestPrimitiveBatch
{
    [UnityTest]
    public IEnumerator CreatesOnlyRequestedObjectsInAdditiveScene()
    {
        var scene = SceneManager.CreateScene("Primitive batching");
        var tileset = new GameObject();
        SceneManager.MoveGameObjectToScene(tileset, scene);
        bool previous = Helpers.batchPrimitives;
        try
        {
            Helpers.batchPrimitives = true;
            Assert.IsNull(Helpers.CreatePrimitiveBatch(tileset, 0));
            Assert.IsNull(Helpers.CreatePrimitiveBatch(tileset, 1));
            var batch = Helpers.CreatePrimitiveBatch(tileset, 64);
            Assert.AreEqual(64, batch.Length);
            Assert.AreEqual(65, scene.rootCount);
            CollectionAssert.AllItemsAreUnique(batch);
            foreach (GameObject primitive in batch)
            {
                Assert.AreEqual(scene, primitive.scene);
                Assert.IsTrue(primitive.activeSelf);
                Assert.AreEqual(1, primitive.GetComponents<Component>().Length);
            }
        }
        finally
        {
            Helpers.batchPrimitives = previous;
            SceneManager.UnloadSceneAsync(scene);
        }
        yield return null;
    }
}
