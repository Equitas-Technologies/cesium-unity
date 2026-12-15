using Reinterop;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace CesiumForUnity
{
    /// <summary>
    /// Represents a parsed GeoJSON document.
    /// </summary>
    /// <remarks>
    /// A GeoJSON document contains a hierarchy of GeoJSON objects starting
    /// with a root object. This class provides methods to load GeoJSON from
    /// various sources and access the parsed content.
    /// </remarks>
    [ReinteropNativeImplementation(
        "CesiumForUnityNative::CesiumGeoJsonDocumentImpl",
        "CesiumGeoJsonDocumentImpl.h")]
    public partial class CesiumGeoJsonDocument
    {
        /// <summary>
        /// Internal constructor used by native code.
        /// </summary>
        internal CesiumGeoJsonDocument()
        {
            CreateImplementation();
        }
        /// <summary>
        /// Checks whether this GeoJSON document is valid.
        /// </summary>
        /// <returns>True if the document is valid and has been successfully parsed; false otherwise.</returns>
        public partial bool IsValid();

        /// <summary>
        /// Gets the root object of this GeoJSON document.
        /// </summary>
        /// <returns>The root GeoJSON object, or null if the document is invalid.</returns>
        public partial CesiumGeoJsonObject GetRootObject();

        /// <summary>
        /// Parses a GeoJSON document from a string.
        /// </summary>
        /// <param name="geoJsonString">The GeoJSON string to parse.</param>
        /// <returns>A new CesiumGeoJsonDocument, or null if parsing failed.</returns>
        public static CesiumGeoJsonDocument Parse(string geoJsonString)
        {
            var document = new CesiumGeoJsonDocument();
            if (document.ParseInternal(geoJsonString))
            {
                return document;
            }
            return null;
        }

        /// <summary>
        /// Internal method to parse GeoJSON string into this document.
        /// </summary>
        internal partial bool ParseInternal(string geoJsonString);

        /// <summary>
        /// Loads a GeoJSON document from a URL asynchronously.
        /// </summary>
        /// <param name="url">The URL to load the GeoJSON from.</param>
        /// <returns>A task that resolves to the loaded CesiumGeoJsonDocument, or null if loading failed.</returns>
        public static Task<CesiumGeoJsonDocument> LoadFromUrlAsync(string url)
        {
            return StartLoad(callback => LoadFromUrl(url, callback));
        }

        // Other initialization callbacks can request documents before ours
        // runs. Publish the thread and context together with draining the queue.
        internal sealed class LoadDispatcher
        {
            private readonly object _lock = new object();
            private List<SendOrPostCallback> _pending;
            private SynchronizationContext _context;
            private int _thread;

            internal void Capture()
            {
                var context = SynchronizationContext.Current;
                if (context == null)
                    return;

                List<SendOrPostCallback> pending;
                lock (_lock)
                {
                    _thread = Thread.CurrentThread.ManagedThreadId;
                    _context = context;
                    pending = _pending;
                    _pending = null;
                }

                // Let Unity finish initialization before starting native requests.
                if (pending != null)
                    foreach (var begin in pending)
                        context.Post(begin, context);
            }

            private void Dispatch(SendOrPostCallback begin)
            {
                SynchronizationContext context;
                bool onMainThread;
                lock (_lock)
                {
                    context = _context;
                    if (context == null)
                    {
                        _pending ??= new List<SendOrPostCallback>();
                        _pending.Add(begin);
                        return;
                    }
                    onMainThread = Thread.CurrentThread.ManagedThreadId == _thread;
                }

                if (onMainThread)
                    begin(context);
                else
                    context.Post(begin, context);
            }

            // Both startup and dispatch can touch Unity objects.
            internal Task<CesiumGeoJsonDocument> StartLoad(Action<Action<CesiumGeoJsonDocument>> start)
            {
                var completion = new TaskCompletionSource<CesiumGeoJsonDocument>();
                void Begin(object state)
                {
                    try
                    {
                        start(document => completion.TrySetResult(document));
#if !UNITY_EDITOR
                        // The Editor already ticks Cesium. Standalone players
                        // may have no tileset to service pending requests.
                        if (!completion.Task.IsCompleted)
                            ((SynchronizationContext)state).Post(Pump, state);
#endif
                    }
                    catch (Exception e)
                    {
                        completion.TrySetException(e);
                    }
                }

#if !UNITY_EDITOR
                void Pump(object state)
                {
                    if (completion.Task.IsCompleted)
                        return;
                    try
                    {
                        DispatchLoadTasks();
                        if (!completion.Task.IsCompleted)
                            ((SynchronizationContext)state).Post(Pump, state);
                    }
                    catch (Exception e)
                    {
                        completion.TrySetException(e);
                    }
                }
#endif
                Dispatch(Begin);
                return completion.Task;
            }
        }

        private static readonly LoadDispatcher _loads = new LoadDispatcher();

#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
#endif
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void CaptureUnityContext()
        {
#if UNITY_EDITOR
            if (SynchronizationContext.Current == null)
            {
                UnityEditor.EditorApplication.delayCall += CaptureUnityContext;
                return;
            }
#endif
            _loads.Capture();
        }

#if !UNITY_EDITOR
        // Some players may install the context after subsystem registration.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void CaptureBeforeSceneLoad() => _loads.Capture();
#endif

        internal static Task<CesiumGeoJsonDocument> StartLoad(Action<Action<CesiumGeoJsonDocument>> start)
        {
            return _loads.StartLoad(start);
        }

#if !UNITY_EDITOR
        private static partial void DispatchLoadTasks();
#endif

        /// <summary>
        /// Loads a GeoJSON document from a URL.
        /// </summary>
        /// <param name="url">The URL to load the GeoJSON from.</param>
        /// <param name="callback">A callback that will be invoked when loading completes.</param>
        internal static partial void LoadFromUrl(string url, Action<CesiumGeoJsonDocument> callback);

        /// <summary>
        /// Loads a GeoJSON document from Cesium ion asynchronously.
        /// </summary>
        /// <param name="ionAssetId">The Cesium ion asset ID.</param>
        /// <param name="ionAccessToken">The Cesium ion access token. If empty, the default token will be used.</param>
        /// <param name="ionServer">The Cesium ion server to use. Passing null selects the default server.
        /// If the supplied server is destroyed before loading starts, the load fails.</param>
        /// <returns>A task that resolves to the loaded CesiumGeoJsonDocument, or null if loading failed.</returns>
        public static Task<CesiumGeoJsonDocument> LoadFromCesiumIonAsync(
            long ionAssetId,
            string ionAccessToken = "",
            CesiumIonServer ionServer = null)
        {
            return StartLoad(callback =>
            {
                // Only a managed null opts into the default. Unity also compares
                // destroyed objects equal to null, so check liveness separately.
                var server = ionServer is null ? CesiumIonServer.defaultServer : ionServer;
                if (server == null)
                {
                    callback(null);
                    return;
                }

                string token = !string.IsNullOrEmpty(ionAccessToken)
                    ? ionAccessToken
                    : server.defaultIonAccessToken;
                LoadFromCesiumIon(ionAssetId, token, server.apiUrl, callback);
            });
        }

        /// <summary>
        /// Loads a GeoJSON document from Cesium ion.
        /// </summary>
        /// <param name="ionAssetId">The Cesium ion asset ID.</param>
        /// <param name="ionAccessToken">The Cesium ion access token.</param>
        /// <param name="ionApiUrl">The Cesium ion API URL.</param>
        /// <param name="callback">A callback that will be invoked when loading completes.</param>
        private static partial void LoadFromCesiumIon(
            long ionAssetId,
            string ionAccessToken,
            string ionApiUrl,
            Action<CesiumGeoJsonDocument> callback);

    }
}
