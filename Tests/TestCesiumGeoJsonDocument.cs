using NUnit.Framework;
using System.Threading;
using System.Threading.Tasks;
using CesiumForUnity;

public class TestCesiumGeoJsonDocument
{
    [UnityEngine.TestTools.UnityTest]
    public System.Collections.IEnumerator TransportFailuresCompleteWithoutATileset()
    {
        var server = UnityEngine.ScriptableObject.CreateInstance<CesiumIonServer>();
        // An unavailable local port forces a connection rejection, including
        // on Web where file URLs cannot be used.
        server.apiUrl = "http://127.0.0.1:1/";
        try
        {
            var direct = CesiumGeoJsonDocument.LoadFromUrlAsync(server.apiUrl + "data.json");
            var ion = CesiumGeoJsonDocument.LoadFromCesiumIonAsync(1, "test", server);
            double deadline = UnityEngine.Time.realtimeSinceStartupAsDouble + 8;
            while (!direct.IsCompleted || !ion.IsCompleted)
            {
                Assert.Less(UnityEngine.Time.realtimeSinceStartupAsDouble, deadline);
                yield return null;
            }
            Assert.IsNull(direct.Result);
            Assert.IsNull(ion.Result);
        }
        finally
        {
            UnityEngine.Object.Destroy(server);
        }
    }

