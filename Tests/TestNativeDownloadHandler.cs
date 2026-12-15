using CesiumForUnity;
using NUnit.Framework;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.TestTools;

// Downloads through NativeDownloadHandler from a local server. Every handler
// shares one preallocated buffer, so concurrent downloads must still each
// receive exactly their own bytes.
public class TestNativeDownloadHandler
{
    private sealed class PayloadServer : IDisposable
    {
        private readonly HttpListener _listener = new HttpListener();
        private readonly Thread _thread;
        public readonly string url;

        public PayloadServer()
        {
            var socket = new TcpListener(IPAddress.Loopback, 0);
            socket.Start();
            url = "http://" + socket.LocalEndpoint + "/";
            socket.Stop();
            _listener.Prefixes.Add(url);
            _listener.Start();
            _thread = new Thread(Serve) { IsBackground = true };
            _thread.Start();
        }

        // /<seed>/<size>/<chunked 0|1>
        private void Serve()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext context;
                try { context = _listener.GetContext(); }
                catch (Exception) { return; }
                ThreadPool.QueueUserWorkItem(_ => Respond(context));
            }
        }

        private static void Respond(HttpListenerContext context)
        {
            try
            {
                string[] parts = context.Request.Url.AbsolutePath.Trim('/').Split('/');
                byte[] payload = CachedPayload(int.Parse(parts[0]), int.Parse(parts[1]));
                bool chunked = parts[2] == "1";
                var response = context.Response;
                response.Headers["Cache-Control"] = "no-store";
                response.ContentType = "application/octet-stream";
                if (chunked)
                    response.SendChunked = true;
                else
                    response.ContentLength64 = payload.Length;
                // Write in uneven pieces so concurrent downloads arrive interleaved.
                int offset = 0, piece = 7919;
                while (offset < payload.Length)
                {
                    int count = Math.Min(piece, payload.Length - offset);
                    response.OutputStream.Write(payload, offset, count);
                    offset += count;
                    piece = piece * 3 % 65521 + 4096;
                }
                response.Close();
            }
            catch (Exception)
            {
                // The client went away.
            }
        }

        public void Dispose()
        {
            _listener.Close();
        }
    }

    internal static byte[] Payload(int seed, int size)
    {
        var bytes = new byte[size];
        new System.Random(seed).NextBytes(bytes);
        return bytes;
    }

    // The server reuses payloads so that its own allocations don't swamp the
    // benchmark's GC numbers.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(int, int), byte[]> _payloads =
        new System.Collections.Concurrent.ConcurrentDictionary<(int, int), byte[]>();

    private static byte[] CachedPayload(int seed, int size) =>
        _payloads.GetOrAdd((seed, size), key => Payload(key.Item1, key.Item2));

    // Copies the download out exactly as native code does, which also returns
    // the handler's buffer to the pool.
    private static byte[] Received(NativeDownloadHandler handler)
    {
        var bytes = new byte[handler.receivedLength];
        var pin = System.Runtime.InteropServices.GCHandle.Alloc(bytes, System.Runtime.InteropServices.GCHandleType.Pinned);
        try { handler.CopyReceivedData(pin.AddrOfPinnedObject(), bytes.Length); }
        finally { pin.Free(); }
        return bytes;
    }

    private struct Download
    {
        public UnityWebRequest request;
        public NativeDownloadHandler handler;
        public int seed, size;
        public bool chunked;
    }

    private static Download Start(PayloadServer server, int seed, int size, bool chunked, byte[] buffer = null)
    {
        var handler = buffer == null ? new NativeDownloadHandler() : new NativeDownloadHandler(buffer);
        var request = new UnityWebRequest($"{server.url}{seed}/{size}/{(chunked ? 1 : 0)}", "GET", handler, null);
        request.SendWebRequest();
        return new Download { request = request, handler = handler, seed = seed, size = size, chunked = chunked };
    }

    private static IEnumerator WaitAll(List<Download> downloads)
    {
        double deadline = Time.realtimeSinceStartupAsDouble + 60;
        while (downloads.Any(d => !d.request.isDone))
        {
            Assert.Less(Time.realtimeSinceStartupAsDouble, deadline, "Downloads timed out.");
            yield return null;
        }
    }

    [UnityTest]
    public IEnumerator ConcurrentDownloadsReceiveTheirOwnBytes()
    {
        using var server = new PayloadServer();
        var downloads = new List<Download>();
        for (int i = 0; i < 12; ++i)
            downloads.Add(Start(server, 1000 + i, 600_000 + i * 97_003, chunked: i % 2 == 1));
        try
        {
            yield return WaitAll(downloads);
            int sizedUpFront = 0;
            foreach (Download d in downloads)
            {
                Assert.AreEqual(UnityWebRequest.Result.Success, d.request.result, d.request.error);
                Assert.AreEqual(d.size, d.handler.receivedLength, $"Length of payload {d.seed}");
                Assert.LessOrEqual(d.handler.receiveCallCount,
                    d.size / 1024 + 2, "Calls should not be smaller than about 1 KB on average.");
                if (!d.chunked)
                {
                    // Unity usually reports Content-Length before the first data, but
                    // not always. When it does, the buffer never has to grow.
                    if (d.handler.contentLengthBeforeData)
                    {
                        ++sizedUpFront;
                        Assert.AreEqual(0, d.handler.reallocationCount, $"Reallocations of payload {d.seed}");
                    }
                    Assert.GreaterOrEqual(d.handler.receivedCapacity, d.size);
                }
                CollectionAssert.AreEqual(Payload(d.seed, d.size), Received(d.handler), $"Bytes of payload {d.seed}");
                Assert.AreEqual(0, d.handler.receivedCapacity, "The buffer goes back to the pool.");
            }
            Assert.Greater(sizedUpFront, 0, "Content-Length never arrived before the data.");
            Assert.Greater(NativeDownloadHandler.pooledBufferCount, 0);
        }
        finally
        {
            foreach (Download d in downloads)
                d.request.Dispose();
        }
    }

    [UnityTest]
    public IEnumerator EmptyAndTinyBodiesAreReceived()
    {
        using var server = new PayloadServer();
        var downloads = new List<Download>
        {
            Start(server, 1, 0, chunked: false),
            Start(server, 2, 1, chunked: false),
            Start(server, 3, 1, chunked: true),
            Start(server, 4, NativeDownloadHandler.SharedBufferSize, chunked: false),
            Start(server, 5, NativeDownloadHandler.SharedBufferSize + 1, chunked: true),
        };
        try
        {
            yield return WaitAll(downloads);
            foreach (Download d in downloads)
            {
                Assert.AreEqual(UnityWebRequest.Result.Success, d.request.result, d.request.error);
                Assert.AreEqual(d.size, d.handler.receivedLength);
                CollectionAssert.AreEqual(Payload(d.seed, d.size), Received(d.handler));
            }
        }
        finally
        {
            foreach (Download d in downloads)
                d.request.Dispose();
        }
    }

    [UnityTest]
    public IEnumerator PooledBuffersAreReusedAndReleasedOnFailure()
    {
        using var server = new PayloadServer();
        NativeDownloadHandler.ClearPool();

        var first = new List<Download> { Start(server, 7, 300_000, chunked: false) };
        yield return WaitAll(first);
        Received(first[0].handler);
        first[0].request.Dispose();
        Assert.AreEqual(1, NativeDownloadHandler.pooledBufferCount);

        // A request that never copies its data still returns the buffer.
        var second = new List<Download> { Start(server, 8, 200_000, chunked: false) };
        Assert.AreEqual(1, NativeDownloadHandler.pooledBufferCount);
        yield return WaitAll(second);
        Assert.AreEqual(0, NativeDownloadHandler.pooledBufferCount, "The download rented the pooled buffer.");
        second[0].handler.ReleaseBuffer();
        second[0].request.Dispose();
        Assert.AreEqual(1, NativeDownloadHandler.pooledBufferCount);
        NativeDownloadHandler.ClearPool();
        Assert.AreEqual(0, NativeDownloadHandler.pooledBufferCount);
    }

    // Compares a new 16 KB managed buffer per request with the shared 128 KB
    // buffer. Opt-in because it only reports numbers.
    [UnityTest, Explicit, Category("Benchmark")]
    public IEnumerator ProfileDownloadBuffers()
    {
        using var server = new PayloadServer();
        var sizes = Enumerable.Range(0, 48).Select(i => (seed: 5000 + i, size: 256_000 + i * 31_013)).ToArray();
        foreach (var (seed, size) in sizes)
            CachedPayload(seed, size);

        foreach (string mode in new[] { "perRequest16K", "shared128K", "perRequest16K", "shared128K" })
        {
            var buffers = mode == "perRequest16K" ? sizes.Select(_ => new byte[16384]).ToArray() : null;
            using var gc = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");
            var downloads = new List<Download>();
            long gcBytes = 0;
            for (int i = 0; i < sizes.Length; ++i)
                downloads.Add(Start(server, sizes[i].seed, sizes[i].size, chunked: i % 4 == 3, buffers?[i]));
            double start = Time.realtimeSinceStartupAsDouble;
            int frames = 0;
            while (downloads.Any(d => !d.request.isDone))
            {
                yield return null;
                gcBytes += gc.LastValue;
                ++frames;
            }
            double seconds = Time.realtimeSinceStartupAsDouble - start;
            long bytes = downloads.Sum(d => d.handler.receivedLength);
            int calls = downloads.Sum(d => d.handler.receiveCallCount);
            int reallocations = downloads.Sum(d => d.handler.reallocationCount);
            foreach (Download d in downloads)
            {
                d.handler.ReleaseBuffer();
                d.request.Dispose();
            }
            Debug.Log($"CesiumDownloadBuffers,{mode},bytes={bytes},calls={calls}," +
                      $"bytesPerCall={bytes / Math.Max(1, calls)},reallocations={reallocations}," +
                      $"gcBytes={gcBytes},frames={frames},seconds={seconds:F3}");
        }
    }
}
