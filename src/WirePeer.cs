using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;

namespace TableClipImg
{
    // One receive loop and one sender per authenticated session. A newer selection
    // invalidates the previous one even while awaiting an acknowledgement.
    internal sealed class WirePeer : IDisposable
    {
        internal static readonly Guid FastCapabilityId = new Guid("736e6170-6465-636b-7769-726566617374");

        internal sealed class Offer
        {
            internal readonly Guid Id = Guid.NewGuid();
            internal readonly Stopwatch Age = Stopwatch.StartNew();
            internal string[] Paths;
            internal Func<bool> Stale;
            internal int Attempts;
            internal WireBatch Description;
            internal string RejectStatus;
            internal readonly TaskCompletionSource<bool> Retired=
                new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        readonly WireIdentity identity;
        readonly CancellationTokenSource stop = new CancellationTokenSource();
        readonly SemaphoreSlim signal = new SemaphoreSlim(0,1);
        readonly SemaphoreSlim retryWake = new SemaphoreSlim(0,1);
        readonly object gate = new object();
        readonly string root;
        readonly Func<Task> starting;
        readonly Func<RemoteFileMaterializeResult,Func<bool>,Task<bool>> deliver;
        Offer selected;
        Offer latest { get { return Volatile.Read(ref selected); } set { Volatile.Write(ref selected,value); } }
        volatile Session activeSession;
        volatile bool online;
        int fastBackoff;
        long revision;
        Guid published, receiving;
        long receptionRevision;
        long recvTotalBytes, recvDoneBytes;
        internal volatile string Status = "连接中";
        internal volatile string LastTransferMetric = "";
        internal bool Online { get { return online; } }
        internal bool IsReceiving { get { return Volatile.Read(ref recvTotalBytes) > 0; } }
        internal int ReceivePercent
        {
            get
            {
                long tot = Volatile.Read(ref recvTotalBytes);
                if (tot <= 0) return 0;
                long done = Volatile.Read(ref recvDoneBytes);
                int pct = (int)((done * 100L) / tot);
                return pct < 0 ? 0 : (pct > 99 ? 99 : pct);
            }
        }

        internal static string FormatSpeedMetric(long bytes, long elapsedMs)
        {
            if (bytes <= 0) return "0 B";
            double mb = bytes / (1024.0 * 1024.0);
            string sizeStr = bytes < 1024 * 1024 ? (bytes / 1024.0).ToString("0.#") + " KB" : mb.ToString("0.##") + " MB";
            double sec = Math.Max(1L, elapsedMs) / 1000.0;
            double speedMb = (bytes / 1000000.0) / sec;
            return string.Format("{0} · {1:0.0} MB/s", sizeStr, speedMb);
        }

        internal WirePeer(WireIdentity credentials, string dropRoot, Func<Task> begin,
            Func<RemoteFileMaterializeResult,Func<bool>,Task<bool>> publish)
        {
            identity=credentials;
            root=dropRoot;
            starting=begin;
            deliver=publish;
        }

        internal void LocalChange()
        {
            Interlocked.Increment(ref revision);
            var old=Interlocked.Exchange(ref selected,null);
            if (old!=null) old.Retired.TrySetResult(true);
        }

        internal void Copy(IList<string> paths,Func<bool> stale)
        {
            if (stop.IsCancellationRequested || paths==null || paths.Count==0 || stale()) return;
            if (paths.Count>RemoteFilePasteBridge.MaxFilesPerBatch)
            {
                LocalChange();
                Status = "未送达：单次最多 128 个文件";
                return;
            }
            LocalChange();
            lock (gate)
            {
                latest = new Offer {Paths=new List<string>(paths).ToArray(),Stale=stale};
                Status = online?"正在发送":"正在等待对方上线";
                Wake();
            }
            if (!online) WakeBackoff();
        }

        // Triggered on Windows sleep resume, session unlock or network switch so a
        // stale half-open socket or 5s backoff heals immediately without waiting.
        internal void ReconnectNow()
        {
            if (stop.IsCancellationRequested) return;
            Interlocked.Exchange(ref fastBackoff, 1);
            WakeBackoff();
            var cur = activeSession;
            if (cur != null && !IsReceiving && latest == null) cur.Recycle();
        }

