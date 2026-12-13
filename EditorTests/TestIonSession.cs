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
