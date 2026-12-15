using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using UnityEngine;
using UnityEngine.Networking;

namespace CesiumForUnity
{
    /// <summary>
    /// Receives a download into a persistent NativeArray, off the managed heap.
    /// </summary>
    /// <remarks>
    /// Unity delivers data only through a managed byte array. Every handler shares one
    /// such array: Unity fills it and calls ReceiveData on the main thread, one call at
    /// a time, and each call copies the bytes out into the handler's NativeArray before
    /// returning. The NativeArrays come from a pool and go back to it once native code
    /// has copied the completed download, so steady streaming allocates no managed
    /// memory and reuses the same native buffers.
    /// </remarks>
    internal class NativeDownloadHandler : DownloadHandlerScript
    {
        // Unity copies at most this many bytes into the buffer before each ReceiveData call.
        internal const int SharedBufferSize = 128 * 1024;

        // A Content-Length header reserves at most this much up front.
        internal const long MaximumReservation = 128L * 1024 * 1024;

        private const int InitialCapacity = 64 * 1024;
        private const int MaximumPooledBuffers = 16;
        private const int MaximumPooledCapacity = 16 * 1024 * 1024;

        private static readonly byte[] _sharedBuffer = new byte[SharedBufferSize];
        private static readonly Stack<NativeArray<byte>> _pool = new Stack<NativeArray<byte>>();

        private NativeArray<byte> _buffer;
        private long _length;
        private int _receiveCalls;
        private int _reallocations;
        private bool _contentLengthBeforeData;

        public NativeDownloadHandler()
         : base(_sharedBuffer)
        {
        }

        // For tests and benchmarks that compare buffer sizes.
        internal NativeDownloadHandler(byte[] preallocatedBuffer)
         : base(preallocatedBuffer)
        {
        }

        /// <summary>The number of bytes received so far.</summary>
        public long receivedLength => this._length;

        internal long receivedCapacity => this._buffer.IsCreated ? this._buffer.Length : 0;
        internal int receiveCallCount => this._receiveCalls;
        internal int reallocationCount => this._reallocations;
        internal bool contentLengthBeforeData => this._contentLengthBeforeData;

        /// <summary>
        /// Copies the received bytes to native memory and returns the buffer to the pool.
        /// </summary>
        public unsafe void CopyReceivedData(IntPtr destination, long length)
        {
            if (length != this._length)
                throw new ArgumentException("The destination must hold exactly the received bytes.", nameof(length));
            if (length > 0)
                UnsafeUtility.MemCpy((void*)destination, this._buffer.GetUnsafeReadOnlyPtr(), length);
            this.ReleaseBuffer();
        }

        /// <summary>
        /// Returns the buffer to the pool. Native code calls this for every request, whether
        /// or not it completed, because a persistent NativeArray is never collected.
        /// </summary>
        public void ReleaseBuffer()
        {
            if (!this._buffer.IsCreated)
                return;
            if (_pool.Count < MaximumPooledBuffers && this._buffer.Length <= MaximumPooledCapacity)
                _pool.Push(this._buffer);
            else
                this._buffer.Dispose();
            this._buffer = default;
        }

        protected override void ReceiveContentLengthHeader(ulong contentLength)
        {
            // Content-Length may be the compressed size, so it is only a hint.
            if (this._receiveCalls == 0)
                this._contentLengthBeforeData = true;
            this.EnsureCapacity((long)Math.Min(contentLength, (ulong)MaximumReservation));
        }

        protected override unsafe bool ReceiveData(byte[] data, int dataLength)
        {
            ++this._receiveCalls;
            if (data == null || dataLength <= 0)
                return true;
            this.EnsureCapacity(this._length + dataLength);
            fixed (byte* source = data)
            {
                UnsafeUtility.MemCpy(
                    (byte*)this._buffer.GetUnsafePtr() + this._length, source, dataLength);
            }
            this._length += dataLength;
            return true;
        }

        private unsafe void EnsureCapacity(long required)
        {
            if (this._buffer.IsCreated && this._buffer.Length >= required)
                return;
            if (required > int.MaxValue)
                throw new InvalidOperationException("Cesium downloads are limited to 2 GB.");

            if (!this._buffer.IsCreated)
            {
                this._buffer = Rent((int)required);
                return;
            }

            long capacity = Math.Max(required, Math.Min((long)this._buffer.Length * 2, int.MaxValue));
            var grown = new NativeArray<byte>((int)capacity, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
            UnsafeUtility.MemCpy(grown.GetUnsafePtr(), this._buffer.GetUnsafeReadOnlyPtr(), this._length);
            this._buffer.Dispose();
            this._buffer = grown;
            ++this._reallocations;
        }

        private static NativeArray<byte> Rent(int required)
        {
            // Reuse the most recently pooled buffer if it is big enough.
            if (_pool.Count > 0)
            {
                NativeArray<byte> pooled = _pool.Pop();
                if (pooled.Length >= required)
                    return pooled;
                pooled.Dispose();
            }
            return new NativeArray<byte>(Math.Max(required, InitialCapacity), Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
        }

        internal static int pooledBufferCount => _pool.Count;

        /// <summary>Frees every pooled buffer.</summary>
        internal static void ClearPool()
        {
            while (_pool.Count > 0)
                _pool.Pop().Dispose();
        }

#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
#endif
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void RegisterCleanup()
        {
            Application.quitting -= ClearPool;
            Application.quitting += ClearPool;
#if UNITY_EDITOR
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload -= ClearPool;
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += ClearPool;
#endif
        }
    }
}
