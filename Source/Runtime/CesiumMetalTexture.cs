using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace CesiumForUnity
{
    // Only called by native plugins built with CESIUM_SHARED_METAL_TEXTURES.
    internal static class CesiumMetalTexture
    {
        private sealed class Lease
        {
            public Texture2D texture;
            public Action release;
            public GraphicsFence? fence;
        }

        private static readonly List<Lease> _leases = new List<Lease>();

        internal static bool enabled = true;
        internal static int pendingReleases => _leases.Count;

        // True once a plugin built with CESIUM_SHARED_METAL_TEXTURES has asked
        // for a texture, so tests can tell a plugin without the path apart.
        internal static bool requested { get; private set; }

        // Whether Unity renders with Metal and has graphics fences. Neither
        // changes while the app runs, so it is checked once.
        private static bool? _platformSupported;
        private static readonly Dictionary<TextureFormat, bool> _formatSupported = new Dictionary<TextureFormat, bool>();

        // Called by the plugin for every texture, so the answers are cached.
        public static bool CanShare(TextureFormat format)
        {
            requested = true;
            if (!enabled)
                return false;
            _platformSupported ??= SystemInfo.graphicsDeviceType == GraphicsDeviceType.Metal &&
                SystemInfo.supportsGraphicsFence;
            if (!_platformSupported.Value)
                return false;
            if (!_formatSupported.TryGetValue(format, out bool supported))
            {
                supported = SystemInfo.SupportsTextureFormat(format);
                _formatSupported[format] = supported;
            }
            return supported;
        }

        // A texture of Unity's, whose Metal device the plugin uses, including
        // on multi-GPU Macs. The plugin asks once and keeps the device.
        public static IntPtr GetDeviceTexture()
        {
            return Texture2D.whiteTexture.GetNativeTexturePtr();
        }

        public static Texture2D Wrap(int width, int height, TextureFormat format,
            bool mipmaps, bool linear, IntPtr native, Action release)
        {
            var texture = Texture2D.CreateExternalTexture(width, height, format, mipmaps, linear, native);
            if (!texture)
                return null;

            texture.hideFlags = HideFlags.HideAndDontSave;
            if (_leases.Count == 0)
            {
#if UNITY_EDITOR
                UnityEditor.EditorApplication.update += Collect;
#else
                Application.onBeforeRender += Collect;
#endif
            }
            _leases.Add(new Lease { texture = texture, release = release });
            return texture;
        }

        // Destroy is deferred. Fence only once Unity has destroyed the wrapper,
        // so the last draw using it is already in the graphics queue.
        private static void Collect()
        {
            for (int i = _leases.Count - 1; i >= 0; --i)
            {
                Lease lease = _leases[i];
                if (lease.texture)
                    continue;
                if (!lease.fence.HasValue)
                {
                    lease.fence = Graphics.CreateGraphicsFence(
                        GraphicsFenceType.CPUSynchronisation,
                        SynchronisationStageFlags.AllGPUOperations);
                    continue;
                }
                if (lease.fence.Value.passed)
                {
                    lease.release();
                    _leases.RemoveAt(i);
                }
            }
            if (_leases.Count == 0)
            {
#if UNITY_EDITOR
                UnityEditor.EditorApplication.update -= Collect;
#else
                Application.onBeforeRender -= Collect;
#endif
            }
        }
    }
}
