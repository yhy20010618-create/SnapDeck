using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace TableClipImg
{
    // One receive loop and one sender per authenticated session. A newer selection
    // invalidates the previous one even while awaiting an acknowledgement.
    internal sealed class WirePeer : IDisposable
    {
        internal sealed class Offer
        {
            internal readonly Guid Id = Guid.NewGuid();
            internal readonly Stopwatch Age = Stopwatch.StartNew();
            internal string[] Paths;
            internal Func<bool> Stale;
            internal int Attempts;
            internal WireBatch Description;
            internal readonly TaskCompletionSource<bool> Retired=
                new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        readonly WireIdentity identity;
        readonly CancellationTokenSource stop = new CancellationTokenSource();
        readonly SemaphoreSlim signal = new SemaphoreSlim(0,1);
        readonly object gate = new object();
        readonly string root;
        readonly Func<Task> starting;
        readonly Func<RemoteFileMaterializeResult,Func<bool>,Task<bool>> deliver;
        Offer selected;
        Offer latest { get { return Volatile.Read(ref selected); } set { Volatile.Write(ref selected,value); } }
        volatile bool online;
        long revision;
        Guid published, receiving;
        long receptionRevision;
        internal volatile string Status = "连接中";
        internal bool Online { get { return online; } }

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
            if (stop.IsCancellationRequested || paths==null || paths.Count==0 ||
                paths.Count>RemoteFilePasteBridge.MaxFilesPerBatch || stale()) return;
            LocalChange();
            lock (gate)
            {
                latest = new Offer {Paths=new List<string>(paths).ToArray(),Stale=stale};
                Status = online?"正在发送":"正在等待对方上线";
                Wake();
            }
        }

        void Wake() { if (signal.CurrentCount==0) signal.Release(); }

        bool Obsolete(Offer item)
        {
            return latest!=item || stop.IsCancellationRequested || item.Stale() ||
                item.Age.Elapsed.TotalSeconds>(item.Attempts==0?15:180);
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
                        await session.Channel.Connect(identity,null,session.Token).ConfigureAwait(false);
                        delay=500;
                        reported=null;
                        Status="已连接";
                        online=true;
                        AppLogger.Log("WIRE connected");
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
                finally { online=false; }
                if (stop.IsCancellationRequested) break;
                Status=waiting;
                try { await Task.Delay(delay,stop.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
                delay=Math.Min(5000,delay*2);
            }
        }

        public void Dispose()
        {
            LocalChange();
            stop.Cancel();
            online=false;
            Status="已暂停";
        }

        sealed class Session : IDisposable
        {
            internal readonly WireChannel Channel = new WireChannel();
            readonly WirePeer peer;
            readonly CancellationTokenSource life;
            internal CancellationToken Token { get { return life.Token; } }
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
                while (true)
                {
                    await peer.signal.WaitAsync(Token).ConfigureAwait(false);
                    var item=peer.latest;
                    if (item==null) continue;
                    if (peer.Obsolete(item) || item.Attempts>=3)
                    {
                        if (Interlocked.CompareExchange(ref peer.selected,null,item)==item)
                            peer.Status="未送达，请重新复制";
                        continue;
                    }
                    item.Attempts++;
                    bool ok=false;
                    try
                    {
                        peer.Status=item.Attempts==1?"正在发送":"重新发送中";
                        ok=await WriteOne(item).ConfigureAwait(false);
                    }
                    catch (InvalidDataException) { item.Attempts=3; }
                    catch (UnauthorizedAccessException) { item.Attempts=3; }
                    catch (IOException) { if (Token.IsCancellationRequested) throw; }
                    finally { answer=null; }
                    if (ok)
                    {
                        Interlocked.CompareExchange(ref peer.selected,null,item);
                        peer.Status="对方已接收";
                        AppLogger.Log("WIRE delivered id="+Short(item.Id)+" attempt="+item.Attempts);
                    }
                    else
                    {
                        await SendOp(WireOp.Cancel,item.Id).ConfigureAwait(false);
                        if (peer.latest!=item) continue;
                        if (peer.Obsolete(item) || item.Attempts>=3)
                        {
                            Interlocked.CompareExchange(ref peer.selected,null,item);
                            peer.Status="未送达，请重新复制";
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
                var buffer=WireBatch.Packet(WireOp.Data,item.Id,WireChannel.Chunk);
                for (int i=0;i<item.Paths.Length;i++)
                {
                    if (stale() || ready.Signal.Task.IsCompleted) break;
                    string path=WireBatch.Ordinary(batch.Files.LocalFilePaths[i]);
                    using (var source=new FileStream(path,FileMode.Open,FileAccess.Read,
                        FileShare.ReadWrite|FileShare.Delete,WireChannel.Chunk))
                    {
                        long remaining=batch.Files.ActualFileSizes[i];
                        if (source.Length!=remaining) return false;
                        while (remaining>0 && !ready.Signal.Task.IsCompleted)
                        {
                            if (stale()) return false;
                            int n=source.Read(buffer,17,(int)Math.Min(remaining,WireChannel.Chunk));
                            if (n==0) return false;
                            remaining-=n;
                            var packet=buffer;
                            if (n!=WireChannel.Chunk)
                            {
                                packet=new byte[n+17];
                                Buffer.BlockCopy(buffer,0,packet,0,n+17);
                            }
                            await Channel.Send(packet,Token).ConfigureAwait(false);
                        }
                    }
                }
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
                Func<bool> stale=()=>Token.IsCancellationRequested || peer.receptionRevision!=Interlocked.Read(ref peer.revision);
                try
                {
                    while (true)
                    {
                        byte[] frame;
                        using (var timeout=CancellationTokenSource.CreateLinkedTokenSource(Token))
                        {
                            if (current!=null) timeout.CancelAfter(30000);
                            frame=await Channel.Read(timeout.Token).ConfigureAwait(false);
                        }
                        if (frame.Length<17) throw new InvalidDataException();
                        var op=(WireOp)frame[0];
                        byte[] bytes=new byte[16];
                        Buffer.BlockCopy(frame,1,bytes,0,16);
                        Guid id=new Guid(bytes);
                        if (id==Guid.Empty || (op!=WireOp.Start && op!=WireOp.Data && frame.Length!=17))
                            throw new InvalidDataException();
                        if (op==WireOp.Ready || op==WireOp.Stored || op==WireOp.Reject || op==WireOp.Duplicate)
                        {
                            var ack=answer;
                            if (ack!=null && ack.Id==id) ack.Signal.TrySetResult(op);
                            continue;
                        }
                        if (op==WireOp.Start)
                        {
                            if (current!=null) {current.Dispose(); current=null;}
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
                            peer.Status="正在接收";
                            await peer.starting().ConfigureAwait(false);
                            continue;
                        }
                        if (current==null || current.Id!=id) continue;
                        if (op==WireOp.Cancel) { current.Dispose(); current=null; peer.Status="已取消接收"; continue; }
                        if (!stale() && current.Clock.Elapsed.TotalSeconds<=180)
                        {
                            if (op==WireOp.Data) { current.Append(frame); continue; }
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
                                    peer.Status="已接收 "+current.Files.LocalFilePaths.Count+" 个文件";
                                    AppLogger.Log("WIRE received id="+Short(id)+" files="+current.Files.LocalFilePaths.Count+
                                        " bytes="+current.Files.TotalBytes+" ms="+current.Files.ElapsedMs);
                                }
                            }
                        }
                        bool delivered=current.Published;
                        current.Dispose();
                        current=null;
                        if (!delivered) peer.Status="已放弃失效或不完整的文件";
                        await SendOp(delivered?WireOp.Stored:WireOp.Reject,id).ConfigureAwait(false);
                    }
                }
                finally { if (current!=null) current.Dispose(); }
            }
        }
    }
}
