using UnityEngine;
using System;


#if UNITY_EDITOR
using UnityEditor;
#endif

namespace CesiumForUnity
{
    /// <summary>
    /// Holds Cesium settings used at runtime.
    /// </summary>
    public sealed class CesiumRuntimeSettings : ScriptableObject
    {
        private static readonly string _settingsName = "CesiumSettings";
        private static readonly string _filePath =
            "Assets/" + _settingsName + "/Resources/CesiumRuntimeSettings.asset";

        private static CesiumRuntimeSettings _instance;

        /// <summary>
        /// Gets the singleton instance of this class. If the project does not yet contain an instance,
        /// one is created and added at the specified file path.
        /// </summary>
        public static CesiumRuntimeSettings instance
        {
            get
            {
                if (_instance != null)
                {
                    return _instance;
                }

                #if UNITY_EDITOR
                _instance = AssetDatabase.LoadAssetAtPath(_filePath, typeof(CesiumRuntimeSettings))
                        as CesiumRuntimeSettings;
                #else
                _instance =
                    Resources.Load("CesiumRuntimeSettings") as CesiumRuntimeSettings;
                #endif

                #if UNITY_EDITOR
                if (_instance == null)
                {
                    // Create the necessary folders if they don't already exist.
                    if (!AssetDatabase.IsValidFolder("Assets/" + _settingsName))
                    {
                        AssetDatabase.CreateFolder("Assets", _settingsName);
                    }

                    if (!AssetDatabase.IsValidFolder("Assets/" + _settingsName + "/Resources"))
                    {
                        AssetDatabase.CreateFolder("Assets/" + _settingsName, "Resources");
                    }

                    string typeString = "t:"+ typeof(CesiumRuntimeSettings).Name;

                    string[] instanceGUIDS = AssetDatabase.FindAssets(typeString);

                    // If a CesiumRuntimeSettings asset is found outside of the preferred
                    // file path, move it to the correct location.
                    if (instanceGUIDS.Length > 0)
                    {
                        if (instanceGUIDS.Length > 1)
                        {
                            Debug.LogWarning("Found multiple CesiumRuntimeSettings assets " +
                                "in the project folder. The first asset found will be used.");
                        }
                        
                        string oldPath = AssetDatabase.GUIDToAssetPath(instanceGUIDS[0]);
                        _instance =
                                AssetDatabase.LoadAssetAtPath(oldPath, typeof(CesiumRuntimeSettings))
                                    as CesiumRuntimeSettings;
                        if(_instance != null)
                        {
                            string result = AssetDatabase.MoveAsset(oldPath, _filePath);
                            AssetDatabase.Refresh();
                            if (string.IsNullOrEmpty(result))
                            {
                                Debug.LogWarning("A CesiumRuntimeSettings asset was found outside " +
                                    "the Assets/" + _settingsName + "/Resources folder and has been moved " +
                                    "appropriately.");

                                return _instance;
                            }
                            else
                            {
                                Debug.LogWarning("A CesiumRuntimeSettings asset was found outside " +
                                    "the Assets/" + _settingsName + "/Resources folder, but could not " +
                                    "be moved to the appropriate location. A new settings asset will be " +
                                    "created instead.");
                            }
                        }
                        else
                        {
                            Debug.LogWarning("An invalid CesiumRuntimeSettings asset was found " +
                                "outside the Assets/" + _settingsName + "/Resources folder. " +
                                "A new settings asset will be created instead.");
                        }
                    }
                }
                #endif

                if (_instance == null)
                {
                    // Create an instance even if the game is not running in the editor
                    // to prevent a crash.
                    _instance = ScriptableObject.CreateInstance<CesiumRuntimeSettings>();
                    #if UNITY_EDITOR
                    AssetDatabase.CreateAsset(_instance, _filePath);
                    AssetDatabase.Refresh();
                    #else
                    Debug.LogError("Cannot find a CesiumRuntimeSettings asset. " +
                        "Any assets that use the project's default token will not load.");
                    #endif
                }

                return _instance;
            }
        }

        [SerializeField]
        private string _defaultIonAccessTokenID = "";

        /// <summary>
        /// The ID of the default Cesium ion access token to use within the project.
        /// </summary>
        [Obsolete("Define a CesiumIonServer instead.")]
        public static string defaultIonAccessTokenID
        {
            get => instance._defaultIonAccessTokenID;
            #if UNITY_EDITOR
            set
            {
                instance._defaultIonAccessTokenID = value;
                EditorUtility.SetDirty(_instance);
                AssetDatabase.SaveAssetIfDirty(_instance);
                AssetDatabase.Refresh();
            }
            #endif
        }

        [SerializeField]
        private string _defaultIonAccessToken = "";

        /// <summary>
        /// The default Cesium ion access token value to use within the project.
        /// </summary>
        [Obsolete("Define a CesiumIonServer instead.")]
        public static string defaultIonAccessToken
        {
            get => instance._defaultIonAccessToken;
            #if UNITY_EDITOR
            set
            {
                instance._defaultIonAccessToken = value;
                EditorUtility.SetDirty(_instance);
                AssetDatabase.SaveAssetIfDirty(_instance);
                AssetDatabase.Refresh();
            }
            #endif
        }

