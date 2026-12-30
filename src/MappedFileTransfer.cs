using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TableClipImg
{
    using F = RemoteFilePasteBridge;

    // The existing VDI Windows drive is a data channel, never a source of filenames
    // or commands. Both sides must independently observe the same clipboard selection.
    internal static class MappedFileTransfer
    {
        const string Folder = "FileLink-v1";
        const int RequestWait = 1800;
        static readonly object Sync = new object();
        static readonly string Session = Guid.NewGuid().ToString("N");
        static Timer heartbeat;
        static volatile string hostRoot;
        static volatile bool enabled, guest;
        static int generation;
        static int activeReceive;
        internal static bool Receiving { get { return Volatile.Read(ref activeReceive)!=0; } }
        static readonly SemaphoreSlim sendSlot = new SemaphoreSlim(1,1);

        internal static void Configure(bool active, bool cloud, string appDir)
        {
            lock (Sync)
            {
                Interlocked.Increment(ref generation);
                enabled = active;
                guest = cloud;
                if (heartbeat != null) { heartbeat.Dispose(); heartbeat = null; }
                string previous = hostRoot;
                hostRoot = null;
                if (previous != null) Remove(Path.Combine(previous, Session + ".live"));
                if (!active || cloud) return;
                int epoch = generation;
                heartbeat = new Timer(delegate {
                    lock (Sync)
                    {
                        if (generation != epoch) return;
                        try
                        {
                            if (!F.IsProcessRunning("uSmartView_VDI_Client"))
                            {
                                if (hostRoot != null) Remove(Path.Combine(hostRoot, Session + ".live"));
                                hostRoot = null;
                                return;
                            }
                            string dir = Path.Combine(appDir, Folder);
                            if (!SafeDirectory(appDir)) return;
                            Directory.CreateDirectory(dir);
                            if (!SafeDirectory(dir)) return;
                            string marker = Path.Combine(dir, Session + ".live");
                            if (!File.Exists(marker)) Signal(marker);
                            else if (SafeFile(marker)) File.SetLastWriteTimeUtc(marker, DateTime.UtcNow);
                            else return;
                            hostRoot = dir;
                            Sweep(dir);
                        }
                        catch { hostRoot = null; }
                    }
                }, null, 0, 8000);
            }
        }

        static bool SafeDirectory(string path)
        {
            for (var dir = new DirectoryInfo(path); dir != null; dir = dir.Parent)
                if (!dir.Exists || (dir.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            return true;
        }

        static bool SafeFile(string path)
        {
            var fi = new FileInfo(path);
            return fi.Exists && (fi.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0;
        }

        static bool Id(string s)
        {
            Guid id;
            return s.Length == 32 && Guid.TryParseExact(s,"N",out id);
        }

        static void Sweep(string dir)
        {
            foreach (var item in new DirectoryInfo(dir).EnumerateFiles())
            {
                if (DateTime.UtcNow - item.LastWriteTimeUtc < TimeSpan.FromMinutes(5)) continue;
                string[] p = item.Name.Split('.');
                if (p.Length == 2 && Id(p[0]) && p[1] == "live") Remove(item.FullName);
                if (p.Length == 5 && Id(p[0]) && (p[1]=="up" || p[1]=="down") &&
                    p[2].Length == 64 && Id(p[3]) && Array.IndexOf(Suffixes, "."+p[4]) >= 0) Remove(item.FullName);
            }
        }

        // Only the VDI provider's redirected Windows volume qualifies. Do not use
        // arbitrary network volumes, sync drives or a hard-coded username/drive letter.
        internal static string FindHost()
        {
            string match = null;
            foreach (DriveInfo drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (drive.DriveType != DriveType.Network ||
                        !string.Equals(drive.DriveFormat,"VDiskSharedFolderFS",StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(drive.VolumeLabel,"VDSK_Windows:C",StringComparison.OrdinalIgnoreCase)) continue;
                    string users = Path.Combine(drive.RootDirectory.FullName,"Users");
                    if (!Directory.Exists(users)) continue;
                    foreach (string user in Directory.EnumerateDirectories(users))
                    {
                        string dir = Path.Combine(user,@"AppData\Local\TableClipImg", Folder);
                        if (!Directory.Exists(dir) || !SafeDirectory(dir)) continue;
                        foreach (var fi in new DirectoryInfo(dir).EnumerateFiles("*.live"))
                        {
                            string id = Path.GetFileNameWithoutExtension(fi.Name);
                            if (!Id(id) || !SafeFile(fi.FullName) ||
                                Math.Abs((DateTime.UtcNow-fi.LastWriteTimeUtc).TotalSeconds) > 30) continue;
                            if (match != null) return null;
                            match = Path.Combine(dir,id);
                        }
                    }
                }
                catch (IOException) { return null; }
                catch (UnauthorizedAccessException) { return null; }
            }
            return match;
        }

        static string Endpoint(bool cloud)
        {
            if (!enabled) return null;
            if (cloud) return FindHost();
            string dir = hostRoot;
            return dir != null && SafeDirectory(dir) && SafeFile(Path.Combine(dir,Session+".live")) ?
                Path.Combine(dir,Session) : null;
        }

        static string Selection(IList<RemoteVirtualFileDescriptor> names)
        {
            long bytes;
            string reason;
            if (!F.ValidateDescriptorsForMaterialization(names,out reason,out bytes)) return null;
            using (var buffer = new MemoryStream())
            using (var writer = new BinaryWriter(buffer,Encoding.UTF8,true))
            using (var sha = SHA256.Create())
            {
                writer.Write(names.Count);
                foreach (var d in names)
                {
                    if (!d.HasFileSize || d.RawFileName != F.SanitizeFileName(d.RawFileName) ||
                        F.EmptyDocument(d.RawFileName,d.ExpectedSize)) return null;
                    writer.Write(d.RawFileName.Normalize(NormalizationForm.FormC).ToUpperInvariant());
                    writer.Write(d.ExpectedSize);
                }
                writer.Flush();
                return BitConverter.ToString(sha.ComputeHash(buffer.ToArray())).Replace("-","");
            }
        }

        static string Prefix(string endpoint, bool toGuest, string key)
        {
            return endpoint + (toGuest ? ".up." : ".down.") + key + ".";
        }

        static void Signal(string path)
        {
            using (var f = new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                f.WriteByte(1);
        }

        static void Remove(string path)
        {
            try { if (SafeFile(path)) File.Delete(path); } catch { }
        }

        static readonly string[] Suffixes = { ".req",".start",".data0",".done0",".retry",".data1",".done1" };
        static void Clean(string stem)
        {
            foreach (var suffix in Suffixes) Remove(stem+suffix);
        }

        // Publishing the request is the only way to initiate a transfer. No source
        // path is ever accepted from a peer. New requests get independent workspaces.
        static string Pending(string prefix)
        {
            string dir = Path.GetDirectoryName(prefix);
            string name = Path.GetFileName(prefix);
            string selected = null;
            DateTime newest = DateTime.MinValue;
            foreach (var fi in new DirectoryInfo(dir).EnumerateFiles(name+"*.req"))
            {
                if (!fi.Name.StartsWith(name,StringComparison.Ordinal) || fi.Name.Length!=name.Length+36 ||
                    !Id(fi.Name.Substring(name.Length,32)) || fi.Length!=1 ||
                    (fi.Attributes & FileAttributes.ReparsePoint)!=0 || fi.LastWriteTimeUtc < newest ||
                    Math.Abs((DateTime.UtcNow-fi.LastWriteTimeUtc).TotalSeconds)>30) continue;
                newest = fi.LastWriteTimeUtc;
                selected = fi.FullName.Substring(0,fi.FullName.Length-4);
            }
            return selected;
        }

        internal static async Task<bool> OfferAsync(IList<string> paths, Func<bool> stale, bool prepared = false)
        {
            if (!enabled || (!guest && hostRoot==null)) return false;
            int epoch = Volatile.Read(ref generation);
            bool cloud = guest;
            Func<bool> stop = () => epoch!=Volatile.Read(ref generation) || stale();
            return await Task.Run(delegate {
                var queued=Stopwatch.StartNew();
                while (!sendSlot.Wait(40)) if (stop() || queued.ElapsedMilliseconds>RequestWait) return false;
                try
                {
                    if (stop()) return false;
                    string endpoint=Endpoint(cloud);
                    // The host viewer can advertise a chat copy only on regaining
                    // focus. Keep the already published private batch available.
                    return endpoint!=null && Send(endpoint,cloud,paths,stop,prepared && !cloud ? 60000 : RequestWait);
                }
                catch (Exception ex) { AppLogger.Log("FILE-LINK sender unavailable: "+ex.GetType().Name); return false; }
                finally { sendSlot.Release(); }
            }).ConfigureAwait(false);
        }

        internal static bool Send(string endpoint, bool cloud, IList<string> paths, Func<bool> stale, int waitMs)
        {
            if (paths==null || paths.Count==0 || paths.Count>F.MaxFilesPerBatch) return false;
            var list = new List<RemoteVirtualFileDescriptor>();
            foreach (string path in paths)
            {
                if (stale() || !F.IsLocalWeChatPath(path)) return false;
                var info=new FileInfo(path);
                if (!info.Exists || (info.Attributes & (FileAttributes.ReparsePoint|FileAttributes.Offline))!=0) return false;
                list.Add(new RemoteVirtualFileDescriptor {RawFileName=info.Name,HasFileSize=true,ExpectedSize=info.Length});
            }
            string key = Selection(list);
            if (key==null) return false;
            string prefix=Prefix(endpoint,!cloud,key);
            var timer=Stopwatch.StartNew();
            string stem;
            while (true)
            {
                if (stale()) return false;
                stem=Pending(prefix);
                if (stem!=null) break;
                if (timer.ElapsedMilliseconds>=waitMs) return false;
                Thread.Sleep(timer.ElapsedMilliseconds>RequestWait ? 180 : cloud?65:30);
            }
            if (stale()) return false;
            Signal(stem+".start");
            string ticket=stem.Substring(stem.Length-32);
            bool complete=false;
            try
            {
                var buffer=new byte[F.StreamChunkBytes];
                var digests=new List<string>();
                for (int pass=0;pass<2;pass++)
                {
                    string data=stem+".data"+pass;
                    using (var dest=new FileStream(data,FileMode.CreateNew,FileAccess.Write,FileShare.None,F.StreamChunkBytes))
                    {
                        for (int i=0;i<paths.Count;i++)
                        {
                            if (stale() || !SafeFile(stem+".req")) return false;
                            string digest;
                            using (var src=new FileStream(paths[i],FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,F.StreamChunkBytes))
                            {
                                digest=CopyExact(src,dest,list[i].ExpectedSize,buffer,stale,null);
                                if (src.ReadByte()!=-1) return false;
                            }
                            if (pass==0) digests.Add(digest);
                            else if (digests[i]!=digest) return false;
                        }
                    }
                    for (int i=0;i<paths.Count;i++)
                        if (stale() || F.TryComputeFileSha256Hex(paths[i],list[i].ExpectedSize)!=digests[i]) return false;
                    if (stale() || !SafeFile(stem+".req")) return false;
                    using (var output=new FileStream(stem+".done"+pass,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    using (var writer=new BinaryWriter(output))
                    {
                        writer.Write(Encoding.ASCII.GetBytes(ticket+key));
                        foreach (string hash in digests) writer.Write(Encoding.ASCII.GetBytes(hash));
                    }
                    complete=true;
                    AppLogger.Log("OK [FILE-LINK SEND] id="+ticket.Substring(0,8)+" files="+paths.Count+" pass="+pass);
                    if (pass!=0) break;
                    long sent=timer.ElapsedMilliseconds;
                    while (!stale() && timer.ElapsedMilliseconds-sent<60000 && SafeFile(stem+".req"))
                    {
                        if (SafeFile(stem+".retry")) break;
                        Thread.Sleep(70);
                    }
                    if (stale() || !SafeFile(stem+".retry")) break;
                    complete=false;
                }
                return true;
            }
            finally { if (!complete) Clean(stem); }
        }

        static string CopyExact(Stream source,Stream destination,long size,byte[] buffer,Func<bool> stale,Action touch)
        {
            using (var sha=SHA256.Create())
            {
                long left=size;
                while (left>0)
                {
                    if (stale()) throw new OperationCanceledException();
                    int read=source.Read(buffer,0,(int)Math.Min(buffer.Length,left));
                    if (read==0) throw new EndOfStreamException();
                    sha.TransformBlock(buffer,0,read,null,0);
                    destination.Write(buffer,0,read);
                    left-=read;
                    if (touch!=null) touch();
                }
                sha.TransformFinalBlock(buffer,0,0);
                return BitConverter.ToString(sha.Hash).Replace("-","").ToLowerInvariant();
            }
        }

        internal static RemoteVirtualFileDispatchResult TryReceive(List<RemoteVirtualFileDescriptor> list,
            Func<bool> stale,Action touch,string root)
        {
            if (!enabled) return null;
            string owner=NativeClipboard.GetClipboardOwnerProcessName();
            if (string.IsNullOrEmpty(owner) || !(owner.StartsWith("Elink",StringComparison.OrdinalIgnoreCase) ||
                owner.StartsWith("uSmartView",StringComparison.OrdinalIgnoreCase) ||
                string.Equals(owner,"CloudDeck",StringComparison.OrdinalIgnoreCase))) return null;
            int epoch = Volatile.Read(ref generation);
            try
            {
                bool cloud=guest;
                string endpoint=Endpoint(cloud);
                if (endpoint==null) return null;
                Interlocked.Increment(ref activeReceive);
                try
                {
                    var result=Receive(endpoint,cloud,list,()=>epoch!=Volatile.Read(ref generation) || stale(),touch,root,RequestWait);
                    if (result==null && !stale()) AppLogger.Log("FILE-LINK no matching sender; original clipboard path retained");
                    return result;
                }
                finally { Interlocked.Decrement(ref activeReceive); }
            }
            catch (Exception ex) { AppLogger.Log("FILE-LINK unavailable: "+ex.GetType().Name); return null; }
        }

        internal static RemoteVirtualFileDispatchResult Receive(string endpoint,bool cloud,List<RemoteVirtualFileDescriptor> list,
            Func<bool> stale,Action touch,string root,int waitMs)
        {
            string key=Selection(list);
            if (key==null || stale()) return null;
            string ticket=Guid.NewGuid().ToString("N");
            string stem=Prefix(endpoint,cloud,key)+ticket;
            var sw=Stopwatch.StartNew();
            Signal(stem+".req");
            try
            {
                while (!SafeFile(stem+".start"))
                {
                    if (stale()) throw new OperationCanceledException();
                    if (sw.ElapsedMilliseconds>=waitMs) return null;
                    Thread.Sleep(30);
                }
                for (int pass=0;pass<2;pass++)
                {
                    string done=stem+".done"+pass;
                    while (!SafeFile(done))
                    {
                        if (stale()) throw new OperationCanceledException();
                        if (!SafeFile(stem+".start") || sw.ElapsedMilliseconds>F.DefaultBatchTotalTimeoutMs) throw new IOException();
                        touch();
                        Thread.Sleep(45);
                    }
                    var batch=new RemoteFileMaterializeResult {Descriptors=list, DirectTicket=ticket};
                    try
                    {
                        // A redirector may expose the directory entry before the writer has closed it.
                        byte[] proof=null;
                        for (int wait=0;wait<8;wait++)
                        {
                            try
                            {
                                using (var input=new FileStream(done,FileMode.Open,FileAccess.Read,FileShare.Read))
                                using (var reader=new BinaryReader(input))
                                {
                                    int expected=96+64*list.Count;
                                    if (input.Length==expected) { proof=reader.ReadBytes(expected); break; }
                                }
                            }
                            catch (IOException) {}
                            Thread.Sleep(25);
                        }
                        if (proof==null || proof.Length!=96+64*list.Count ||
                            Encoding.ASCII.GetString(proof,0,96)!=ticket+key) throw new InvalidDataException();
                        touch();
                        batch.BatchDir=F.CreateBatchDir(root);
                        var used=new HashSet<string>(StringComparer.Ordinal);
                        string data=stem+".data"+pass;
                        if (!SafeFile(data)) throw new IOException();
                        using (var input=new FileStream(data,FileMode.Open,FileAccess.Read,FileShare.Read,F.StreamChunkBytes))
                        {
                            byte[] buffer=new byte[F.StreamChunkBytes];
                            for (int i=0;i<list.Count;i++)
                            {
                                var d=list[i];
                                string path=F.AllocateUniquePathInBatch(batch.BatchDir,d.RawFileName,used);
                                string hash;
                                using (var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,F.StreamChunkBytes))
                                    hash=CopyExact(input,output,d.ExpectedSize,buffer,stale,touch);
                                if (hash!=Encoding.ASCII.GetString(proof,96+i*64,64) ||
                                    hash!=F.TryComputeFileSha256Hex(path,d.ExpectedSize) ||
                                    !F.ValidPresentation(path,stale)) throw new InvalidDataException();
                                batch.LocalFilePaths.Add(path);
                                batch.ActualFileSizes.Add(d.ExpectedSize);
                                batch.ActualFileSha256s.Add(hash);
                                batch.TotalBytes+=d.ExpectedSize;
                            }
                            if (input.ReadByte()!=-1) throw new InvalidDataException();
                        }
                        if (stale()) throw new OperationCanceledException();
                        batch.ElapsedMs=sw.ElapsedMilliseconds;
                        batch.Handled=true;
                        return new RemoteVirtualFileDispatchResult {Kind=RemoteVirtualFileKind.MaterializedFiles,FileResult=batch};
                    }
                    catch (Exception ex)
                    {
                        batch.Discard();
                        if (pass!=0 || stale() || !(ex is IOException || ex is InvalidDataException)) throw;
                        Signal(stem+".retry");
                    }
                }
                throw new IOException();
            }
            catch (OperationCanceledException) {return new RemoteVirtualFileDispatchResult {Kind=RemoteVirtualFileKind.Cancelled};}
            catch (Exception ex)
            {
                AppLogger.Log("FILE-LINK receive failed id="+ticket.Substring(0,8)+" "+ex.GetType().Name);
                return new RemoteVirtualFileDispatchResult {Kind=RemoteVirtualFileKind.Failed,Error="link-verification-failed"};
            }
            finally
            {
                // Only our request flag has to disappear before publication. Network
                // cleanup can otherwise add seven round trips to the first paste.
                Remove(stem+".req");
                if (cloud && enabled) Task.Run(delegate { Clean(stem); });
                else Clean(stem);
            }
        }
    }
}
