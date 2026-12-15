using CesiumForUnity;
using NUnit.Framework;
using System;
using System.Collections;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.TestTools;

// Closing the token window while a selection is in flight. A token the window
// asked the server to create must not be left orphaned in the ion account.
public class TestSelectIonTokenWindow
{
    private const string CreatedToken =
        "{\"id\":\"created-id\",\"name\":\"Created\",\"token\":\"created-token\",\"scopes\":[\"assets:read\"],\"assetIds\":[1]}";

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

    // Gives a reply time to arrive when nothing observable changes. Batch-mode
    // frames can be far shorter than a loopback round trip, so wait on time too.
    private static IEnumerator Settle(CesiumIonSession session)
    {
        double end = Time.realtimeSinceStartupAsDouble + 1.0;
        for (int i = 0; i < 20 || Time.realtimeSinceStartupAsDouble < end; ++i)
        {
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

    private sealed class Fixture : IDisposable
    {
        public readonly HttpListener listener;
        public readonly CesiumIonServer server;
        public readonly CesiumIonSession session;
        public SelectIonTokenWindow window;
        private readonly System.Collections.IDictionary _sessions;

        public Fixture()
        {
            listener = Listen(out string url);
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var manager = CesiumIonServerManager.instance;
            _sessions = (System.Collections.IDictionary)typeof(CesiumIonServerManager)
                .GetField("_sessions", flags).GetValue(manager);
            server = ScriptableObject.CreateInstance<CesiumIonServer>();
            server.apiUrl = server.serverUrl = url;
            server.defaultIonAccessTokenId = "original-id";
            server.defaultIonAccessToken = "original-token";
            session = manager.GetSession(server);
            window = ScriptableObject.CreateInstance<SelectIonTokenWindow>();
            window.server = server;
        }

        public IEnumerator Connect()
        {
            // Single-user servers connect without signing in.
            session.Connect();
            var app = listener.GetContextAsync();
            yield return Pump(session, () => app.IsCompleted);
            Reply(app.Result, "{\"applicationMode\":\"single-user\"}");
            yield return Pump(session, session.IsConnected);
        }

        public void Invoke(string method)
        {
            typeof(SelectIonTokenWindow)
                .GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(window, null);
        }

        public IEnumerator Request(string method, Action<HttpListenerContext> check)
        {
            Task<HttpListenerContext> request = listener.GetContextAsync();
            yield return Pump(session, () => request.IsCompleted);
            Assert.AreEqual(method, request.Result.Request.HttpMethod);
            check(request.Result);
        }

        public void CloseWindow()
        {
            UnityEngine.Object.DestroyImmediate(window);
        }

        public void Dispose()
        {
            if (window)
                UnityEngine.Object.DestroyImmediate(window);
            session.Disconnect();
            session.Dispose();
            _sessions.Remove(server);
            UnityEngine.Object.DestroyImmediate(server);
            listener.Close();
        }
    }

    [UnityTest]
    public IEnumerator CreatedTokenBecomesDefaultWhenWindowClosesFirst()
    {
        using var fixture = new Fixture();
        yield return fixture.Connect();

        fixture.window.createdTokenName = "Created";
        fixture.Invoke("CreateToken");
        HttpListenerContext create = null;
        yield return fixture.Request("POST", request => create = request);
        Assert.AreEqual("/v2/tokens", create.Request.Url.AbsolutePath);

        fixture.CloseWindow();
        Reply(create, CreatedToken);

        yield return Pump(fixture.session, () => fixture.server.defaultIonAccessToken == "created-token");
        Assert.AreEqual("created-id", fixture.server.defaultIonAccessTokenId);
    }

    [UnityTest]
    public IEnumerator CreatedTokenBecomesDefaultWhenWindowStaysOpen()
    {
        using var fixture = new Fixture();
        yield return fixture.Connect();

        // The test window is never shown, so closing it after the selection
        // throws inside the completion. The failure handler then runs long after
        // the selection call returned; it was once held by reference to a
        // destroyed local and crashed the Editor here.
        fixture.window.createdTokenName = "Created";
        fixture.Invoke("CreateToken");
        LogAssert.Expect(LogType.Error, new Regex("^Token selection failed\\. Please retry\\."));
        yield return fixture.Request("POST", request => Reply(request, CreatedToken));

        yield return Pump(fixture.session, () => fixture.server.defaultIonAccessToken == "created-token");
        Assert.AreEqual("created-id", fixture.server.defaultIonAccessTokenId);
        yield return Settle(fixture.session);
    }

    [UnityTest]
    public IEnumerator CreatedTokenDoesNotReplaceADefaultChangedMeanwhile()
    {
        using var fixture = new Fixture();
        yield return fixture.Connect();

        fixture.window.createdTokenName = "Created";
        fixture.Invoke("CreateToken");
        HttpListenerContext create = null;
        yield return fixture.Request("POST", request => create = request);

        fixture.CloseWindow();
        fixture.server.defaultIonAccessTokenId = "replacement-id";
        fixture.server.defaultIonAccessToken = "replacement-token";
        LogAssert.Expect(LogType.Warning,
            "Created Cesium ion token \"Created\", but did not make it the project default because " +
            "the default token or ion session changed meanwhile.");
        Reply(create, CreatedToken);

        yield return Settle(fixture.session);
        Assert.AreEqual("replacement-token", fixture.server.defaultIonAccessToken);
        Assert.AreEqual("replacement-id", fixture.server.defaultIonAccessTokenId);
    }

    [UnityTest]
    public IEnumerator CreatedTokenDoesNotBecomeDefaultAfterDisconnect()
    {
        using var fixture = new Fixture();
        yield return fixture.Connect();

        fixture.window.createdTokenName = "Created";
        fixture.Invoke("CreateToken");
        HttpListenerContext create = null;
        yield return fixture.Request("POST", request => create = request);

        // Disconnecting cancels the request, so the completion never runs.
        fixture.CloseWindow();
        fixture.session.Disconnect();
        try { Reply(create, CreatedToken); }
        catch (Exception) { /* The client may already have dropped the request. */ }

        yield return Settle(fixture.session);
        Assert.AreEqual("original-token", fixture.server.defaultIonAccessToken);
    }

    [UnityTest]
    public IEnumerator SpecifiedTokenIsNotSavedAfterWindowCloses()
    {
        using var fixture = new Fixture();
        yield return fixture.Connect();

        // Specifying an existing token creates nothing on the server, so closing
        // the window abandons the selection.
        fixture.window.specifiedToken = "e30.eyJqdGkiOiJzcGVjaWZpZWQifQ.test";
        fixture.Invoke("SpecifyToken");
        HttpListenerContext find = null;
        yield return fixture.Request("GET", request => find = request);

        fixture.CloseWindow();
        Reply(find, "{\"id\":\"specified\",\"name\":\"Specified\",\"token\":\"e30.eyJqdGkiOiJzcGVjaWZpZWQifQ.test\"}");

        yield return Settle(fixture.session);
        Assert.AreEqual("original-token", fixture.server.defaultIonAccessToken);
        Assert.AreEqual("original-id", fixture.server.defaultIonAccessTokenId);
    }
}
