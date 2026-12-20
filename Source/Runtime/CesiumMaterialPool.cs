using System.Collections.Generic;
using UnityEngine;

#if UNITY_EDITOR
using UnityEditor;
#endif

namespace CesiumForUnity
{
    /// <summary>
    /// Supplies the per-primitive material instances used by tilesets. Every tile
    /// primitive needs its own instance because its textures and factors differ,
    /// but creating and destroying one per primitive as tiles stream in and out
    /// was costly. Released instances are kept per template and reset from the
    /// template when they are handed out again.
    /// </summary>
    internal static class CesiumMaterialPool
    {
        private const int MaximumPooledPerTemplate = 1000;

        private static Material _defaultTemplate;
        private static Material _unlitTemplate;

        // Instance -> the template it was made from, for every instance handed out
        // or pooled. Only these are pooled when released; any other material is destroyed.
        private static readonly Dictionary<Material, Material> _templates = new Dictionary<Material, Material>();
        private static readonly Dictionary<Material, Stack<Material>> _free = new Dictionary<Material, Stack<Material>>();

        /// <summary>
        /// Gets a material instance for a tile primitive, made from the tileset's
        /// opaque material, or from Cesium's default or unlit tileset material when
        /// the tileset has none.
        /// </summary>
        public static Material GetTilesetMaterial(Material opaqueMaterial, bool isUnlit)
        {
            Material template = opaqueMaterial;
            if (template == null)
            {
                if (isUnlit)
                {
                    if (_unlitTemplate == null)
                        _unlitTemplate = Resources.Load<Material>("CesiumUnlitTilesetMaterial");
                    template = _unlitTemplate;
                }
                else
                {
                    if (_defaultTemplate == null)
                        _defaultTemplate = Resources.Load<Material>("CesiumDefaultTilesetMaterial");
                    template = _defaultTemplate;
                }
            }

            return Get(template);
        }

        public static Material Get(Material template)
        {
            if (_free.TryGetValue(template, out Stack<Material> free))
            {
                while (free.Count > 0)
                {
                    Material pooled = free.Pop();
                    if (pooled == null)
                    {
                        _templates.Remove(pooled);
                        continue;
                    }

                    // Reset here rather than on release, so edits made to the template
                    // while the instance sat in the pool are picked up.
                    if (pooled.shader != template.shader)
                        pooled.shader = template.shader;
                    pooled.CopyPropertiesFromMaterial(template);
                    return pooled;
                }
            }

            // Copying through the constructor costs less than Instantiate: an
            // instantiated material defers part of the copy to its first read or
            // write, and the two together take longer.
            Material material = new Material(template);
            material.hideFlags = HideFlags.HideAndDontSave;
            _templates[material] = template;
            return material;
        }

        /// <summary>
        /// Returns a material to the pool, or destroys it if it did not come from
        /// the pool, its template is gone, or the pool for its template is full.
        /// The caller remains responsible for the textures it assigned.
        /// </summary>
        public static void Release(Material material)
        {
            if (material == null)
                return;

            if (!_templates.TryGetValue(material, out Material template) || template == null)
            {
                _templates.Remove(material);
                UnityLifetime.Destroy(material);
                return;
            }

            if (!_free.TryGetValue(template, out Stack<Material> free))
            {
                free = new Stack<Material>();
                _free.Add(template, free);
            }

            if (free.Count >= MaximumPooledPerTemplate)
            {
                _templates.Remove(material);
                UnityLifetime.Destroy(material);
                return;
            }

            free.Push(material);
        }

        /// <summary>
        /// Destroys every pooled instance. Instances still in use stay tracked and
        /// are pooled again when released.
        /// </summary>
        public static void Clear()
        {
            foreach (Stack<Material> free in _free.Values)
            {
                foreach (Material material in free)
                {
                    _templates.Remove(material);
                    if (material != null)
                        UnityLifetime.Destroy(material);
                }
            }
            _free.Clear();

            // Forget instances Unity destroyed without them being released, such as
            // when a scene is unloaded.
            List<Material> destroyed = null;
            foreach (Material material in _templates.Keys)
            {
                if (material == null)
                    (destroyed ??= new List<Material>()).Add(material);
            }
            if (destroyed != null)
            {
                foreach (Material material in destroyed)
                    _templates.Remove(material);
            }
        }

        internal static int CountInactive
        {
            get
            {
                int count = 0;
                foreach (Stack<Material> free in _free.Values)
                    count += free.Count;
                return count;
            }
        }

#if UNITY_EDITOR
        [InitializeOnLoadMethod]
        private static void RegisterPlayModeCleanup()
        {
            EditorApplication.playModeStateChanged += _ => Clear();
        }
#endif
    }
}