        [SerializeField]
        [Min(0)]
        [Tooltip("The memory, in megabytes, that the request cache may use to hold tile and " +
            "metadata responses. Responses evicted from memory move to the disk cache. " +
            "Must restart Unity to apply changes.")]
        private int _memoryCacheSizeMB = 128;

        /// <summary>
        /// The memory, in megabytes, that the request cache may use.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Cesium for Unity keeps the responses to its web requests, such as tiles and
        /// tileset metadata, so that returning to an area does not download it again.
        /// The cache has two tiers. The memory tier keeps the responses most worth keeping,
        /// favoring small responses that are requested often. The responses it evicts move
        /// to the disk tier, a file of the size given by <see cref="diskCacheSizeMB"/>
        /// that is deleted when the application exits, unless
        /// <see cref="persistentRequestCache"/> is set.
        /// </para>
        /// <para>
        /// Raise this to serve more requests from memory, or lower it on devices with little
        /// memory. In recorded flights over a single state, 128 MB served about 80% of cache
        /// hits from memory, and 64 MB served about 65%. Set it to 0 to keep nothing in memory.
        /// The value is read when Cesium for Unity starts, so changes apply after a restart.
        /// </para>
        /// </remarks>
        public static int memoryCacheSizeMB
        {
            get => instance._memoryCacheSizeMB;
        }

        [SerializeField]
        [Min(0)]
        [Tooltip("The size, in megabytes, of the file that holds responses evicted " +
            "from the memory cache. The file is deleted when the application exits, unless " +
            "Persistent Request Cache is set. Set to 0 to disable it. " +
            "Must restart Unity to apply changes.")]
        private int _diskCacheSizeMB = 1024;

        /// <summary>
        /// The size, in megabytes, of the request cache's disk tier.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Responses evicted from the memory tier (see <see cref="memoryCacheSizeMB"/>) are
        /// written to a file in <see cref="Application.temporaryCachePath"/>. When
        /// it is full, the oldest responses are removed first. By default nothing in it
        /// outlives the application: the file is deleted when the application exits, so cached
        /// content is never reused across sessions. Set <see cref="persistentRequestCache"/>
        /// to keep it instead.
        /// </para>
        /// <para>
        /// Larger values help applications that return to many places in one session. In
        /// recorded flights over a single state, 512 MB reached nearly the highest hit ratio
        /// possible for the session, and 1024 MB reached it. Set it to 0 to cache in memory
        /// only. The disk tier is not available in WebGL or Universal Windows Platform builds,
        /// which use the memory tier alone.
        /// </para>
        /// </remarks>
        public static int diskCacheSizeMB
        {
            get => instance._diskCacheSizeMB;
        }

        [SerializeField]
        [Tooltip("Whether to keep the disk cache when the application exits, so that later " +
            "sessions reuse its responses. Leave this off when loading Google Photorealistic " +
            "3D Tiles, which Google's policies forbid keeping beyond the session. " +
            "Must restart Unity to apply changes.")]
        private bool _persistentRequestCache = false;

        /// <summary>
        /// Whether the request cache's disk tier is kept between sessions.
        /// </summary>
        /// <remarks>
        /// <para>
        /// When this is set, the disk tier (see <see cref="diskCacheSizeMB"/>) is kept in
        /// <c>cesium-request-cache.mdb</c> in <see cref="Application.temporaryCachePath"/>
        /// when the application exits, and the next session reuses the responses in it.
        /// Every response is written to the disk tier as soon as it is received, rather than
        /// when the memory tier evicts it, and the application waits for the remaining writes
        /// when it exits. The operating system may still delete the file to free space, as it
        /// may delete anything in <see cref="Application.temporaryCachePath"/>.
        /// </para>
        /// <para>
        /// Only one process can use the file at a time. If another process, such as a player
        /// launched from the Editor, holds it, the cache uses a temporary file for that session.
        /// The same happens in the Editor after a domain reload if the previous cache has not
        /// yet been released.
        /// </para>
        /// <para>
        /// Leave this off when loading content that may not be stored beyond the session that
        /// requested it. For example, Google's Map Tiles API policies forbid keeping
        /// Photorealistic 3D Tiles longer than that. The setting has no effect in WebGL or
        /// Universal Windows Platform builds, which have no disk tier. The value is read when
        /// Cesium for Unity starts, so changes apply after a restart.
        /// </para>
        /// </remarks>
        public static bool persistentRequestCache
        {
            get => instance._persistentRequestCache;
        }

        [SerializeField]
        [HideInInspector]
        private int _requestsPerCachePrune = 10000;

        /// <summary>
        /// No longer used. The request cache evicts responses as it fills instead of pruning.
        /// </summary>
        [Obsolete("The request cache evicts responses as it fills, so it no longer prunes. " +
            "Use memoryCacheSizeMB and diskCacheSizeMB to size it.")]
        public static int requestsPerCachePrune
        {
            get => instance._requestsPerCachePrune;
        }

        [SerializeField]
        [HideInInspector]
        private ulong _maxItems = 4096;

        /// <summary>
        /// No longer used. The request cache is sized in megabytes rather than items.
        /// </summary>
        [Obsolete("The request cache is sized in megabytes. " +
            "Use memoryCacheSizeMB and diskCacheSizeMB instead.")]
        public static ulong maxItems
        {
            get => instance._maxItems;
        }
    }
}
