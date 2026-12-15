using CesiumForUnity;
using NUnit.Framework;
using System.Collections;
using UnityEngine;
using UnityEngine.TestTools;

public class TestCesiumMaterialPool
{
    private static Material CreateTemplate()
    {
        Material template = Object.Instantiate(Resources.Load<Material>("CesiumDefaultTilesetMaterial"));
        template.SetVector("_baseColorFactor", new Vector4(0.25f, 0.25f, 0.25f, 1.0f));
        return template;
    }

    [Test]
    public void ReusesReleasedInstanceResetFromTheTemplate()
    {
        Material template = CreateTemplate();
        Material first = CesiumMaterialPool.GetTilesetMaterial(template, false);
        Assert.AreNotSame(template, first);
        Assert.AreEqual(HideFlags.HideAndDontSave, first.hideFlags);

        Texture2D texture = new Texture2D(1, 1);
        first.SetTexture("_baseColorTexture", texture);
        first.SetVector("_baseColorFactor", new Vector4(0.75f, 0.75f, 0.75f, 1.0f));
        CesiumMaterialPool.Release(first);

        // The template changes while the instance is pooled.
        template.SetVector("_baseColorFactor", new Vector4(0.5f, 0.5f, 0.5f, 1.0f));

        Material second = CesiumMaterialPool.GetTilesetMaterial(template, false);
        Assert.AreSame(first, second);
        Assert.AreEqual(new Vector4(0.5f, 0.5f, 0.5f, 1.0f), second.GetVector("_baseColorFactor"));
        Assert.AreEqual(template.GetTexture("_baseColorTexture"), second.GetTexture("_baseColorTexture"));

        CesiumMaterialPool.Release(second);
        CesiumMaterialPool.Clear();
        Object.DestroyImmediate(texture);
        Object.DestroyImmediate(template);
    }

    [Test]
    public void UsesTheDefaultTemplatesWithoutAnOpaqueMaterial()
    {
        Material lit = CesiumMaterialPool.GetTilesetMaterial(null, false);
        Material unlit = CesiumMaterialPool.GetTilesetMaterial(null, true);
        Assert.AreEqual(Resources.Load<Material>("CesiumDefaultTilesetMaterial").shader, lit.shader);
        Assert.AreEqual(Resources.Load<Material>("CesiumUnlitTilesetMaterial").shader, unlit.shader);
        CesiumMaterialPool.Release(lit);
        CesiumMaterialPool.Release(unlit);
        CesiumMaterialPool.Clear();
    }

    // Destruction is deferred to the end of the frame in Play Mode.
    [UnityTest]
    public IEnumerator DestroysMaterialsItCannotPool()
    {
        // A material that did not come from the pool.
        Material foreign = CreateTemplate();
        CesiumMaterialPool.Release(foreign);

        // An instance whose template has since been destroyed.
        Material template = CreateTemplate();
        Material instance = CesiumMaterialPool.GetTilesetMaterial(template, false);
        Object.DestroyImmediate(template);
        int pooledBefore = CesiumMaterialPool.CountInactive;
        CesiumMaterialPool.Release(instance);
        Assert.AreEqual(pooledBefore, CesiumMaterialPool.CountInactive);

        yield return null;
        Assert.IsTrue(foreign == null);
        Assert.IsTrue(instance == null);
    }

    [UnityTest]
    public IEnumerator ClearDestroysPooledInstances()
    {
        Material template = CreateTemplate();
        Material instance = CesiumMaterialPool.GetTilesetMaterial(template, false);
        CesiumMaterialPool.Release(instance);
        Assert.IsTrue(instance != null);

        CesiumMaterialPool.Clear();
        Assert.AreEqual(0, CesiumMaterialPool.CountInactive);
        yield return null;
        Assert.IsTrue(instance == null);
        Object.DestroyImmediate(template);
    }
}
