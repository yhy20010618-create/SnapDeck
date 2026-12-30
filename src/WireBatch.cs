using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace TableClipImg
{
    using F = RemoteFilePasteBridge;

    internal enum WireOp : byte { Start=10, Data, Verify, Ready, Commit, Stored, Reject, Cancel, Duplicate }

    // A batch is one clipboard copy. The receiver never accepts a path, only
    // ordinary leaf names and exactly the advertised number of payload bytes.
    internal sealed class WireBatch : IDisposable
    {
        internal readonly Guid Id;
        internal readonly RemoteFileMaterializeResult Files = new RemoteFileMaterializeResult();
        internal readonly Stopwatch Clock = Stopwatch.StartNew();
        internal bool Verified, Published;
        FileStream output;
        int index;
        long left;
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false,true);

        internal WireBatch(Guid id) { Id = id; }

        static void CheckName(string name,long length)
        {
            string stem = name.Split('.')[0].TrimEnd();
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(stem) || name != F.SanitizeFileName(name) ||
                stem != F.SanitizeFileName(stem) || F.EmptyDocument(name,length) ||
                name.IndexOfAny(new[]{'\u202e','\u202d'}) >= 0 ||
                Array.IndexOf(new[]{".lnk",".url",".scf",".library-ms",".search-ms",".website"},
                    Path.GetExtension(name).ToLowerInvariant()) >= 0) throw new InvalidDataException();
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

        internal static byte[] Packet(WireOp op,Guid id,int length=0)
        {
            var packet = new byte[17+length];
            packet[0] = (byte)op;
            id.ToByteArray().CopyTo(packet,1);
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

        internal static WireBatch Begin(Guid id,byte[] message,string root)
        {
            var incoming = new WireBatch(id);
            var files = incoming.Files;
            using (var reader = new BinaryReader(new MemoryStream(message,17,message.Length-17,false)))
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
                    if (digest.Length!=64 || !System.Text.RegularExpressions.Regex.IsMatch(digest,@"\A[a-f0-9]{64}\z"))
                        throw new InvalidDataException();
                    CheckName(name,size);
                    files.Descriptors.Add(new RemoteVirtualFileDescriptor {RawFileName=name,ExpectedSize=size,HasFileSize=true});
                    files.ActualFileSizes.Add(size);
                    files.ActualFileSha256s.Add(digest);
                }
                if (reader.BaseStream.Position!=reader.BaseStream.Length) throw new InvalidDataException();
            }
            Validate(files);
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

        void OpenNext()
        {
            while (index < Files.LocalFilePaths.Count)
            {
                output = new FileStream(Files.LocalFilePaths[index],FileMode.CreateNew,FileAccess.Write,FileShare.None,WireChannel.Chunk);
                left = Files.ActualFileSizes[index];
                if (left!=0) return;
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
            output.Write(packet,17,length);
            left-=length;
            if (left==0)
            {
                output.Dispose();
                output=null;
                index++;
                OpenNext();
            }
        }

        internal bool Verify(Func<bool> stale)
        {
            if (Verified || index!=Files.Descriptors.Count || output!=null) return false;
            for (int i=0;i<Files.LocalFilePaths.Count;i++)
            {
                string path=Files.LocalFilePaths[i];
                if (stale() || new FileInfo(path).Length!=Files.ActualFileSizes[i] ||
                    F.TryComputeFileSha256Hex(path,Files.ActualFileSizes[i])!=Files.ActualFileSha256s[i] ||
                    !F.ValidPresentation(path,stale)) return false;
            }
            Files.Handled = Verified = !stale();
            return Verified;
        }

        public void Dispose()
        {
            try { if (output!=null) output.Dispose(); }
            finally { if (!Published && Files.BatchDir!=null) Files.Discard(); }
        }
    }
}
