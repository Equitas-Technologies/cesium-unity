using CesiumForUnity;
using NUnit.Framework;
using System.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

// Outside Play mode, Cesium3DTileset adds a native callback to
// EditorApplication.update in OnEnable and removes it in OnDisable. Unity
// invokes a snapshot of that multicast delegate, so a tileset disabled by an
// earlier handler in the same pass still has its callback invoked afterwards.
// Edit Mode [UnityTest] bodies are stepped from EditorApplication.update, and
// the runner's handler precedes the tileset's, so each test below changes the
// tileset from inside an update pass, ahead of the tileset's own callback.
// A failure shows up as an exception logged by Unity: ObjectDisposedException
// from the delegate wrapper, or an error from updating a disabled tileset.
public class TestCesium3DTilesetEditorUpdate
{
    private static Cesium3DTileset CreateTileset()
    {
        Assert.IsFalse(EditorApplication.isPlaying);
        GameObject go = new GameObject("Editor Update Tileset");
        Cesium3DTileset tileset = go.AddComponent<Cesium3DTileset>();
        // Keep the tileset from loading anything; the callback is still invoked.
        tileset.suspendUpdate = true;
        return tileset;
    }

    [UnityTest]
    public IEnumerator DisablingDuringEditorUpdate()
    {
        Cesium3DTileset tileset = CreateTileset();
        yield return null;

        tileset.enabled = false;
        yield return null;
        yield return null;

        Object.DestroyImmediate(tileset.gameObject);
    }

    [UnityTest]
    public IEnumerator DestroyingDuringEditorUpdate()
    {
        Cesium3DTileset tileset = CreateTileset();
        yield return null;

        Object.DestroyImmediate(tileset.gameObject);
        yield return null;
        yield return null;
    }

    [UnityTest]
    public IEnumerator DisablingAndReenablingDuringEditorUpdate()
    {
        Cesium3DTileset tileset = CreateTileset();
        yield return null;

        tileset.enabled = false;
        tileset.enabled = true;
        yield return null;
        yield return null;

        Object.DestroyImmediate(tileset.gameObject);
    }

    [UnityTest]
    public IEnumerator RepeatedlyTogglingAndDestroyingDuringEditorUpdate()
    {
        for (int i = 0; i < 10; ++i)
        {
            Cesium3DTileset tileset = CreateTileset();
            yield return null;

            tileset.enabled = false;
            yield return null;

            tileset.enabled = true;
            yield return null;

            tileset.gameObject.SetActive(false);
            tileset.gameObject.SetActive(true);
            Object.DestroyImmediate(tileset.gameObject);
            yield return null;
        }
    }
}
