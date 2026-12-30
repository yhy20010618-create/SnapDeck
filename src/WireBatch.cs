using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace TableClipImg
{
    using F = RemoteFilePasteBridge;

    internal enum WireOp : byte { Start=10, Data, Verify, Ready, Commit, Stored, Reject, Cancel, Duplicate, Fast, DataDeflate }

    // A batch is one clipboard copy. The receiver never accepts a path, only
    // ordinary leaf names and exactly the advertised number of payload bytes.
    internal sealed class WireBatch : IDisposable
    {
        internal const string EmptySha256 = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";
        internal readonly Guid Id;
        internal readonly RemoteFileMaterializeResult Files = new RemoteFileMaterializeResult();
        internal readonly Stopwatch Clock = Stopwatch.StartNew();
        internal bool Verified, Published;
        internal long ReceivedBytes { get; private set; }
        FileStream output;
        SHA256Cng fileSha;
        byte[] inflateBuffer;
        bool digestFailed;
        int index;
        long left, totalRemaining;
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false,true);
        static readonly string[] BlockedExtensions = { ".lnk",".url",".scf",".library-ms",".search-ms",".website" };

        internal WireBatch(Guid id) { Id = id; }

        static bool IsBlockedExtension(string name)
        {
            return Array.IndexOf(BlockedExtensions, Path.GetExtension(name ?? "").ToLowerInvariant()) >= 0;
        }

        static void CheckName(string name,long length)
        {
            string stem = name.Split('.')[0].TrimEnd();
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(stem) || name != F.SanitizeFileName(name) ||
                stem != F.SanitizeFileName(stem) || F.EmptyDocument(name,length) ||
                name.IndexOfAny(new[]{'\u202e','\u202d'}) >= 0 ||
                IsBlockedExtension(name)) throw new InvalidDataException();
        }

        internal static string ExplainReject(IList<string> paths)
        {
            if (paths == null || paths.Count == 0) return "未送达，请重新复制";
            if (paths.Count > F.MaxFilesPerBatch) return "未送达：单次最多 128 个文件";
            long sum = 0;
            foreach (var raw in paths)
            {
                try
                {
                    if (string.IsNullOrEmpty(raw) || Directory.Exists(raw) || IsBlockedExtension(raw) || !F.IsLocalWeChatPath(raw))
                        return "未送达：不支持文件夹、快捷方式或非本地固定盘";
                    var fi = new FileInfo(Path.GetFullPath(raw));
                    if (!fi.Exists) return "未送达：源文件不存在或已移动";
                    if ((fi.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                        return "未送达：不支持云盘未下载占位文件或链接";
                    if (F.EmptyDocument(fi.Name, fi.Length))
                        return "未送达：文档为空，请先保存后再复制";
                    if (fi.Length > F.MaxBatchTotalBytes || sum > F.MaxBatchTotalBytes - fi.Length)
                        return "未送达：超过 100 MB 单次上限";
                    sum += fi.Length;
                }
                catch { return "未送达，请重新复制"; }
            }
            return "未送达，请重新复制";
        }

        static void Validate(RemoteFileMaterializeResult result)
        {
            string reason;
            long total;
            if (!F.ValidateDescriptorsForMaterialization(result.Descriptors,out reason,out total))
                throw new InvalidDataException();
            result.TotalBytes = total;
        }

        internal static string Ordinary(string path)
        {
            if (!F.IsLocalWeChatPath(path) || path.IndexOf('/')>=0) throw new InvalidDataException();
            foreach (string part in path.Substring(3).Split('\\'))
                if (part.Length==0 || part.EndsWith(".") || part.EndsWith(" ")) throw new InvalidDataException();
            // .NET expands DOS aliases such as USERNA~1. Validate all ancestors
            // and derive the transmitted leaf name from that same resolved path.
            string full = Path.GetFullPath(path);
            if (!F.IsLocalWeChatPath(full)) throw new InvalidDataException();
            var source = new FileInfo(full);
            if (!source.Exists || (source.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline))!=0)
                throw new InvalidDataException();
            for (var dir=source.Directory;dir!=null;dir=dir.Parent)
                if ((dir.Attributes & FileAttributes.ReparsePoint)!=0) throw new InvalidDataException();
            return full;
        }

        internal static WireBatch Describe(Guid id,IList<string> paths,Func<bool> stale)
        {
            if (paths.Count<1 || paths.Count>F.MaxFilesPerBatch) throw new InvalidDataException();
            var batch = new WireBatch(id);
            var files = batch.Files;
            foreach (var path in paths)
            {
                if (stale()) throw new OperationCanceledException();
                var file = new FileInfo(Ordinary(path));
                CheckName(file.Name,file.Length);
                files.Descriptors.Add(new RemoteVirtualFileDescriptor {RawFileName=file.Name,HasFileSize=true,ExpectedSize=file.Length});
                files.LocalFilePaths.Add(file.FullName);
                files.ActualFileSizes.Add(file.Length);
            }
            Validate(files);
            for (int i=0;i<paths.Count;i++)
            {
                if (stale()) throw new OperationCanceledException();
                string path=files.LocalFilePaths[i];
                var digest = F.TryComputeFileSha256Hex(path,files.ActualFileSizes[i]);
                if (digest==null || new FileInfo(path).Length!=files.ActualFileSizes[i]) throw new IOException();
                files.ActualFileSha256s.Add(digest);
            }
            return batch;
        }

        internal static void WriteHeader(byte[] buffer, WireOp op, Guid id)
        {
            buffer[0] = (byte)op;
            id.ToByteArray().CopyTo(buffer, 1);
        }

        internal static byte[] Packet(WireOp op,Guid id,int length=0)
        {
            var packet = new byte[17+length];
            WriteHeader(packet, op, id);
            return packet;
        }

        internal byte[] Manifest()
        {
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream,Utf8))
            {
                writer.Write(Packet(WireOp.Start,Id));
                writer.Write(Files.Descriptors.Count);
                for (int i=0;i<Files.Descriptors.Count;i++)
                {
                    var name=Utf8.GetBytes(Files.Descriptors[i].RawFileName);
                    writer.Write((ushort)name.Length);
                    writer.Write(name);
                    writer.Write(Files.ActualFileSizes[i]);
                    writer.Write(Encoding.ASCII.GetBytes(Files.ActualFileSha256s[i]));
                }
                return stream.ToArray();
            }
        }

        internal static bool IsHex64(string value)
        {
            if (value == null || value.Length != 64) return false;
            for (int i = 0; i < 64; i++)
            {
                char c = value[i];
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return false;
            }
            return true;
        }

        internal static WireBatch Begin(Guid id, ArraySegment<byte> message, string root)
        {
            var incoming = new WireBatch(id);
            var files = incoming.Files;
            using (var reader = new BinaryReader(new MemoryStream(message.Array, message.Offset + 17, message.Count - 17, false)))
            {
                int count = reader.ReadInt32();
                if (count<1 || count>F.MaxFilesPerBatch) throw new InvalidDataException();
                for (int i=0;i<count;i++)
                {
                    int n = reader.ReadUInt16();
                    if (n<1 || n>640) throw new InvalidDataException();
                    string name = Utf8.GetString(reader.ReadBytes(n));
                    long size = reader.ReadInt64();
                    string digest = Encoding.ASCII.GetString(reader.ReadBytes(64));
                    if (!IsHex64(digest))
                        throw new InvalidDataException();
                    CheckName(name,size);
                    files.Descriptors.Add(new RemoteVirtualFileDescriptor {RawFileName=name,ExpectedSize=size,HasFileSize=true});
                    files.ActualFileSizes.Add(size);
                    files.ActualFileSha256s.Add(digest);
                }
                if (reader.BaseStream.Position!=reader.BaseStream.Length) throw new InvalidDataException();
            }
            Validate(files);
            incoming.totalRemaining = files.TotalBytes;
            incoming.fileSha = new SHA256Cng();
            files.BatchDir = F.CreateBatchDir(root);
            try
            {
                var used = new HashSet<string>(StringComparer.Ordinal);
                foreach (var d in files.Descriptors)
                    files.LocalFilePaths.Add(F.AllocateUniquePathInBatch(files.BatchDir,d.RawFileName,used));
                incoming.OpenNext();
                return incoming;
            }
            catch { incoming.Dispose(); throw; }
        }

        internal static WireBatch Begin(Guid id, byte[] message, string root)
        {
            return Begin(id, new ArraySegment<byte>(message, 0, message.Length), root);
        }

        void OpenNext()
        {
            while (index < Files.LocalFilePaths.Count)
            {
                long size = Files.ActualFileSizes[index];
                int bufSize = size <= 0 ? 4096 : (int)Math.Max(4096L, Math.Min(size, 65536L));
                output = new FileStream(Files.LocalFilePaths[index],FileMode.CreateNew,FileAccess.Write,FileShare.None,bufSize);
                left = size;
                if (left!=0)
                {
                    fileSha.Initialize();
                    return;
                }
                if (Files.ActualFileSha256s[index] != EmptySha256) digestFailed = true;
                output.Dispose();
                output=null;
                index++;
            }
        }

        internal void Append(byte[] packet)
        {
            int length = packet.Length - 17;
            if (Verified || output==null || length<=0 || length>left || length>WireChannel.Chunk)
                throw new InvalidDataException();
            WritePayloadSpan(packet, 17, length);
        }

        internal void AppendFrame(ArraySegment<byte> frame, bool compressed, int maxChunk, bool coalesced)
        {
            int length = frame.Count - 17;
            if (Verified || output == null || length <= 0 || length > maxChunk)
                throw new InvalidDataException();
            if (!compressed)
            {
                if (!coalesced && length > left) throw new InvalidDataException();
                WritePayloadSpan(frame.Array, frame.Offset + 17, length);
                return;
            }
            if (!coalesced) throw new InvalidDataException();
            int cap = (int)Math.Min(totalRemaining, WireChannel.FastChunk);
            if (cap <= 0) throw new InvalidDataException();
            if (inflateBuffer == null) inflateBuffer = new byte[WireChannel.FastChunk];
            int totalInflated = 0;
            using (var ms = new MemoryStream(frame.Array, frame.Offset + 17, length, false))
            using (var ds = new DeflateStream(ms, CompressionMode.Decompress, true))
            {
                while (totalInflated < cap)
                {
                    int n = ds.Read(inflateBuffer, totalInflated, cap - totalInflated);
                    if (n <= 0) break;
                    totalInflated += n;
                }
                if (totalInflated <= 0 || ds.ReadByte() != -1) throw new InvalidDataException();
            }
            WritePayloadSpan(inflateBuffer, 0, totalInflated);
        }

        void WritePayloadSpan(byte[] data, int offset, int count)
        {
            if (count <= 0 || count > totalRemaining) throw new InvalidDataException();
            int pos = offset, rem = count;
            while (rem > 0)
            {
                if (output == null) throw new InvalidDataException();
                int take = (int)Math.Min(left, rem);
                fileSha.TransformBlock(data, pos, take, null, 0);
                output.Write(data, pos, take);
                pos += take;
                rem -= take;
                left -= take;
                totalRemaining -= take;
                ReceivedBytes += take;
                if (left == 0)
                {
                    fileSha.TransformFinalBlock(data, 0, 0);
                    if (F.BytesToLowerHex(fileSha.Hash) != Files.ActualFileSha256s[index])
                        digestFailed = true;
                    output.Dispose();
                    output = null;
                    index++;
                    OpenNext();
                }
            }
        }

        internal bool Verify(Func<bool> stale)
        {
            if (Verified || digestFailed || totalRemaining!=0 || index!=Files.Descriptors.Count || output!=null)
                return false;
            for (int i=0;i<Files.LocalFilePaths.Count;i++)
            {
                string path=Files.LocalFilePaths[i];
                if (stale() || new FileInfo(path).Length!=Files.ActualFileSizes[i] ||
                    !F.ValidPresentation(path,stale)) return false;
            }
            Files.Handled = Verified = !stale();
            return Verified;
        }

        public void Dispose()
        {
            try
            {
                if (output!=null) { output.Dispose(); output = null; }
                if (fileSha!=null) { fileSha.Dispose(); fileSha = null; }
            }
            finally { if (!Published && Files.BatchDir!=null) Files.Discard(); }
        }
    }
}
