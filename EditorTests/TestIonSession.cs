using CesiumForUnity;
using NUnit.Framework;
using System;
using System.Collections;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Reflection;
using UnityEngine;
using UnityEngine.TestTools;

public class TestIonSession
{
    private static IEnumerator Pump(CesiumIonSession session, Func<bool> ready)
    {
        double deadline = Time.realtimeSinceStartupAsDouble + 10;
        while (!ready())
        {
            Assert.Less(Time.realtimeSinceStartupAsDouble, deadline);
            session.Tick();
            yield return null;
        }
    }

    private static void Reply(HttpListenerContext request, string json, int status = 200)
    {
        request.Response.Headers["Cache-Control"] = "no-store";
        request.Response.StatusCode = status;
        request.Response.ContentType = "application/json";
        request.Response.Close(Encoding.UTF8.GetBytes(json), false);
    }

    private static HttpListener Listen(out string url)
    {
        var socket = new TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        url = "http://" + socket.LocalEndpoint + "/";
        socket.Stop();
        var listener = new HttpListener();
        listener.Prefixes.Add(url);
        listener.Start();
        return listener;
    }

    [UnityTest]
    public IEnumerator TroubleshootingOnlySwitchesAfterChangingTokenAccess()
    {
        using var listener = Listen(out string url);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var manager = CesiumIonServerManager.instance;
        var sessions = (System.Collections.IDictionary)typeof(CesiumIonServerManager)
            .GetField("_sessions", flags).GetValue(manager);
        var server = ScriptableObject.CreateInstance<CesiumIonServer>();
        server.apiUrl = server.serverUrl = url;
        // Synthetic payload contains only a jti for the local token lookup.
        server.defaultIonAccessToken = "e30.eyJqdGkiOiJ0ZXN0In0.test";
        using var session = manager.GetSession(server);
        var window = ScriptableObject.CreateInstance<IonTokenTroubleshootingWindow>();
        var root = new GameObject("Local token test");
        root.SetActive(false);
        string warning = null;
        void Observe(string message, string trace, LogType type)
        {
            if (type == LogType.Warning && (message.StartsWith("The ion token already") ||
                message.StartsWith("The asset or token changed")))
                warning = message;
        }
        Application.logMessageReceived += Observe;
        try
        {
            var tileset = root.AddComponent<Cesium3DTileset>();
            tileset.ionServer = server;
            tileset.ionAssetID = 42;
            tileset.ionAccessToken = "explicit";
            // Set the backing field to avoid launching unrelated diagnostics.
            var type = typeof(IonTokenTroubleshootingWindow);
            type.GetField("_ionAsset", flags).SetValue(window, new CesiumIonAsset(tileset));
            var authorize = type.GetMethod("AuthorizeToken", flags);
            session.Connect();
            var app = listener.GetContextAsync();
            yield return Pump(session, () => app.IsCompleted);
            Reply(app.Result, "{\"applicationMode\":\"single-user\"}");
            yield return Pump(session, session.IsConnected);

            IEnumerator Respond(string method, string ids, Action beforeReply = null)
            {
                var request = listener.GetContextAsync();
                yield return Pump(session, () => request.IsCompleted);
                Assert.AreEqual("/v2/tokens/test", request.Result.Request.Url.AbsolutePath);
                Assert.AreEqual(method, request.Result.Request.HttpMethod);
                beforeReply?.Invoke();
                Reply(request.Result, "{\"id\":\"test\",\"assetIds\":" + ids + "}");
            }

            foreach (string ids in new[] { "null", "[42]" })
            {
                warning = null;
                authorize.Invoke(window, new object[] { server.defaultIonAccessToken, true });
                yield return Respond("GET", "[]"); // Initial lookup can be stale.
                yield return Respond("GET", ids);
                yield return Pump(session, () => warning != null || tileset.ionAccessToken != "explicit");
                Assert.AreEqual("explicit", tileset.ionAccessToken);
                StringAssert.Contains(ids == "null" ? "all assets" : "this asset", warning);
            }

            // Change the target after the serialized read starts. If a PATCH
            // escapes, the next request cannot be another lookup.
            var other = ScriptableObject.CreateInstance<CesiumIonServer>();
            try
            {
                foreach (Action change in new Action[] {
                    () => tileset.ionAssetID = 43,
                    () => tileset.ionAccessToken = "replacement",
                    () => tileset.ionServer = other,
                    () => server.defaultIonAccessToken = "replacement"
                })
                {
                    warning = null;
                    authorize.Invoke(window, new object[] { server.defaultIonAccessToken, true });
                    yield return Respond("GET", "[]");
                    yield return Respond("GET", "[]", change);
                    yield return Pump(session, () => warning != null);
                    StringAssert.StartsWith("The asset or token changed", warning);
                    tileset.ionAssetID = 42;
                    tileset.ionAccessToken = "explicit";
                    tileset.ionServer = server;
                    server.defaultIonAccessToken = "e30.eyJqdGkiOiJ0ZXN0In0.test";
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(other);
            }

            foreach (bool editDuringRefresh in new[] { true, false })
            {
                warning = null;
                tileset.ionAccessToken = "explicit";
                authorize.Invoke(window, new object[] { server.defaultIonAccessToken, true });
                yield return Respond("GET", "[]");
                yield return Respond("GET", "[]");
                yield return Respond("PATCH", "[42]");
                Assert.AreEqual("explicit", tileset.ionAccessToken);
                yield return Respond("GET", "[42]", () =>
                {
                    if (editDuringRefresh)
                        tileset.ionAccessToken = "replacement";
                });
                yield return Pump(session, () => warning != null || tileset.ionAccessToken == "");
                Assert.AreEqual(editDuringRefresh ? "replacement" : "", tileset.ionAccessToken);
            }
        }
        finally
        {
            Application.logMessageReceived -= Observe;
            UnityEngine.Object.DestroyImmediate(window);
            UnityEngine.Object.DestroyImmediate(root);
            session.Disconnect();
            sessions.Remove(server);
            UnityEngine.Object.DestroyImmediate(server);
        }
    }

    [UnityTest]
    public IEnumerator QuickAddCancelsWhenDefaultChanges()
    {
        using var listener = Listen(out string url);
        var manager = CesiumIonServerManager.instance;
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var current = typeof(CesiumIonServerManager).GetField("_currentCesiumIonServer", flags);
        var sessions = (System.Collections.IDictionary)typeof(CesiumIonServerManager)
            .GetField("_sessions", flags).GetValue(manager);
        var previous = current.GetValue(manager);
        var server = ScriptableObject.CreateInstance<CesiumIonServer>();
        server.apiUrl = server.serverUrl = url;
        using var session = manager.GetSession(server);
        var window = ScriptableObject.CreateInstance<CesiumEditorWindow>();
        var add = typeof(CesiumEditorWindow).GetMethod("AddAssetFromIon", flags);
        const string path = "/v2/tokens/test";
        const string restricted = "{\"id\":\"test\",\"token\":\"original\",\"assetIds\":[]}";
        const string granted = "{\"id\":\"test\",\"token\":\"original\",\"assetIds\":[42]}";
        int canceled = 0;
        void Observe(string message, string trace, LogType type)
        {
            if (type == LogType.Warning && message.StartsWith("Quick Add did not complete. Please retry."))
                ++canceled;
        }

        IEnumerator Respond(string method, string endpoint, string json, Action beforeReply = null)
        {
            var request = listener.GetContextAsync();
            yield return Pump(session, () => request.IsCompleted);
            Assert.AreEqual(method, request.Result.Request.HttpMethod);
            Assert.AreEqual(endpoint, request.Result.Request.Url.AbsolutePath);
            beforeReply?.Invoke();
            Reply(request.Result, json);
        }

        Application.logMessageReceived += Observe;
        try
        {
            // Resume with a synthetic login held only while Resume reads it.
            // Calling the manager's setter would persist it to UserSettings.
            var records = (System.Collections.IList)typeof(CesiumIonServerManager)
                .GetField("_userAccessTokenMap", flags).GetValue(manager);
            var recordType = records.GetType().GetGenericArguments()[0];
            var record = Activator.CreateInstance(recordType, true);
            recordType.GetField("server").SetValue(record, server);
            recordType.GetField("token").SetValue(record, "e30.eyJqdGkiOiJ0ZXN0In0.test");
            records.Add(record);
            try { session.Resume(); }
            finally { records.Remove(record); }
            var app = listener.GetContextAsync();
            yield return Pump(session, () => app.IsCompleted);
            Reply(app.Result, "{\"applicationMode\":\"cesium-ion\"}");
            yield return Respond("GET", "/v1/me", "{\"id\":1,\"username\":\"local\"}");
            yield return Pump(session, session.IsConnected);
            Assert.IsTrue(session.IsAuthenticationRequired());
            current.SetValue(manager, server);

            foreach (string stage in new[] { "queued", "read", "refresh", "asset" })
            {
                server.defaultIonAccessTokenId = "test";
                server.defaultIonAccessToken = "original";
                int expected = canceled + 1;
                add.Invoke(window, new object[] { "Terrain", "Terrain", 42L, "", -1L });
                if (stage == "queued")
                {
                    // Share the pending default lookup. Only the first caller
                    // may read permissions until it releases the token queue.
                    add.Invoke(window, new object[] { "Other", "Other", 43L, "", -1L });
                    ++expected;
                }
                yield return Respond("GET", path, restricted);
                if (stage == "queued")
                {
                    yield return Respond("GET", path, restricted,
                        () => server.defaultIonAccessToken = "replacement");
                }
                else if (stage == "read")
                {
                    yield return Respond("GET", path, restricted,
                        () => server.defaultIonAccessTokenId = "replacement");
                }
                else if (stage == "refresh")
                {
                    yield return Respond("GET", path, restricted);
                    yield return Respond("PATCH", path, granted);
                    yield return Respond("GET", path, granted,
                        () => server.defaultIonAccessToken = "replacement");
                }
                else
                {
                    yield return Respond("GET", path, granted);
                    yield return Respond("GET", "/v1/assets/42", "{\"id\":42}",
                        () => server.defaultIonAccessToken = "replacement");
                }
                yield return Pump(session, () => canceled == expected);
            }
        }
        finally
        {
            Application.logMessageReceived -= Observe;
            current.SetValue(manager, previous);
            UnityEngine.Object.DestroyImmediate(window);
            session.Disconnect();
            sessions.Remove(server);
            UnityEngine.Object.DestroyImmediate(server);
        }
    }

    [UnityTest]
    public IEnumerator QuickAddRetriesAfterErrorAndIgnoresClosedWindow()
    {
        using var listener = Listen(out string url);
        var manager = CesiumIonServerManager.instance;
        // Avoid the public setter, which saves the selected server and changes
        // defaults for newly created scene objects.
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var current = typeof(CesiumIonServerManager).GetField("_currentCesiumIonServer", flags);
        var sessions = (System.Collections.IDictionary)typeof(CesiumIonServerManager)
            .GetField("_sessions", flags).GetValue(manager);
        var previous = current.GetValue(manager);
        var server = ScriptableObject.CreateInstance<CesiumIonServer>();
        server.apiUrl = server.serverUrl = url;
        using var session = manager.GetSession(server);
        var window = ScriptableObject.CreateInstance<CesiumEditorWindow>();
        var add = typeof(CesiumEditorWindow).GetMethod("AddAssetFromIon", flags);
        void Click() => add.Invoke(window, new object[] { "Terrain", "Terrain", 42L, "", -1L });
        int warnings = 0;
        void Observe(string message, string trace, LogType type)
        {
            if (type == LogType.Warning && message.StartsWith("Quick Add did not complete. Please retry."))
                ++warnings;
        }

        Application.logMessageReceived += Observe;
        try
        {
            session.Connect();
            var app = listener.GetContextAsync();
            yield return Pump(session, () => app.IsCompleted);
            Reply(app.Result, "{\"applicationMode\":\"single-user\"}");
            yield return Pump(session, session.IsConnected);

            current.SetValue(manager, server);
            // A refused connection rejects the transport future. A 503 below
            // follows the separate resolved-but-unsuccessful response path.
            listener.Stop();
            Click();
            yield return Pump(session, () => warnings == 1);
            listener.Start();

            Click();
            var first = listener.GetContextAsync();
            yield return Pump(session, () => first.IsCompleted);
            Assert.AreEqual("/v1/assets/42", first.Result.Request.Url.AbsolutePath);
            Reply(first.Result, "{\"message\":\"offline\"}", 503);
            yield return Pump(session, () => warnings == 2);

            Click();
            var second = listener.GetContextAsync();
            yield return Pump(session, () => second.IsCompleted);
            Assert.AreEqual("/v1/assets/42", second.Result.Request.Url.AbsolutePath);
            UnityEngine.Object.DestroyImmediate(window);
            Reply(second.Result, "{\"message\":\"closed\"}", 503);
            for (int i = 0; i < 20; ++i)
            {
                session.Tick();
                yield return null;
            }
            Assert.AreEqual(2, warnings);
        }
        finally
        {
            Application.logMessageReceived -= Observe;
            current.SetValue(manager, previous);
            if (window)
                UnityEngine.Object.DestroyImmediate(window);
            session.Disconnect();
            sessions.Remove(server);
            UnityEngine.Object.DestroyImmediate(server);
        }
    }

    [UnityTest]
    public IEnumerator DisconnectIgnoresDelayedConnectionAndAuthenticationMode()
    {
        using var listener = Listen(out string url);
        var server = ScriptableObject.CreateInstance<CesiumIonServer>();
        server.apiUrl = server.serverUrl = url;
        using var session = new CesiumIonSession(server);
        try
        {
            foreach (int status in new[] { 200, 503 })
            {
                session.Connect();
                var app = listener.GetContextAsync();
                yield return Pump(session, () => app.IsCompleted);
                Assert.IsTrue(session.IsConnecting());
                session.Disconnect();
                Assert.IsFalse(session.IsBusy());
                Reply(app.Result, "{\"applicationMode\":\"single-user\"}", status);
                for (int i = 0; i < 20; ++i)
                {
                    session.Tick();
                    yield return null;
                }
                Assert.IsFalse(session.IsBusy());
                Assert.IsFalse(session.IsConnected());
                Assert.IsTrue(session.IsAuthenticationRequired());
            }
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(server);
        }
    }

    [UnityTest]
    public IEnumerator DelayedAssetsCannotReplaceNewLogin()
    {
        using var listener = Listen(out string url);
        var server = ScriptableObject.CreateInstance<CesiumIonServer>();
        server.apiUrl = server.serverUrl = url;
        using var session = new CesiumIonSession(server);
        try
        {
            foreach (int status in new[] { 200, 401 })
            {
                HttpListenerContext delayed = null;
                for (int login = 0; login < 2; ++login)
                {
                    session.Connect();
                    var app = listener.GetContextAsync();
                    yield return Pump(session, () => app.IsCompleted);
                    Reply(app.Result, "{\"applicationMode\":\"single-user\"}");
                    yield return Pump(session, session.IsConnected);
                    session.RefreshAssets();
                    var assets = listener.GetContextAsync();
                    yield return Pump(session, () => assets.IsCompleted);
                    if (login == 0)
                    {
                        delayed = assets.Result;
                        session.Disconnect();
                        Assert.IsFalse(session.IsLoadingAssetList());
                    }
                    else
                    {
                        Reply(delayed, status == 200 ? "{\"items\":[]}" :
                            "{\"code\":\"NoValidToken\"}", status);
                        // Pump the delayed response while the new request is still outstanding.
                        for (int i = 0; i < 20; ++i)
                        {
                            session.Tick();
                            yield return null;
                        }
                        Assert.IsTrue(session.IsLoadingAssetList());
                        Assert.IsFalse(session.IsAssetListLoaded());
                        Reply(assets.Result, "{\"items\":[]}");
                        yield return Pump(session, () => !session.IsLoadingAssetList());
                        Assert.IsTrue(session.IsConnected());
                        Assert.IsTrue(session.IsAssetListLoaded());
                        session.Disconnect();
                    }
                }
            }
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(server);
        }
    }
}