        void Wake() { if (signal.CurrentCount==0) signal.Release(); }
        void WakeBackoff() { if (retryWake.CurrentCount==0) { try { retryWake.Release(); } catch (SemaphoreFullException) { } } }

        bool Obsolete(Offer item)
        {
            return latest!=item || stop.IsCancellationRequested || item.Stale() ||
                item.Age.Elapsed.TotalSeconds>(item.Attempts==0?45:180);
        }

        internal async Task Run()
        {
            int delay=500;
            string reported=null;
            while (!stop.IsCancellationRequested)
            {
                string waiting="等待对方上线";
                try
                {
                    using (var session = new Session(this))
                    {
                        activeSession = session;
                        await session.Channel.Connect(identity,null,session.Token).ConfigureAwait(false);
                        delay=500;
                        Interlocked.Exchange(ref fastBackoff, 0);
                        reported=null;
                        Status="已连接";
                        online=true;
                        AppLogger.Log("WIRE connected" + (session.Channel.RelayV2 ? " v2" : ""));
                        lock (gate) if (latest!=null) Wake();
                        await session.Transfer().ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    var cert=ex as WireCertificateException;
                    if (cert!=null && !stop.IsCancellationRequested)
                    {
                        waiting=WireTrust.Explain(cert.Message);
                        if (reported!=cert.Message) AppLogger.Log("WIRE reconnect certificate "+cert.Message);
                        reported=cert.Message;
                    }
                    if (online && !stop.IsCancellationRequested) AppLogger.Log("WIRE disconnected "+ex.GetType().Name);
                }
                finally
                {
                    activeSession = null;
                    online=false;
                    Interlocked.Exchange(ref recvTotalBytes, 0);
                    Interlocked.Exchange(ref recvDoneBytes, 0);
                }
                if (stop.IsCancellationRequested) break;
                Status=waiting;
                if (Interlocked.Exchange(ref fastBackoff, 0) != 0) delay = 150;
                try { await retryWake.WaitAsync(delay, stop.Token).ConfigureAwait(false); delay = 200; }
                catch (OperationCanceledException) { break; }
                delay=Math.Min(5000,delay*2);
            }
        }

        public void Dispose()
        {
            LocalChange();
            var cur = activeSession;
            stop.Cancel();
            online=false;
            Interlocked.Exchange(ref recvTotalBytes, 0);
            Interlocked.Exchange(ref recvDoneBytes, 0);
            Status="已暂停";
            if (cur != null) { try { cur.Channel.TryCloseGracefullyAsync().Wait(80); } catch { } }
        }

        sealed class Session : IDisposable
        {
            internal readonly WireChannel Channel = new WireChannel();
            readonly WirePeer peer;
            readonly CancellationTokenSource life;
            internal CancellationToken Token { get { return life.Token; } }
            volatile bool peerFast;
            byte[] sendSlotA, sendSlotB, compressSlotA, compressSlotB, probeSlot;
            readonly byte[] headerGuidBytes = new byte[16];

            sealed class Response
            {
                internal Guid Id;
                internal readonly TaskCompletionSource<WireOp> Signal =
                    new TaskCompletionSource<WireOp>(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            volatile Response answer;
            internal Session(WirePeer peer)
            {
                this.peer=peer;
                life=CancellationTokenSource.CreateLinkedTokenSource(peer.stop.Token);
            }

            internal void Recycle()
            {
                try { life.Cancel(); } catch { }
            }

            internal async Task Transfer()
            {
                Task read=ReadLoop(), write=WriteLoop();
                await Task.WhenAny(read,write).ConfigureAwait(false);
                life.Cancel();
                await Task.WhenAll(read,write).ConfigureAwait(false);
            }

            public void Dispose()
            {
                life.Cancel();
                Channel.Dispose();
                life.Dispose();
            }

            async Task WriteLoop()
            {
                // Advertise v3.4.3+ coalesced & compressed streaming capability.
                // Older v3.4.2 receivers ignore unknown 17-byte non-active control frames.
                await SendOp(WireOp.Fast, FastCapabilityId).ConfigureAwait(false);
                while (true)
                {
                    await peer.signal.WaitAsync(Token).ConfigureAwait(false);
                    var item=peer.latest;
                    if (item==null) continue;
                    if (peer.Obsolete(item) || item.Attempts>=3)
                    {
                        if (Interlocked.CompareExchange(ref peer.selected,null,item)==item)
                            peer.Status = item.RejectStatus ?? "未送达，请重新复制";
                        continue;
                    }
                    item.Attempts++;
                    bool ok=false;
                    var swSend = Stopwatch.StartNew();
                    try
                    {
                        peer.Status=item.Attempts==1?"正在发送":"重新发送中";
                        ok=await WriteOne(item).ConfigureAwait(false);
                    }
                    catch (InvalidDataException)
                    {
                        item.RejectStatus = WireBatch.ExplainReject(item.Paths);
                        item.Attempts=3;
                    }
                    catch (UnauthorizedAccessException)
                    {
                        item.RejectStatus = "未送达：无源文件读取权限";
                        item.Attempts=3;
                    }
                    catch (IOException) { if (Token.IsCancellationRequested) throw; }
                    finally { answer=null; }
                    if (ok)
                    {
                        swSend.Stop();
                        long sentBytes = item.Description != null ? item.Description.Files.TotalBytes : 0L;
                        peer.LastTransferMetric = FormatSpeedMetric(sentBytes, swSend.ElapsedMilliseconds);
                        Interlocked.CompareExchange(ref peer.selected,null,item);
                        peer.Status="对方已接收";
                        AppLogger.Log("WIRE delivered id="+Short(item.Id)+" bytes="+sentBytes+
                            " ms="+swSend.ElapsedMilliseconds+" attempt="+item.Attempts);
                    }
                    else
                    {
                        await SendOp(WireOp.Cancel,item.Id).ConfigureAwait(false);
                        if (peer.latest!=item) continue;
                        if (peer.Obsolete(item) || item.Attempts>=3)
                        {
                            Interlocked.CompareExchange(ref peer.selected,null,item);
                            peer.Status = item.RejectStatus ?? "未送达，请重新复制";
                            AppLogger.Log("WIRE aborted id="+Short(item.Id));
                        }
                        else
                        {
                            await Task.Delay(200,Token).ConfigureAwait(false);
                            lock (peer.gate) peer.Wake();
                        }
                    }
                }
            }

            // Adaptive 4 KiB entropy probe (<20 us): skips compression with zero penalty on
            // already-compressed files (.pptx/.zip/.jpg/.mp4) while shrinking CSV/JSON/log/BMP/code 3-15x.
            int TryCompressPayload(byte[] rawFrame, int payloadLen, byte[] dstFrame, ref int skipChunks)
            {
                if (payloadLen < 512) return 0;
                if (skipChunks > 0) { skipChunks--; return 0; }
                if (probeSlot == null) probeSlot = new byte[4608];
                int sampleLen = Math.Min(payloadLen, 4096);
                using (var probeStream = new MemoryStream(probeSlot, 0, probeSlot.Length, true))
                {
                    using (var ds = new DeflateStream(probeStream, CompressionLevel.Fastest, true))
                    {
                        try { ds.Write(rawFrame, 17, sampleLen); }
                        catch (NotSupportedException) { skipChunks = 16; return 0; }
                    }
                    if (probeStream.Position > (sampleLen * 82) / 100)
                    {
                        skipChunks = 16;
                        return 0;
                    }
                }
                int maxAllowed = payloadLen - 64;
                if (maxAllowed <= 0) return 0;
                using (var compStream = new MemoryStream(dstFrame, 17, maxAllowed, true))
                {
                    try
                    {
                        using (var ds = new DeflateStream(compStream, CompressionLevel.Fastest, true))
                            ds.Write(rawFrame, 17, payloadLen);
                    }
                    catch (NotSupportedException)
                    {
                        // MemoryStream fixed-capacity overflow means compressed output wasn't smaller.
                        skipChunks = 8;
                        return 0;
                    }
                    return (int)compStream.Position;
                }
            }

            async Task<bool> WriteOne(Offer item)
            {
                Func<bool> stale=()=>peer.Obsolete(item);
                if (item.Description==null)
                {
                    try { item.Description=WireBatch.Describe(item.Id,item.Paths,stale); }
                    catch (OperationCanceledException) { return false; }
                }
                if (stale()) return false;
                var batch=item.Description;
                var ready=answer=new Response {Id=item.Id};
                await Channel.Send(batch.Manifest(),Token).ConfigureAwait(false);

                bool fast = peerFast;
                int chunkCap = fast ? (Channel.RelayV2 ? WireChannel.FastChunk : WireChannel.RelayV1FastChunk) : WireChannel.Chunk;
                if (sendSlotA == null) sendSlotA = new byte[17 + WireChannel.FastChunk];
                if (fast && sendSlotB == null) sendSlotB = new byte[17 + WireChannel.FastChunk];
                if (fast && compressSlotA == null) compressSlotA = new byte[17 + WireChannel.FastChunk];
                if (fast && compressSlotB == null) compressSlotB = new byte[17 + WireChannel.FastChunk];

                byte[] curBuf = sendSlotA, altBuf = fast ? sendSlotB : sendSlotA;
                byte[] curComp = compressSlotA, altComp = compressSlotB;
                int filled = 0, skipCompress = 0, lastPct = -1;
                long sentSoFar = 0, totalBytes = batch.Files.TotalBytes;
                Task inFlightSend = null;

                Func<Task> flushCurrent = async () =>
                {
                    if (filled <= 0) return;
                    byte[] sendArr = curBuf;
                    int sendLen = 17 + filled;
                    WireOp sendOp = WireOp.Data;
                    if (fast)
                    {
                        int compLen = TryCompressPayload(curBuf, filled, curComp, ref skipCompress);
                        if (compLen > 0)
                        {
                            if (inFlightSend != null) { await inFlightSend.ConfigureAwait(false); inFlightSend = null; }
                            WireBatch.WriteHeader(curComp, WireOp.DataDeflate, item.Id);
                            inFlightSend = Channel.SendSlice(curComp, 0, 17 + compLen, Token);
                            var tmpComp = curComp; curComp = altComp; altComp = tmpComp;
                            sentSoFar += filled;
                            filled = 0;
                            if (totalBytes >= 2 * 1024 * 1024)
                            {
                                int pct = (int)((sentSoFar * 100L) / totalBytes);
                                if (pct >= lastPct + 5 && pct < 100) { lastPct = pct; peer.Status = "正在发送 " + pct + "%"; }
                            }
                            return;
                        }
                    }
                    WireBatch.WriteHeader(sendArr, sendOp, item.Id);
                    if (inFlightSend != null) { await inFlightSend.ConfigureAwait(false); inFlightSend = null; }
                    if (fast)
                    {
                        inFlightSend = Channel.SendSlice(sendArr, 0, sendLen, Token);
                        var tmp = curBuf; curBuf = altBuf; altBuf = tmp;
                    }
                    else
                    {
                        await Channel.SendSlice(sendArr, 0, sendLen, Token).ConfigureAwait(false);
                    }
                    sentSoFar += filled;
                    filled = 0;
                    if (totalBytes >= 2 * 1024 * 1024)
                    {
                        int pct = (int)((sentSoFar * 100L) / totalBytes);
                        if (pct >= lastPct + 5 && pct < 100) { lastPct = pct; peer.Status = "正在发送 " + pct + "%"; }
                    }
                };

                System.Runtime.ExceptionServices.ExceptionDispatchInfo streamFailure = null;
                try
                {
                    for (int i=0;i<item.Paths.Length;i++)
                    {
                        if (stale() || ready.Signal.Task.IsCompleted) break;
                        skipCompress = 0;
                        string path=WireBatch.Ordinary(batch.Files.LocalFilePaths[i]);
                        long expectedLen = batch.Files.ActualFileSizes[i];
                        using (var source=new FileStream(path,FileMode.Open,FileAccess.Read,
                            FileShare.ReadWrite|FileShare.Delete,4096,FileOptions.SequentialScan))
                        {
                            long remaining=expectedLen;
                            if (source.Length!=remaining)
                            {
                                if (inFlightSend != null) { await inFlightSend.ConfigureAwait(false); inFlightSend = null; }
                                return false;
                            }
                            while (remaining>0 && !ready.Signal.Task.IsCompleted)
                            {
                                if (stale())
                                {
                                    if (inFlightSend != null) { await inFlightSend.ConfigureAwait(false); inFlightSend = null; }
                                    return false;
                                }
                                int space = chunkCap - filled;
                                int want = (int)Math.Min(remaining, space);
                                int n=source.Read(curBuf, 17 + filled, want);
                                if (n==0)
                                {
                                    if (inFlightSend != null) { await inFlightSend.ConfigureAwait(false); inFlightSend = null; }
                                    return false;
                                }
                                remaining-=n;
                                filled+=n;
                                if (filled == chunkCap || (!fast && remaining == 0))
                                    await flushCurrent().ConfigureAwait(false);
                            }
                        }
                    }
                    if (filled > 0 && !stale() && !ready.Signal.Task.IsCompleted)
                        await flushCurrent().ConfigureAwait(false);
                    if (inFlightSend != null) { await inFlightSend.ConfigureAwait(false); inFlightSend = null; }
                }
                catch (Exception ex)
                {
                    streamFailure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex);
                }
                if (inFlightSend != null)
                {
                    try { await inFlightSend.ConfigureAwait(false); } catch { }
                    inFlightSend = null;
                }
                if (streamFailure != null) streamFailure.Throw();

                if (!ready.Signal.Task.IsCompleted)
                {
                    if (stale()) return false;
                    await SendOp(WireOp.Verify,item.Id).ConfigureAwait(false);
                }
                var result=await Wait(ready,item).ConfigureAwait(false);
                if (result==WireOp.Duplicate) return true;
                if (result!=WireOp.Ready || stale()) return false;
                // File editors may replace the file while it is being streamed.
                for (int i=0;i<item.Paths.Length;i++)
                {
                    if (stale() || RemoteFilePasteBridge.TryComputeFileSha256Hex(WireBatch.Ordinary(batch.Files.LocalFilePaths[i]),
                        batch.Files.ActualFileSizes[i])!=batch.Files.ActualFileSha256s[i]) return false;
                }
                if (stale()) return false;
                var stored=answer=new Response {Id=item.Id};
                await SendOp(WireOp.Commit,item.Id).ConfigureAwait(false);
                return await Wait(stored,item).ConfigureAwait(false)==WireOp.Stored;
            }

            async Task<WireOp> Wait(Response response,Offer item)
            {
                var task=response.Signal.Task;
                using (var cts=CancellationTokenSource.CreateLinkedTokenSource(Token))
                {
                    var done=await Task.WhenAny(task,item.Retired.Task,Task.Delay(30000,cts.Token)).ConfigureAwait(false);
                    cts.Cancel();
                    if (done==item.Retired.Task) return WireOp.Cancel;
                    if (done!=task) throw new TimeoutException();
                }
                return await task.ConfigureAwait(false);
            }

            Task SendOp(WireOp op,Guid id) { return Channel.Send(WireBatch.Packet(op,id),Token); }
            static string Short(Guid id) { return id.ToString("N").Substring(0,8); }

            async Task ReadLoop()
            {
                WireBatch current=null;
                int lastRecvPct = -1;
                Func<bool> stale=()=>Token.IsCancellationRequested || peer.receptionRevision!=Interlocked.Read(ref peer.revision);
                try
                {
                    while (true)
                    {
                        ArraySegment<byte> frame = await Channel.ReadSlice(Token, current != null ? 30000 : 0).ConfigureAwait(false);
                        if (frame.Count<17) throw new InvalidDataException();
                        var op=(WireOp)frame.Array[frame.Offset];
                        Buffer.BlockCopy(frame.Array, frame.Offset + 1, headerGuidBytes, 0, 16);
                        Guid id=new Guid(headerGuidBytes);
                        if (id==Guid.Empty || (op!=WireOp.Start && op!=WireOp.Data && op!=WireOp.DataDeflate && frame.Count!=17))
                            throw new InvalidDataException();
                        if (op == WireOp.Fast && id == FastCapabilityId)
                        {
                            peerFast = true;
                            continue;
                        }
                        if (op==WireOp.Ready || op==WireOp.Stored || op==WireOp.Reject || op==WireOp.Duplicate)
                        {
                            var ack=answer;
                            if (ack!=null && ack.Id==id) ack.Signal.TrySetResult(op);
                            continue;
                        }
                        if (op==WireOp.Start)
                        {
                            if (current!=null) {current.Dispose(); current=null;}
                            Interlocked.Exchange(ref peer.recvTotalBytes, 0);
                            Interlocked.Exchange(ref peer.recvDoneBytes, 0);
                            lastRecvPct = -1;
                            if (id==peer.published)
                            {
                                await SendOp(WireOp.Duplicate,id).ConfigureAwait(false);
                                continue;
                            }
                            if (peer.receiving!=id)
                            {
                                peer.receiving=id;
                                peer.receptionRevision=Interlocked.Read(ref peer.revision);
                            }
                            if (stale()) { await SendOp(WireOp.Reject,id).ConfigureAwait(false); continue; }
                            current=WireBatch.Begin(id,frame,peer.root);
                            Interlocked.Exchange(ref peer.recvTotalBytes, Math.Max(1L, current.Files.TotalBytes));
                            peer.Status="正在接收";
                            await peer.starting().ConfigureAwait(false);
                            continue;
                        }
                        if (current==null || current.Id!=id) continue;
                        if (op==WireOp.Cancel)
                        {
                            current.Dispose(); current=null;
                            Interlocked.Exchange(ref peer.recvTotalBytes, 0);
                            Interlocked.Exchange(ref peer.recvDoneBytes, 0);
                            peer.Status="已取消接收";
                            continue;
                        }
                        if (!stale() && current.Clock.Elapsed.TotalSeconds<=180)
                        {
                            if (op==WireOp.Data || op==WireOp.DataDeflate)
                            {
                                int maxChunk = peerFast ? (Channel.RelayV2 ? WireChannel.FastChunk : WireChannel.RelayV1FastChunk) : WireChannel.Chunk;
                                current.AppendFrame(frame, op == WireOp.DataDeflate, maxChunk, peerFast);
                                Interlocked.Exchange(ref peer.recvDoneBytes, current.ReceivedBytes);
                                if (current.Files.TotalBytes >= 2 * 1024 * 1024)
                                {
                                    int pct = peer.ReceivePercent;
                                    if (pct >= lastRecvPct + 5) { lastRecvPct = pct; peer.Status = "正在接收 " + pct + "%"; }
                                }
                                continue;
                            }
                            if (op==WireOp.Verify && current.Verify(stale))
                            {
                                await SendOp(WireOp.Ready,id).ConfigureAwait(false);
                                continue;
                            }
                            if (op==WireOp.Commit && current.Verified)
                            {
                                current.Files.ElapsedMs=current.Clock.ElapsedMilliseconds;
                                current.Published=await peer.deliver(current.Files,stale).ConfigureAwait(false);
                                if (current.Published)
                                {
                                    peer.published=id;
                                    peer.LastTransferMetric = FormatSpeedMetric(current.Files.TotalBytes, current.Files.ElapsedMs);
                                    peer.Status="已接收 "+current.Files.LocalFilePaths.Count+" 个文件";
                                    AppLogger.Log("WIRE received id="+Short(id)+" files="+current.Files.LocalFilePaths.Count+
                                        " bytes="+current.Files.TotalBytes+" ms="+current.Files.ElapsedMs);
                                }
                            }
                        }
                        bool delivered=current.Published;
                        current.Dispose();
                        current=null;
                        Interlocked.Exchange(ref peer.recvTotalBytes, 0);
                        Interlocked.Exchange(ref peer.recvDoneBytes, 0);
                        if (!delivered) peer.Status="已放弃失效或不完整的文件";
                        await SendOp(delivered?WireOp.Stored:WireOp.Reject,id).ConfigureAwait(false);
                    }
                }
                finally
                {
                    Interlocked.Exchange(ref peer.recvTotalBytes, 0);
                    Interlocked.Exchange(ref peer.recvDoneBytes, 0);
                    if (current!=null) current.Dispose();
                }
            }
        }
    }
}