    [UnityEngine.TestTools.UnityTest]
    public System.Collections.IEnumerator EarlyLoadsWaitForCaptureAndStartOnce()
    {
        var dispatcher = new CesiumGeoJsonDocument.LoadDispatcher();
        int main = Thread.CurrentThread.ManagedThreadId;
        int starts = 0;
        int startedOn = 0;
        var failed = dispatcher.StartLoad(_ => throw new System.InvalidOperationException("startup"));
        var load = dispatcher.StartLoad(finish =>
        {
            ++starts;
            startedOn = Thread.CurrentThread.ManagedThreadId;
            finish(null);
        });
        Assert.IsFalse(failed.IsCompleted);
        Assert.IsFalse(load.IsCompleted);
        Assert.AreEqual(0, starts);

        dispatcher.Capture();
        dispatcher.Capture();
        double end = UnityEngine.Time.realtimeSinceStartupAsDouble + 5;
        while (!load.IsCompleted || !failed.IsCompleted)
        {
            Assert.Less(UnityEngine.Time.realtimeSinceStartupAsDouble, end);
            yield return null;
        }
        yield return null;
        Assert.IsTrue(failed.IsFaulted);
        Assert.AreEqual("startup", failed.Exception.InnerException.Message);
        Assert.IsNull(load.Result);
        Assert.AreEqual(main, startedOn);
        Assert.AreEqual(1, starts);

        // Initialized main-thread callers still start immediately.
        var subsequent = dispatcher.StartLoad(finish => finish(null));
        Assert.IsTrue(subsequent.IsCompleted);
        Assert.IsNull(subsequent.Result);
    }

#if UNITY_EDITOR
    [UnityEngine.TestTools.UnityTest]
    public System.Collections.IEnumerator DestroyedIonServerDoesNotFallBackOnDispatch()
    {
        var fallback = CesiumIonServer.defaultServer;
        string originalUrl = fallback.apiUrl;
        var server = UnityEngine.ScriptableObject.CreateInstance<CesiumIonServer>();
        try
        {
            // Keep both endpoints local even if the fallback regresses.
            fallback.apiUrl = "http://127.0.0.1:1/";
            server.apiUrl = "http://127.0.0.1:2/";
            // Wait only for submission, keeping Unity from dispatching the
            // request until after the supplied server has been destroyed.
            var submission = Task.Factory.StartNew(
                () => CesiumGeoJsonDocument.LoadFromCesiumIonAsync(1, "test", server),
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            Assert.IsTrue(submission.Wait(5000));
            var load = submission.Result;
            Assert.IsFalse(load.IsCompleted);
            UnityEngine.Object.DestroyImmediate(server);

            // A rejected request completes in its dispatch callback, before
            // the next queued callback and without waiting for transport.
            bool? completed = null;
            SynchronizationContext.Current.Post(_ => completed = load.IsCompleted, null);
            double end = UnityEngine.Time.realtimeSinceStartupAsDouble + 5;
            while (!completed.HasValue)
            {
                Assert.Less(UnityEngine.Time.realtimeSinceStartupAsDouble, end);
                yield return null;
            }
            Assert.IsTrue(completed.Value);
            Assert.IsNull(load.Result);
        }
        finally
        {
            fallback.apiUrl = originalUrl;
            if (server != null)
                UnityEngine.Object.DestroyImmediate(server);
        }
    }
#endif

#if !UNITY_WEBGL || UNITY_EDITOR
    [UnityEngine.TestTools.UnityTest]
    public System.Collections.IEnumerator WorkerLoadBeforeCaptureUsesUnityThread()
    {
        var dispatcher = new CesiumGeoJsonDocument.LoadDispatcher();
        int main = Thread.CurrentThread.ManagedThreadId;
        int startedOn = 0;
        // Keep the registration task separate from the pending load so that
        // capture deterministically happens after the worker has submitted it.
        var registration = Task.Factory.StartNew(
            () => dispatcher.StartLoad(finish =>
            {
                startedOn = Thread.CurrentThread.ManagedThreadId;
                finish(null);
            }), CancellationToken.None, TaskCreationOptions.None, TaskScheduler.Default);
        double end = UnityEngine.Time.realtimeSinceStartupAsDouble + 5;
        while (!registration.IsCompleted)
        {
            Assert.Less(UnityEngine.Time.realtimeSinceStartupAsDouble, end);
            yield return null;
        }
        var load = registration.Result;
        Assert.IsFalse(load.IsCompleted);
        Assert.AreEqual(0, startedOn);
        dispatcher.Capture();
        while (!load.IsCompleted)
        {
            Assert.Less(UnityEngine.Time.realtimeSinceStartupAsDouble, end);
            yield return null;
        }
        Assert.IsNull(load.Result);
        Assert.AreEqual(main, startedOn);
    }

    [UnityEngine.TestTools.UnityTest]
    public System.Collections.IEnumerator WorkerLoadsStartOnUnityThreadWithoutATileset()
    {
        int main = Thread.CurrentThread.ManagedThreadId;
        var unityContext = SynchronizationContext.Current;
        int started = 0;
        int completed = 0;
        var load = Task.Run(async () =>
        {
            // A worker can install Unity's context without becoming the main thread.
            var previous = SynchronizationContext.Current;
            Task<CesiumGeoJsonDocument> probe;
            try
            {
                SynchronizationContext.SetSynchronizationContext(unityContext);
                probe = CesiumGeoJsonDocument.StartLoad(finish =>
                {
                    started = Thread.CurrentThread.ManagedThreadId;
                    finish(null);
                });
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previous);
            }
            await probe.ConfigureAwait(false);
            // Observe the native callback itself. The request may already be
            // complete by the time the worker starts awaiting its task.
            return await CesiumGeoJsonDocument.StartLoad(finish =>
                CesiumGeoJsonDocument.LoadFromUrl("http://127.0.0.1:1/data.json", document =>
                {
                    completed = Thread.CurrentThread.ManagedThreadId;
                    finish(document);
                })).ConfigureAwait(false);
        });
        double end = UnityEngine.Time.realtimeSinceStartupAsDouble + 8;
        while (!load.IsCompleted)
        {
            Assert.Less(UnityEngine.Time.realtimeSinceStartupAsDouble, end);
            yield return null;
        }
        Assert.IsNull(load.Result);
        Assert.AreEqual(main, started);
        Assert.AreEqual(main, completed);
    }
#endif

