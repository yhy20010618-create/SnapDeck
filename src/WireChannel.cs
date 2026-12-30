using System;
using System.IO;
using System.Net.WebSockets;
using Windows.Security.Cryptography;
using IBuffer = Windows.Storage.Streams.IBuffer;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Security.Cryptography.Core;

namespace TableClipImg
{
    // An owner is provisioned out-of-band, never by an invitation or OTA. Only the
    // owner's connection may select the single companion accepted by the relay.
    internal sealed class WireIdentity
    {
        internal readonly Uri Endpoint;
        internal readonly string Owner;
        internal readonly byte[] Secret;
        internal bool IsOwner { get { return Owner != null; } }
        internal const string PairName = "wire-pair.bin", OwnerName = "wire-owner.bin";

        internal WireIdentity(string endpoint, string owner, byte[] secret)
        {
            Endpoint = new Uri(endpoint, UriKind.Absolute);
            if ((Endpoint.Scheme != "wss" && !(Endpoint.Scheme == "ws" && Endpoint.IsLoopback)) ||
                Endpoint.UserInfo.Length != 0 || Endpoint.Query.Length != 0 || Endpoint.Fragment.Length != 0 ||
                endpoint.Length > 512 || string.IsNullOrEmpty(Endpoint.Host) ||
                secret.Length != 32 || (owner != null && owner.Length != 64)) throw new InvalidDataException();
            Owner = owner;
            Secret = secret;
        }

        static string[] Load(string name)
        {
            string path = Path.Combine(AppSettings.DataDir,name);
            var info = new FileInfo(path);
            if (info.Length > 4096 || (info.Attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException();
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(path),null,
                DataProtectionScope.CurrentUser)).Split('|');
        }

        internal static WireIdentity Invite()
        {
            var settings = Load(OwnerName);
            byte[] secret = new byte[32];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(secret);
            return new WireIdentity(settings[0],settings[1],secret);
        }

        internal string Code { get { return "SD1|" + Endpoint.AbsoluteUri + "|" + Convert.ToBase64String(Secret); } }

        internal static WireIdentity Join(string code)
        {
            if (code.Length > 600) throw new InvalidDataException();
            string[] parts = code.Trim().Split('|');
            if (parts.Length != 3 || parts[0] != "SD1") throw new InvalidDataException();
            return new WireIdentity(parts[1],null,Convert.FromBase64String(parts[2]));
        }

        internal static WireIdentity Restore()
        {
            var pair = Load(PairName);
            if (pair.Length != 3 || (pair[2] != "H" && pair[2] != "G")) throw new InvalidDataException();
            string token = null;
            if (pair[2] == "H")
            {
                string[] owner = Load(OwnerName);
                if (new Uri(owner[0]) != new Uri(pair[0])) throw new InvalidDataException();
                token = owner[1];
            }
            return new WireIdentity(pair[0],token,Convert.FromBase64String(pair[1]));
        }

        internal void Save()
        {
            var bytes = Encoding.UTF8.GetBytes(Endpoint.AbsoluteUri+"|"+Convert.ToBase64String(Secret)+(IsOwner?"|H":"|G"));
            string path = Path.Combine(AppSettings.DataDir,PairName);
            string tmp = path+"."+Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllBytes(tmp,ProtectedData.Protect(bytes,null,DataProtectionScope.CurrentUser));
                File.Move(tmp,path);
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }
    }

    // The WSS hop authenticates the relay. Neither the invitation secret nor the
    // pair key is a bearer token. Each connection has new P-256 key material.
    internal sealed class WireChannel : IDisposable
    {
        readonly ClientWebSocket socket = new ClientWebSocket();
        readonly SemaphoreSlim writes = new SemaphoreSlim(1,1);
        CryptographicKey outbound, inbound;
        long sent, received;
        const int FrameLimit = 128*1024;
        internal const int Chunk = 64*1024;
        internal static byte[] Key(byte[] key, string label, params byte[][] parts)
        {
            using (var h = new HMACSHA256(key))
            {
                var prefix = Encoding.ASCII.GetBytes("SnapDeck/v1/"+label);
                h.TransformBlock(prefix,0,prefix.Length,null,0);
                foreach (var block in parts) h.TransformBlock(block,0,block.Length,null,0);
                h.TransformFinalBlock(new byte[0],0,0);
                return h.Hash;
            }
        }

        static string Hex(byte[] data) { return BitConverter.ToString(data).Replace("-","").ToLowerInvariant(); }

