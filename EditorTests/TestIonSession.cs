using CesiumForUnity;
using NUnit.Framework;
using System;
using System.Collections;
using System.Net;
using System.Net.Sockets;
using System.Text;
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

    [UnityTest]
    public IEnumerator DelayedAssetsCannotReplaceNewLogin()
    {
        var socket = new TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        string url = "http://" + socket.LocalEndpoint + "/";
        socket.Stop();
        using var listener = new HttpListener();
        listener.Prefixes.Add(url);
        listener.Start();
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