    // Sample GeoJSON strings for testing
    private const string ValidFeatureCollectionJson = @"{
        ""type"": ""FeatureCollection"",
        ""features"": [
            {
                ""type"": ""Feature"",
                ""id"": ""feature1"",
                ""properties"": {
                    ""name"": ""Test Polygon"",
                    ""value"": 42.5
                },
                ""geometry"": {
                    ""type"": ""Polygon"",
                    ""coordinates"": [[[0, 0], [1, 0], [1, 1], [0, 1], [0, 0]]]
                }
            },
            {
                ""type"": ""Feature"",
                ""id"": 123,
                ""properties"": {
                    ""name"": ""Second Feature""
                },
                ""geometry"": {
                    ""type"": ""Polygon"",
                    ""coordinates"": [[[2, 2], [3, 2], [3, 3], [2, 3], [2, 2]]]
                }
            }
        ]
    }";

    private const string ValidPointJson = @"{
        ""type"": ""Feature"",
        ""properties"": {},
        ""geometry"": {
            ""type"": ""Point"",
            ""coordinates"": [102.0, 0.5]
        }
    }";

    private const string ValidLineStringJson = @"{
        ""type"": ""Feature"",
        ""properties"": {},
        ""geometry"": {
            ""type"": ""LineString"",
            ""coordinates"": [[102.0, 0.0], [103.0, 1.0], [104.0, 0.0]]
        }
    }";

    private const string InvalidJson = "{ not valid json }}}";

    private const string EmptyFeatureCollectionJson = @"{
        ""type"": ""FeatureCollection"",
        ""features"": []
    }";

    [Test]
    public void ParseValidFeatureCollectionReturnsDocument()
    {
        CesiumGeoJsonDocument document = CesiumGeoJsonDocument.Parse(ValidFeatureCollectionJson);

        Assert.IsNotNull(document);
        Assert.IsTrue(document.IsValid());
    }

    [Test]
    public void ParseValidPointReturnsDocument()
    {
        CesiumGeoJsonDocument document = CesiumGeoJsonDocument.Parse(ValidPointJson);

        Assert.IsNotNull(document);
        Assert.IsTrue(document.IsValid());
    }

    [Test]
    public void ParseValidLineStringReturnsDocument()
    {
        CesiumGeoJsonDocument document = CesiumGeoJsonDocument.Parse(ValidLineStringJson);

        Assert.IsNotNull(document);
        Assert.IsTrue(document.IsValid());
    }

    [Test]
    public void ParseInvalidJsonReturnsNull()
    {
        CesiumGeoJsonDocument document = CesiumGeoJsonDocument.Parse(InvalidJson);

        Assert.IsNull(document);
    }

    [Test]
    public void ParseEmptyStringReturnsNull()
    {
        CesiumGeoJsonDocument document = CesiumGeoJsonDocument.Parse("");

        Assert.IsNull(document);
    }

    [Test]
    public void ParseNullStringReturnsNull()
    {
        CesiumGeoJsonDocument document = CesiumGeoJsonDocument.Parse(null);

        Assert.IsNull(document);
    }

    [Test]
    public void ParseEmptyFeatureCollectionReturnsValidDocument()
    {
        CesiumGeoJsonDocument document = CesiumGeoJsonDocument.Parse(EmptyFeatureCollectionJson);

        Assert.IsNotNull(document);
        Assert.IsTrue(document.IsValid());
    }

    [Test]
    public void GetRootObjectReturnsValidObject()
    {
        CesiumGeoJsonDocument document = CesiumGeoJsonDocument.Parse(ValidFeatureCollectionJson);

        Assert.IsNotNull(document);

        CesiumGeoJsonObject root = document.GetRootObject();

        Assert.IsNotNull(root);
        Assert.IsTrue(root.IsValid());
    }

    [Test]
    public void RootObjectOfFeatureCollectionHasCorrectType()
    {
        CesiumGeoJsonDocument document = CesiumGeoJsonDocument.Parse(ValidFeatureCollectionJson);
        CesiumGeoJsonObject root = document.GetRootObject();

        Assert.AreEqual(CesiumGeoJsonObjectType.FeatureCollection, root.GetObjectType());
    }

    [Test]
    public void RootObjectOfFeatureHasCorrectType()
    {
        CesiumGeoJsonDocument document = CesiumGeoJsonDocument.Parse(ValidPointJson);
        CesiumGeoJsonObject root = document.GetRootObject();

        Assert.AreEqual(CesiumGeoJsonObjectType.Feature, root.GetObjectType());
    }

    [Test]
    public void FeatureCollectionHasCorrectFeatureCount()
    {
        CesiumGeoJsonDocument document = CesiumGeoJsonDocument.Parse(ValidFeatureCollectionJson);
        CesiumGeoJsonObject root = document.GetRootObject();
        CesiumGeoJsonFeature[] features = root.GetObjectAsFeatureCollection();

        Assert.IsNotNull(features);
        Assert.AreEqual(2, features.Length);
    }

    [Test]
    public void EmptyFeatureCollectionHasZeroFeatures()
    {
        CesiumGeoJsonDocument document = CesiumGeoJsonDocument.Parse(EmptyFeatureCollectionJson);
        CesiumGeoJsonObject root = document.GetRootObject();
        CesiumGeoJsonFeature[] features = root.GetObjectAsFeatureCollection();

        Assert.IsNotNull(features);
        Assert.AreEqual(0, features.Length);
    }
}