        internal async Task<WireIdentity> Connect(WireIdentity id, Func<string,Task<bool>> confirm, CancellationToken token)
        {
            bool pairing = confirm != null;
            string access = Hex(Key(id.Secret,pairing?"join":"companion"));
            socket.Options.SetRequestHeader("Authorization","Bearer "+(id.Owner ?? access));
            if (id.IsOwner)
            {
                using (var sha = SHA256.Create())
                    socket.Options.SetRequestHeader("X-SnapDeck-Permit",Hex(sha.ComputeHash(Encoding.ASCII.GetBytes(access))));
                if (pairing) socket.Options.SetRequestHeader("X-SnapDeck-Invite","1");
            }
            socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);
            socket.Options.Proxy = null;
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                timeout.CancelAfter(12000);
                await socket.ConnectAsync(id.Endpoint,timeout.Token).ConfigureAwait(false);
            }
            byte[] joined = await ReadFrame(token).ConfigureAwait(false);
            if (joined.Length != 1 || joined[0] != 1) throw new InvalidDataException();
            byte[] root;
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            using (var local = new ECDiffieHellmanCng(256))
            {
                timeout.CancelAfter(12000);
                local.KeyDerivationFunction = ECDiffieHellmanKeyDerivationFunction.Hash;
                local.HashAlgorithm = CngAlgorithm.Sha256;
                var pub = local.Key.Export(CngKeyBlobFormat.EccPublicBlob);
                await WriteFrame(pub,timeout.Token).ConfigureAwait(false);
                var remote = await ReadFrame(timeout.Token).ConfigureAwait(false);
                if (remote.Length != 72 || BitConverter.ToUInt32(remote,0) != 0x314b4345 ||
                    BitConverter.ToUInt32(remote,4) != 32) throw new InvalidDataException();
                using (var peer = CngKey.Import(remote,CngKeyBlobFormat.EccPublicBlob))
                    root = Key(id.Secret,pairing?"enrol":"session",local.DeriveKeyMaterial(peer),
                        id.IsOwner?pub:remote,id.IsOwner?remote:pub);
                var aes = SymmetricKeyAlgorithmProvider.OpenAlgorithm(SymmetricAlgorithmNames.AesGcm);
                var toHost = aes.CreateSymmetricKey(Pack(Key(root,"to-owner")));
                var toGuest = aes.CreateSymmetricKey(Pack(Key(root,"to-companion")));
                outbound = id.IsOwner?toGuest:toHost;
                inbound = id.IsOwner?toHost:toGuest;
                await Send(new byte[]{1},timeout.Token).ConfigureAwait(false);
                await Expect(1,timeout.Token).ConfigureAwait(false);
            }
            if (!pairing) return id;
            // A copied invitation alone never authorizes clipboard access. Compare
            // both screens, then the owner must explicitly approve the live peer.
            string pin = (BitConverter.ToUInt32(Key(root,"display"),0)%1000000).ToString("D6");
            if (!await confirm(pin).ConfigureAwait(false)) throw new OperationCanceledException();
            await Send(new byte[]{2},token).ConfigureAwait(false);
            await Expect(2,token).ConfigureAwait(false);
            return new WireIdentity(id.Endpoint.AbsoluteUri,id.Owner,Key(root,"remember"));
        }

        async Task Expect(byte value, CancellationToken token)
        {
            var result = await Read(token).ConfigureAwait(false);
            if (result.Length != 1 || result[0] != value) throw new InvalidDataException();
        }

        static IBuffer Pack(byte[] bytes) { return CryptographicBuffer.CreateFromByteArray(bytes); }
        static byte[] Unpack(IBuffer data)
        {
            byte[] bytes;
            CryptographicBuffer.CopyToByteArray(data,out bytes);
            return bytes;
        }

        static IBuffer Nonce(long index)
        {
            var nonce = new byte[12];
            Buffer.BlockCopy(BitConverter.GetBytes(index),0,nonce,4,8);
            return Pack(nonce);
        }

        internal async Task Send(byte[] message, CancellationToken token)
        {
            await writes.WaitAsync(token).ConfigureAwait(false);
            try
            {
                var box = CryptographicEngine.EncryptAndAuthenticate(outbound,Pack(message),
                    Nonce(checked(++sent)),null);
                var wire = new byte[box.EncryptedData.Length+16];
                Unpack(box.AuthenticationTag).CopyTo(wire,0);
                Unpack(box.EncryptedData).CopyTo(wire,16);
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    timeout.CancelAfter(20000);
                    await WriteFrame(wire,timeout.Token).ConfigureAwait(false);
                }
            }
            finally { writes.Release(); }
        }

        internal async Task<byte[]> Read(CancellationToken token)
        {
            byte[] wire = await ReadFrame(token).ConfigureAwait(false);
            if (wire.Length < 17) throw new InvalidDataException();
            var tag = new byte[16];
            var body = new byte[wire.Length-16];
            Buffer.BlockCopy(wire,0,tag,0,16);
            Buffer.BlockCopy(wire,16,body,0,body.Length);
            return Unpack(CryptographicEngine.DecryptAndAuthenticate(inbound,Pack(body),
                Nonce(checked(++received)),Pack(tag),null));
        }

        Task WriteFrame(byte[] wire,CancellationToken token)
        {
            return socket.SendAsync(new ArraySegment<byte>(wire),WebSocketMessageType.Binary,true,token);
        }

        readonly byte[] input = new byte[FrameLimit];
        async Task<byte[]> ReadFrame(CancellationToken token)
        {
            int pos = 0;
            while (pos < input.Length)
            {
                var packet = await socket.ReceiveAsync(new ArraySegment<byte>(input,pos,input.Length-pos),token).ConfigureAwait(false);
                if (packet.MessageType != WebSocketMessageType.Binary) throw new EndOfStreamException();
                pos += packet.Count;
                if (!packet.EndOfMessage) continue;
                var data = new byte[pos];
                Buffer.BlockCopy(input,0,data,0,pos);
                return data;
            }
            throw new InvalidDataException();
        }

        public void Dispose() { socket.Abort(); socket.Dispose(); }
    }
}
