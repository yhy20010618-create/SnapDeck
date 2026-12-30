using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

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

    // Zero-allocation in-place AES-256-GCM over Windows CNG (bcrypt.dll).
    // Wire format matches NIST SP 800-38D: tag[0..16] || ciphertext[16..16+N],
    // 96-bit nonce [0,0,0,0, counter_le64]. Eliminates WinRT IBuffer marshaling.
    internal sealed class AesGcmCng : IDisposable
    {
        internal const int TagBytes = 16, NonceBytes = 12;
        static readonly IntPtr Provider;
        static readonly int KeyObjectBytes;

        static AesGcmCng()
        {
            IntPtr alg;
            int status = BCryptOpenAlgorithmProvider(out alg, "AES", null, 0);
            if (status != 0) throw new CryptographicException(status);
            byte[] mode = Encoding.Unicode.GetBytes("ChainingModeGCM\0");
            status = BCryptSetProperty(alg, "ChainingMode", mode, mode.Length, 0);
            if (status != 0) { BCryptCloseAlgorithmProvider(alg, 0); throw new CryptographicException(status); }
            int objLen, cbRes;
            status = BCryptGetProperty(alg, "ObjectLength", out objLen, 4, out cbRes, 0);
            if (status != 0 || objLen <= 0) { BCryptCloseAlgorithmProvider(alg, 0); throw new CryptographicException(status); }
            Provider = alg;
            KeyObjectBytes = objLen;
        }

        IntPtr keyHandle, keyObject;
        readonly byte[] nonce = new byte[NonceBytes];
        GCHandle noncePin;

        internal AesGcmCng(byte[] key)
        {
            if (key == null || key.Length != 32) throw new InvalidDataException();
            noncePin = GCHandle.Alloc(nonce, GCHandleType.Pinned);
            keyObject = Marshal.AllocHGlobal(KeyObjectBytes);
            int status = BCryptGenerateSymmetricKey(Provider, out keyHandle, keyObject, KeyObjectBytes, key, key.Length, 0);
            if (status != 0)
            {
                Dispose();
                throw new CryptographicException(status);
            }
        }

        ~AesGcmCng() { ReleaseNative(); }

        void SetNonce(long index)
        {
            nonce[0] = 0; nonce[1] = 0; nonce[2] = 0; nonce[3] = 0;
            ulong u = (ulong)index;
            nonce[4] = (byte)u;
            nonce[5] = (byte)(u >> 8);
            nonce[6] = (byte)(u >> 16);
            nonce[7] = (byte)(u >> 24);
            nonce[8] = (byte)(u >> 32);
            nonce[9] = (byte)(u >> 40);
            nonce[10] = (byte)(u >> 48);
            nonce[11] = (byte)(u >> 56);
        }

        internal void EncryptInPlace(IntPtr pinnedWire, int plainLength, long counter)
        {
            if (keyHandle == IntPtr.Zero) throw new ObjectDisposedException("AesGcmCng");
            SetNonce(counter);
            var info = new AuthCipherModeInfo
            {
                cbSize = Marshal.SizeOf(typeof(AuthCipherModeInfo)),
                dwInfoVersion = 1,
                pbNonce = noncePin.AddrOfPinnedObject(),
                cbNonce = NonceBytes,
                pbTag = pinnedWire,
                cbTag = TagBytes
            };
            IntPtr body = IntPtr.Add(pinnedWire, TagBytes);
            int written;
            int status = BCryptEncrypt(keyHandle, body, plainLength, ref info, IntPtr.Zero, 0, body, plainLength, out written, 0);
            if (status != 0 || written != plainLength) throw new CryptographicException(status != 0 ? status : -1);
        }

        internal int DecryptInPlace(IntPtr pinnedWire, int wireLength, long counter)
        {
            if (keyHandle == IntPtr.Zero) throw new ObjectDisposedException("AesGcmCng");
            if (wireLength <= TagBytes) throw new InvalidDataException();
            int plainLength = wireLength - TagBytes;
            SetNonce(counter);
            var info = new AuthCipherModeInfo
            {
                cbSize = Marshal.SizeOf(typeof(AuthCipherModeInfo)),
                dwInfoVersion = 1,
                pbNonce = noncePin.AddrOfPinnedObject(),
                cbNonce = NonceBytes,
                pbTag = pinnedWire,
                cbTag = TagBytes
            };
            IntPtr body = IntPtr.Add(pinnedWire, TagBytes);
            int written;
            int status = BCryptDecrypt(keyHandle, body, plainLength, ref info, IntPtr.Zero, 0, body, plainLength, out written, 0);
            if (status != 0 || written != plainLength) throw new CryptographicException(status != 0 ? status : -1);
            return plainLength;
        }

        void ReleaseNative()
        {
            IntPtr kh = Interlocked.Exchange(ref keyHandle, IntPtr.Zero);
            if (kh != IntPtr.Zero) BCryptDestroyKey(kh);
            IntPtr ko = Interlocked.Exchange(ref keyObject, IntPtr.Zero);
            if (ko != IntPtr.Zero) Marshal.FreeHGlobal(ko);
            if (noncePin.IsAllocated) noncePin.Free();
        }

        public void Dispose()
        {
            ReleaseNative();
            GC.SuppressFinalize(this);
        }

        [StructLayout(LayoutKind.Sequential)]
        struct AuthCipherModeInfo
        {
            internal int cbSize, dwInfoVersion;
            internal IntPtr pbNonce;
            internal int cbNonce;
            internal IntPtr pbAuthData;
            internal int cbAuthData;
            internal IntPtr pbTag;
            internal int cbTag;
            internal IntPtr pbMacContext;
            internal int cbMacContext, cbAAD;
            internal ulong cbData;
            internal int dwFlags;
        }

        const string Bcrypt = "bcrypt.dll";
        [DllImport(Bcrypt, CharSet = CharSet.Unicode)]
        static extern int BCryptOpenAlgorithmProvider(out IntPtr phAlgorithm, string pszAlgId, string pszImplementation, int dwFlags);
        [DllImport(Bcrypt)]
        static extern int BCryptCloseAlgorithmProvider(IntPtr hAlgorithm, int dwFlags);
        [DllImport(Bcrypt, CharSet = CharSet.Unicode)]
        static extern int BCryptSetProperty(IntPtr hObject, string pszProperty, byte[] pbInput, int cbInput, int dwFlags);
        [DllImport(Bcrypt, CharSet = CharSet.Unicode)]
        static extern int BCryptGetProperty(IntPtr hObject, string pszProperty, out int pbOutput, int cbOutput, out int pcbResult, int dwFlags);
        [DllImport(Bcrypt)]
        static extern int BCryptGenerateSymmetricKey(IntPtr hAlgorithm, out IntPtr phKey, IntPtr pbKeyObject, int cbKeyObject, byte[] pbSecret, int cbSecret, int dwFlags);
        [DllImport(Bcrypt)]
        static extern int BCryptDestroyKey(IntPtr hKey);
        [DllImport(Bcrypt)]
        static extern int BCryptEncrypt(IntPtr hKey, IntPtr pbInput, int cbInput, ref AuthCipherModeInfo pPaddingInfo, IntPtr pbIV, int cbIV, IntPtr pbOutput, int cbOutput, out int pcbResult, int dwFlags);
        [DllImport(Bcrypt)]
        static extern int BCryptDecrypt(IntPtr hKey, IntPtr pbInput, int cbInput, ref AuthCipherModeInfo pPaddingInfo, IntPtr pbIV, int cbIV, IntPtr pbOutput, int cbOutput, out int pcbResult, int dwFlags);
    }

    // The WSS hop authenticates the relay. Neither the invitation secret nor the
    // pair key is a bearer token. Each connection has new P-256 key material.
    internal sealed class WireChannel : IDisposable
    {
        WebSocket socket;
        HttpWebResponse response;
        static WireChannel() { WebSocket.RegisterPrefixes(); }
        readonly SemaphoreSlim writes = new SemaphoreSlim(1,1);
        AesGcmCng outbound, inbound;
        long sent, received;
        long sendDeadlineTicks, readDeadlineTicks;
        Timer watchdog;
        const int FrameLimit = 272 * 1024;
        const int WsBufferBytes = 65536;
        internal const int Chunk = 64 * 1024;
        internal const int RelayV1FastChunk = 120 * 1024;
        internal const int FastChunk = 256 * 1024;
        internal bool RelayV2 { get; private set; }

        byte[] writeBuffer;
        GCHandle writePin;
        readonly byte[] input = new byte[FrameLimit];
        GCHandle inputPin;
        int disposed;

        internal WireChannel()
        {
            inputPin = GCHandle.Alloc(input, GCHandleType.Pinned);
        }

        ~WireChannel() { ReleasePins(); }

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

        static string Hex(byte[] data) { return RemoteFilePasteBridge.BytesToLowerHex(data); }

        // .NET Framework's ws/wss request creator supplies a unique key and
        // connection group. Validate the upgrade before handing its stream to
        // the platform WebSocket implementation (RFC 6455 section 4.1).
        internal static bool ValidUpgrade(int status,WebHeaderCollection headers,string key)
        {
            if (status!=101 || string.IsNullOrEmpty(key) ||
                !string.Equals(headers["Upgrade"],"websocket",StringComparison.OrdinalIgnoreCase) ||
                !Array.Exists((headers["Connection"]??"").Split(','),v=>string.Equals(v.Trim(),"Upgrade",StringComparison.OrdinalIgnoreCase)) ||
                headers["Sec-WebSocket-Extensions"]!=null || headers["Sec-WebSocket-Protocol"]!=null) return false;
            using (var sha=SHA1.Create())
            {
                byte[] challenge=Encoding.ASCII.GetBytes(key+"258EAFA5-E914-47DA-95CA-C5AB0DC85B11");
                return headers["Sec-WebSocket-Accept"]==Convert.ToBase64String(sha.ComputeHash(challenge));
            }
        }

        internal async Task<WireIdentity> Connect(WireIdentity id, Func<string,Task<bool>> confirm, CancellationToken token,
            Action listening=null)
        {
            // A fresh .NET Framework process may still default to SSL 3 / TLS 1.0.
            // Pairing and reconnects must work before any update request runs.
            UpdateManager.EnsureTlsConfigured();
            bool pairing = confirm != null;
            string access = Hex(Key(id.Secret,pairing?"join":"companion"));
            var request=(HttpWebRequest)WebRequest.Create(id.Endpoint);
            request.AllowAutoRedirect=false;
            request.UseDefaultCredentials=false;
            if (id.Endpoint.IsLoopback) request.Proxy=null;
            try
            {
                request.ServicePoint.Expect100Continue = false;
                request.ServicePoint.UseNagleAlgorithm = false;
                request.ServicePoint.ReceiveBufferSize = FrameLimit;
            }
            catch { }
            var trust=new WireTrust(id.Endpoint.IdnHost);
            if (id.Endpoint.Scheme=="wss") request.ServerCertificateValidationCallback=trust.Verify;
            string key=request.Headers["Sec-WebSocket-Key"];
            if (string.IsNullOrEmpty(key) || request.RequestUri.Scheme!=(id.Endpoint.Scheme=="wss"?"https":"http"))
                throw new WebSocketException("Relay upgrade not available");
            request.Headers["Authorization"]="Bearer "+(id.Owner ?? access);
            request.Headers["X-SnapDeck-Wire"]="2";
            if (id.IsOwner)
            {
                using (var sha = SHA256.Create())
                    request.Headers["X-SnapDeck-Permit"]=Hex(sha.ComputeHash(Encoding.ASCII.GetBytes(access)));
                if (pairing) request.Headers["X-SnapDeck-Invite"]="1";
            }
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                timeout.CancelAfter(12000);
                try
                {
                    using (timeout.Token.Register(request.Abort))
                        response=(HttpWebResponse)await request.GetResponseAsync().ConfigureAwait(false);
                    timeout.Token.ThrowIfCancellationRequested();
                    if (!ValidUpgrade((int)response.StatusCode,response.Headers,key))
                        throw new WebSocketException("Invalid relay upgrade");
                    socket=WebSocket.CreateClientWebSocket(response.GetResponseStream(),null,WsBufferBytes,WsBufferBytes,
                        TimeSpan.FromSeconds(15),false,WebSocket.CreateClientBuffer(WsBufferBytes,WsBufferBytes));
                }
                catch (WebException ex)
                {
                    // Close the stream while retaining the HTTP status for the
                    // pairing dialog. Dispose would invalidate StatusCode.
                    if (ex.Response!=null) ex.Response.Close();
                    timeout.Token.ThrowIfCancellationRequested();
                    if (trust.Failure!=null) throw new WireCertificateException(trust.Failure,ex);
                    throw new WebSocketException("Relay connection failed",ex);
                }
            }
            if (listening!=null) listening();
            if (await ReadFrame(token).ConfigureAwait(false)!=1 || (input[0]!=1 && input[0]!=2))
                throw new InvalidDataException();
            RelayV2 = input[0] == 2;
            byte[] root;
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            using (var local = new ECDiffieHellmanCng(256))
            {
                timeout.CancelAfter(12000);
                local.KeyDerivationFunction = ECDiffieHellmanKeyDerivationFunction.Hash;
                local.HashAlgorithm = CngAlgorithm.Sha256;
                var pub = local.Key.Export(CngKeyBlobFormat.EccPublicBlob);
                await WriteFrame(pub,timeout.Token).ConfigureAwait(false);
                if (await ReadFrame(timeout.Token).ConfigureAwait(false)!=72 ||
                    BitConverter.ToUInt32(input,0)!=0x314b4345 || BitConverter.ToUInt32(input,4)!=32)
                    throw new InvalidDataException();
                var remote=new byte[72];
                Buffer.BlockCopy(input,0,remote,0,72);
                using (var peer = CngKey.Import(remote,CngKeyBlobFormat.EccPublicBlob))
                    root = Key(id.Secret,pairing?"enrol":"session",local.DeriveKeyMaterial(peer),
                        id.IsOwner?pub:remote,id.IsOwner?remote:pub);
                var toHost = new AesGcmCng(Key(root,"to-owner"));
                var toGuest = new AesGcmCng(Key(root,"to-companion"));
                outbound = id.IsOwner?toGuest:toHost;
                inbound = id.IsOwner?toHost:toGuest;
                StartWatchdog();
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

        void StartWatchdog()
        {
            watchdog = new Timer(delegate
            {
                long now = Stopwatch.GetTimestamp();
                long sd = Interlocked.Read(ref sendDeadlineTicks);
                long rd = Interlocked.Read(ref readDeadlineTicks);
                if ((sd != 0 && now > sd) || (rd != 0 && now > rd))
                {
                    var s = socket;
                    if (s != null) { try { s.Abort(); } catch { } }
                }
            }, null, 2000, 2000);
        }

        static long DeadlineAfterMs(int ms)
        {
            return Stopwatch.GetTimestamp() + (Stopwatch.Frequency * ms) / 1000L;
        }

        async Task Expect(byte value, CancellationToken token)
        {
            var result = await ReadSlice(token, 0).ConfigureAwait(false);
            if (result.Count != 1 || result.Array[result.Offset] != value) throw new InvalidDataException();
        }

        void EnsureWriteCapacity(int length)
        {
            if (writeBuffer != null && writeBuffer.Length >= length) return;
            if (writePin.IsAllocated) writePin.Free();
            int cap = length <= 4096 ? 4096 : FrameLimit;
            if (cap < length) cap = length;
            writeBuffer = new byte[cap];
            writePin = GCHandle.Alloc(writeBuffer, GCHandleType.Pinned);
        }

        internal Task Send(byte[] message, CancellationToken token)
        {
            return SendSlice(message, 0, message.Length, token);
        }

        internal async Task SendSlice(byte[] message, int offset, int plainLength, CancellationToken token)
        {
            if (plainLength <= 0 || plainLength + AesGcmCng.TagBytes > FrameLimit) throw new InvalidDataException();
            await writes.WaitAsync(token).ConfigureAwait(false);
            try
            {
                int wireLength = plainLength + AesGcmCng.TagBytes;
                EnsureWriteCapacity(wireLength);
                Buffer.BlockCopy(message, offset, writeBuffer, AesGcmCng.TagBytes, plainLength);
                outbound.EncryptInPlace(writePin.AddrOfPinnedObject(), plainLength, checked(++sent));
                Interlocked.Exchange(ref sendDeadlineTicks, DeadlineAfterMs(20000));
                try
                {
                    await socket.SendAsync(new ArraySegment<byte>(writeBuffer, 0, wireLength),
                        WebSocketMessageType.Binary, true, token).ConfigureAwait(false);
                }
                finally { Interlocked.Exchange(ref sendDeadlineTicks, 0); }
            }
            finally { writes.Release(); }
        }

        // Read has one consumer. Decrypts directly in-place inside `input` with zero
        // managed allocations and returns the exact authenticated plaintext slice.
        internal async Task<ArraySegment<byte>> ReadSlice(CancellationToken token, int stallTimeoutMs)
        {
            if (stallTimeoutMs > 0) Interlocked.Exchange(ref readDeadlineTicks, DeadlineAfterMs(stallTimeoutMs));
            int length;
            try { length = await ReadFrame(token).ConfigureAwait(false); }
            finally { if (stallTimeoutMs > 0) Interlocked.Exchange(ref readDeadlineTicks, 0); }
            if (length < 17) throw new InvalidDataException();
            int plainLength = inbound.DecryptInPlace(inputPin.AddrOfPinnedObject(), length, checked(++received));
            return new ArraySegment<byte>(input, AesGcmCng.TagBytes, plainLength);
        }

        internal async Task<byte[]> Read(CancellationToken token)
        {
            var slice = await ReadSlice(token, 0).ConfigureAwait(false);
            var copy = new byte[slice.Count];
            Buffer.BlockCopy(slice.Array, slice.Offset, copy, 0, slice.Count);
            return copy;
        }

        Task WriteFrame(byte[] wire,CancellationToken token)
        {
            return socket.SendAsync(new ArraySegment<byte>(wire),WebSocketMessageType.Binary,true,token);
        }

        async Task<int> ReadFrame(CancellationToken token)
        {
            int pos = 0;
            while (pos < input.Length)
            {
                var packet = await socket.ReceiveAsync(new ArraySegment<byte>(input,pos,input.Length-pos),token).ConfigureAwait(false);
                if (packet.MessageType != WebSocketMessageType.Binary) throw new EndOfStreamException();
                pos += packet.Count;
                if (!packet.EndOfMessage) continue;
                return pos;
            }
            throw new InvalidDataException();
        }

        internal async Task TryCloseGracefullyAsync()
        {
            var s = socket;
            if (s == null || s.State != WebSocketState.Open) return;
            try
            {
                using (var cts = new CancellationTokenSource(120))
                    await s.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", cts.Token).ConfigureAwait(false);
            }
            catch { }
        }

        void ReleasePins()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            var wd = Interlocked.Exchange(ref watchdog, null);
            if (wd != null) { try { wd.Dispose(); } catch { } }
            if (outbound != null) { outbound.Dispose(); outbound = null; }
            if (inbound != null) { inbound.Dispose(); inbound = null; }
            if (writePin.IsAllocated) writePin.Free();
            if (inputPin.IsAllocated) inputPin.Free();
        }

        public void Dispose()
        {
            try { if (socket!=null) {socket.Abort();socket.Dispose();} }
            finally
            {
                try { if (response!=null) response.Dispose(); }
                finally
                {
                    ReleasePins();
                    GC.SuppressFinalize(this);
                }
            }
        }
    }
}
