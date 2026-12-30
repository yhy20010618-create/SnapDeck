using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Collections.Generic;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace TableClipImg
{
    // In-process endpoints use the actual Windows crypto provider and an isolated
    // drop folder. No system clipboard, keystrokes, installed secrets or UI.
    public static class WireTransferTests
    {
        static int passed;
        static void Check(bool ok,string name)
        {
            if (!ok) throw new InvalidDataException(name);
            Console.WriteLine("PASS wire "+name);
            passed++;
        }

        static async Task Until(Func<bool> ready,int ms=12000)
        {
            var sw=Stopwatch.StartNew();
            while (!ready())
            {
                if (sw.ElapsedMilliseconds>ms) throw new TimeoutException("condition failed");
                await Task.Delay(40);
            }
        }

        static async Task<bool> Denied(WireIdentity id)
        {
            using (var deadline=new CancellationTokenSource(5000))
            using (var wrong=new WireChannel())
            {
                try { await wrong.Connect(id,null,deadline.Token); return false; }
                catch (System.Net.WebSockets.WebSocketException) { return true; }
            }
        }

        // Temporary keys and in-memory stores only. Exercise the Windows TLS
        // policy even on CI where no production relay is available.
        static void WindowsChain()
        {
            using (var signer=new RSACng(2048))
            using (var server=new RSACng(2048))
            {
                var now=DateTimeOffset.UtcNow;
                var caRequest=new CertificateRequest("CN=Temporary Relay Test CA",signer,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
                caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true,false,0,true));
                caRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign,true));
                var issuer=X509SignatureGenerator.CreateForRSA(signer,RSASignaturePadding.Pkcs1);
                using (var ca=caRequest.CreateSelfSigned(now.AddDays(-3),now.AddDays(2)))
                {
                    var native=typeof(WireTrust).GetMethod("VerifyServer",BindingFlags.Static|BindingFlags.NonPublic);
                    foreach (string mode in new[]{"valid","expired","client"})
                    {
                        var req=new CertificateRequest("CN=relay.invalid",server,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
                        var names=new SubjectAlternativeNameBuilder();
                        names.AddDnsName("relay.invalid");
                        req.CertificateExtensions.Add(names.Build());
                        var oid=new Oid(mode=="client"?"1.3.6.1.5.5.7.3.2":"1.3.6.1.5.5.7.3.1");
                        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { oid },false));
                        using (var cert=req.Create(ca.SubjectName,issuer,now.AddDays(-2),
                            now.AddDays(mode=="expired"?-1:1),Guid.NewGuid().ToByteArray()))
                        using (var chain=new X509Chain())
                        {
                            chain.ChainPolicy.ExtraStore.Add(ca);
                            chain.ChainPolicy.RevocationMode=X509RevocationMode.NoCheck;
                            Check(!chain.Build(cert) && chain.ChainElements.Count==2,"test CA is untrusted "+mode);
                            var trust=new WireTrust("relay.invalid");
                            Check(!trust.Verify(null,cert,chain,SslPolicyErrors.RemoteCertificateChainErrors),
                                "application rejects non-public CA "+mode);
                            bool valid=(bool)native.Invoke(null,new object[]{"relay.invalid",cert,chain,ca});
                            Check(valid==(mode=="valid"),"Windows SSL chain policy "+mode);
                            if (valid) Check(!(bool)native.Invoke(null,new object[]{"other.invalid",cert,chain,ca}),
                                "Windows SSL policy checks hostname independently");
                        }
                    }
                }
            }
        }

        static void TrustBoundaries()
        {
            WindowsChain();
            const SslPolicyErrors missing=SslPolicyErrors.RemoteCertificateChainErrors;
            const X509ChainStatusFlags gap=X509ChainStatusFlags.PartialChain;
            const X509ChainStatusFlags root=X509ChainStatusFlags.UntrustedRoot;
            Check(WireTrust.MissingRootOnly(missing,gap) && WireTrust.MissingRootOnly(missing,root),
                "missing public root triggers independent chain verification");
            Check(!WireTrust.MissingRootOnly(missing,0) && !WireTrust.MissingRootOnly(SslPolicyErrors.None,gap),
                "inconsistent TLS diagnostics rejected");
            foreach (var err in new[]{SslPolicyErrors.RemoteCertificateNameMismatch,SslPolicyErrors.RemoteCertificateNotAvailable})
                Check(!WireTrust.MissingRootOnly(missing|err,gap),err+" never eligible");
            foreach (X509ChainStatusFlags status in Enum.GetValues(typeof(X509ChainStatusFlags)))
            {
                if (status==0 || status==gap || status==root) continue;
                if (WireTrust.MissingRootOnly(missing,root|status)) throw new InvalidDataException("unsafe chain status "+status);
            }
            Check(true,"any additional chain error prevents alternate trust");
            var policy=new WireTrust("relay.invalid");
            using (var ca=WireTrust.PublicRoot())
            using (var chain=new X509Chain())
            {
                Check(ca.Subject.Contains("ISRG Root X2") && ca.Subject==ca.Issuer,"bundled public CA integrity");
                Check(!policy.Verify(null,null,chain,SslPolicyErrors.RemoteCertificateNotAvailable),"missing certificate rejected");
                Check(!policy.Verify(null,ca,chain,missing),"empty chain rejected");
                Check(!policy.Verify(null,ca,chain,SslPolicyErrors.RemoteCertificateNameMismatch),"name mismatch rejected");
                Check(!WireTrust.VerifyPublicChain("relay.invalid",ca,chain),"CA alone cannot identify a relay");
            }
            // RFC 6455 section 1.3 handshake example.
            const string key="dGhlIHNhbXBsZSBub25jZQ==";
            var headers=new WebHeaderCollection { {"Upgrade","websocket"},{"Connection","keep-alive, Upgrade"},
                {"Sec-WebSocket-Accept","s3pPLMBiTxaQ9kYGzzhZRbK+xOo="} };
            Check(WireChannel.ValidUpgrade(101,headers,key),"platform upgrade challenge");
            Check(!WireChannel.ValidUpgrade(200,headers,key) && !WireChannel.ValidUpgrade(302,headers,key),"redirect and ordinary responses refused");
            Check(!WireChannel.ValidUpgrade(101,headers,key+"a"),"unrelated handshake rejected");
            foreach (string header in new[]{"Connection","Upgrade","Sec-WebSocket-Accept","Sec-WebSocket-Extensions","Sec-WebSocket-Protocol"})
            {
                string old=headers[header];
                headers[header]="not-negotiated";
                Check(!WireChannel.ValidUpgrade(101,headers,key),"unexpected "+header+" refused");
                if (old==null) headers.Remove(header);else headers[header]=old;
            }
        }

        static async Task Test(string path)
        {
            TrustBoundaries();
            var processPolicy=ServicePointManager.ServerCertificateValidationCallback;
            var id=WireIdentity.Invite();
            var join=WireIdentity.Join(id.Code);
            Check(!id.Code.Contains(id.Owner) && !join.IsOwner,"invitation excludes owner credential");
            WireIdentity host,guest;
            string one=null,two=null;
            using (var deadline=new CancellationTokenSource(15000))
            using (var first=new WireChannel())
            using (var second=new WireChannel())
            {
                var wait=first.Connect(id,pin=>{one=pin;return Task.FromResult(true);},deadline.Token);
                await Task.Delay(550);
                if (wait.IsFaulted) await wait;
                Check(await Denied(new WireIdentity(id.Endpoint.AbsoluteUri,null,new byte[32])),"unapproved client blocked during pairing");
                var connect=second.Connect(join,pin=>{two=pin;return Task.FromResult(true);},deadline.Token);
                await Task.WhenAll(wait,connect);
                host=wait.Result;
                guest=connect.Result;
                Check(one==two && one.Length==6,"same confirmation number");
                Check(ServicePointManager.ServerCertificateValidationCallback==processPolicy,"no process-wide certificate changes");
                Check(host.Secret.SequenceEqual(guest.Secret) && !host.Secret.SequenceEqual(id.Secret),"rotated device key");
                host.Save();
                var stored=WireIdentity.Restore();
                Check(stored.IsOwner && stored.Secret.SequenceEqual(host.Secret),"owner protected storage");
                File.Delete(Path.Combine(path,WireIdentity.PairName));
                guest.Save();
                Check(!WireIdentity.Restore().IsOwner,"companion never inherits owner credential");
                File.Delete(Path.Combine(path,WireIdentity.PairName));
            }
            await Task.Delay(700);
            var drop=Path.Combine(path,"wire-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(drop);
            try { Negative(drop);await SendFiles(path,drop,host,guest,join); }
            finally { if (Directory.Exists(drop)) RemoteFilePasteBridge.SafeDeleteDirectory(drop); }
        }

        static void CryptoAndCompressionBoundaries(string drop)
        {
            byte[] key = new byte[32];
            new Random(91).NextBytes(key);
            byte[] plain = Encoding.UTF8.GetBytes("SnapDeck AES-256-GCM BCrypt <-> WinRT cross-verification payload!");
            byte[] wire = new byte[AesGcmCng.TagBytes + plain.Length];
            Buffer.BlockCopy(plain, 0, wire, AesGcmCng.TagBytes, plain.Length);
            var pin = System.Runtime.InteropServices.GCHandle.Alloc(wire, System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                using (var cng = new AesGcmCng(key))
                {
                    cng.EncryptInPlace(pin.AddrOfPinnedObject(), plain.Length, 77L);
                    var winrtAlg = Windows.Security.Cryptography.Core.SymmetricKeyAlgorithmProvider.OpenAlgorithm(
                        Windows.Security.Cryptography.Core.SymmetricAlgorithmNames.AesGcm);
                    var winrtKey = winrtAlg.CreateSymmetricKey(Windows.Security.Cryptography.CryptographicBuffer.CreateFromByteArray(key));
                    byte[] nonce = new byte[12];
                    Buffer.BlockCopy(BitConverter.GetBytes(77L), 0, nonce, 4, 8);
                    byte[] tag = wire.Take(16).ToArray();
                    byte[] body = wire.Skip(16).ToArray();
                    var decBuf = Windows.Security.Cryptography.Core.CryptographicEngine.DecryptAndAuthenticate(
                        winrtKey,
                        Windows.Security.Cryptography.CryptographicBuffer.CreateFromByteArray(body),
                        Windows.Security.Cryptography.CryptographicBuffer.CreateFromByteArray(nonce),
                        Windows.Security.Cryptography.CryptographicBuffer.CreateFromByteArray(tag),
                        null);
                    byte[] winrtPlain;
                    Windows.Security.Cryptography.CryptographicBuffer.CopyToByteArray(decBuf, out winrtPlain);
                    Check(winrtPlain.SequenceEqual(plain), "BCrypt encrypt matches WinRT AES-GCM");

                    // Encrypt via WinRT and decrypt in-place via BCrypt
                    Buffer.BlockCopy(BitConverter.GetBytes(78L), 0, nonce, 4, 8);
                    var box = Windows.Security.Cryptography.Core.CryptographicEngine.EncryptAndAuthenticate(
                        winrtKey,
                        Windows.Security.Cryptography.CryptographicBuffer.CreateFromByteArray(plain),
                        Windows.Security.Cryptography.CryptographicBuffer.CreateFromByteArray(nonce),
                        null);
                    byte[] boxTag, boxBody;
                    Windows.Security.Cryptography.CryptographicBuffer.CopyToByteArray(box.AuthenticationTag, out boxTag);
                    Windows.Security.Cryptography.CryptographicBuffer.CopyToByteArray(box.EncryptedData, out boxBody);
                    Buffer.BlockCopy(boxTag, 0, wire, 0, 16);
                    Buffer.BlockCopy(boxBody, 0, wire, 16, boxBody.Length);
                    int n = cng.DecryptInPlace(pin.AddrOfPinnedObject(), wire.Length, 78L);
                    Check(n == plain.Length && wire.Skip(16).Take(n).SequenceEqual(plain), "WinRT encrypt matches BCrypt AES-GCM");

                    // Tampered tag or wrong counter must fail authentication
                    Buffer.BlockCopy(boxTag, 0, wire, 0, 16);
                    Buffer.BlockCopy(boxBody, 0, wire, 16, boxBody.Length);
                    bool wrongCounterRejected = false;
                    try { cng.DecryptInPlace(pin.AddrOfPinnedObject(), wire.Length, 79L); }
                    catch (CryptographicException) { wrongCounterRejected = true; }
                    Check(wrongCounterRejected, "AES-GCM wrong counter rejected");

                    Buffer.BlockCopy(boxTag, 0, wire, 0, 16);
                    Buffer.BlockCopy(boxBody, 0, wire, 16, boxBody.Length);
                    wire[0] ^= 0x80;
                    bool badTagRejected = false;
                    try { cng.DecryptInPlace(pin.AddrOfPinnedObject(), wire.Length, 78L); }
                    catch (CryptographicException) { badTagRejected = true; }
                    Check(badTagRejected, "AES-GCM tampered tag rejected");
                }
            }
            finally { pin.Free(); }

            // 0-byte file with wrong SHA-256 in manifest must fail Verify
            string emptyPath = Path.Combine(drop, "zero.txt");
            File.WriteAllBytes(emptyPath, new byte[0]);
            var zeroId = Guid.NewGuid();
            var zeroSrc = WireBatch.Describe(zeroId, new[] { emptyPath }, () => false);
            zeroSrc.Files.ActualFileSha256s[0] = new string('0', 64);
            using (var badZero = WireBatch.Begin(zeroId, zeroSrc.Manifest(), drop))
                Check(!badZero.Verify(() => false), "zero-byte bogus manifest checksum rejected");

            // Oversized Deflate frame (zip-bomb exceeding declared file size) must be rejected
            string smallTarget = Path.Combine(drop, "small.txt");
            File.WriteAllBytes(smallTarget, Encoding.ASCII.GetBytes("hello"));
            var bombId = Guid.NewGuid();
            var bombDesc = WireBatch.Describe(bombId, new[] { smallTarget }, () => false);
            byte[] bombFrame;
            using (var ms = new MemoryStream())
            {
                ms.Write(WireBatch.Packet(WireOp.DataDeflate, bombId), 0, 17);
                using (var ds = new System.IO.Compression.DeflateStream(ms, System.IO.Compression.CompressionLevel.Fastest, true))
                {
                    byte[] overshoot = new byte[1024];
                    ds.Write(overshoot, 0, overshoot.Length);
                }
                bombFrame = ms.ToArray();
            }
            using (var recv = WireBatch.Begin(bombId, bombDesc.Manifest(), drop))
            {
                bool bombRejected = false;
                try { recv.AppendFrame(new ArraySegment<byte>(bombFrame, 0, bombFrame.Length), true, WireChannel.FastChunk, true); }
                catch (InvalidDataException) { bombRejected = true; }
                Check(bombRejected, "oversized deflate payload rejected");
                bool unnegotiatedRejected = false;
                try { recv.AppendFrame(new ArraySegment<byte>(bombFrame, 0, bombFrame.Length), true, WireChannel.Chunk, false); }
                catch (InvalidDataException) { unnegotiatedRejected = true; }
                Check(unnegotiatedRejected, "unnegotiated deflate frame rejected");
            }
            File.Delete(emptyPath);
            File.Delete(smallTarget);

            // Actionable rejection diagnostics
            Check(WireBatch.ExplainReject(Enumerable.Repeat("C:\\x.txt", 129).ToList()).Contains("128"), "explain >128 files");
            string emptyDoc = Path.Combine(drop, "blank.pptx");
            File.WriteAllBytes(emptyDoc, new byte[0]);
            Check(WireBatch.ExplainReject(new[] { emptyDoc }).Contains("文档为空"), "explain empty office doc");
            File.Delete(emptyDoc);
            string lnk = Path.Combine(drop, "bad.lnk");
            File.WriteAllBytes(lnk, new byte[] { 1 });
            Check(WireBatch.ExplainReject(new[] { lnk }).Contains("快捷方式"), "explain shortcut rejection");
            File.Delete(lnk);
            Check(WireBatch.ExplainReject(new[] { Path.Combine(drop, "missing.txt") }).Contains("不存在"), "explain missing file");
            Check(Directory.GetDirectories(drop).Length == 0, "clean crypto and deflate test directories");
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
        static extern int GetShortPathName(string path,System.Text.StringBuilder output,int capacity);
        static void Negative(string drop)
        {
            CryptoAndCompressionBoundaries(drop);
            string encoded=Convert.ToBase64String(new byte[32]);
            foreach (string invalid in new[] {"","SD1|","SD1|wss://example.invalid/x|a",new string('a',601),
                "SD1|ws://example.invalid/x|"+encoded,"SD1|https://example.invalid|"+encoded,
                "SD1|wss://user@example.invalid|"+encoded,"SD1|wss://example.invalid/x?y|"+encoded,
                "SD1|wss://example.invalid/x#y|"+encoded,"SD1|wss://example.invalid/x|"+Convert.ToBase64String(new byte[31])})
            {
                try { WireIdentity.Join(invalid); }
                catch (InvalidDataException) { continue; }
                catch (FormatException) { continue; }
                throw new InvalidDataException("unsafe invitation");
            }
            Check(true,"invalid, malformed, non-TLS or credentialed invitations rejected");
            var path=Path.Combine(drop,"test.bin");
            File.WriteAllBytes(path,new byte[128]);
            var id=Guid.NewGuid();
            var src=WireBatch.Describe(id,new[]{path},()=>false);
            var alias=new System.Text.StringBuilder(4096);
            int n=GetShortPathName(path,alias,alias.Capacity);
            Check(n>0 && n<alias.Capacity && string.Equals(WireBatch.Ordinary(alias.ToString()),Path.GetFullPath(path),
                StringComparison.OrdinalIgnoreCase),"Windows short source accepted");
            bool traversal=false;
            try { WireBatch.Ordinary(Path.Combine(drop,@"..\test.bin")); }
            catch (InvalidDataException) { traversal=true; }
            Check(traversal,"source traversal rejected");
            var manifest=src.Manifest();
            foreach (int count in new[]{0,-1,RemoteFilePasteBridge.MaxFilesPerBatch+1})
            {
                var badCount=(byte[])manifest.Clone();
                BitConverter.GetBytes(count).CopyTo(badCount,17);
                Rejected(id,badCount,drop,"invalid count "+count);
            }
            Rejected(id,manifest.Take(manifest.Length-1).ToArray(),drop,"short checksum");
            Rejected(id,manifest.Concat(new byte[]{1}).ToArray(),drop,"trailing byte");
            src.Files.ActualFileSizes[0]=-1;
            Rejected(id,src.Manifest(),drop,"negative length");
            src.Files.ActualFileSizes[0]=0;
            src.Files.Descriptors[0].RawFileName="empty.pptx";
            Rejected(id,src.Manifest(),drop,"empty document");
            src.Files.ActualFileSizes[0]=128;
            var data=WireBatch.Packet(WireOp.Data,id,128);
            using (var batch=WireBatch.Begin(id,manifest,drop))
            {
                Check(!batch.Verify(()=>false),"truncated file rejected");
                data[35]^=1;
                batch.Append(data);
                Check(!batch.Verify(()=>false),"equal length corruption rejected");
                bool excess=false;
                try { batch.Append(data); } catch (InvalidDataException) { excess=true; }
                Check(excess,"excess bytes rejected");
            }
            foreach (var name in new[]{"../a.bin","CON.bin","test.url","x:y.txt","x.lnk","x\u202eexe.txt","x.search-ms"})
            {
                src.Files.Descriptors[0].RawFileName=name;
                bool denied=false;
                try { using (var bad=WireBatch.Begin(id,src.Manifest(),drop)) {} }
                catch (InvalidDataException) { denied=true; }
                Check(denied,"invalid leaf rejected "+name);
            }
            src.Files.Descriptors[0].RawFileName="test.bin";
            src.Files.ActualFileSizes[0]=RemoteFilePasteBridge.MaxBatchTotalBytes+1;
            Rejected(id,src.Manifest(),drop,"over 100 MiB");
            var max=Enumerable.Repeat(path,RemoteFilePasteBridge.MaxFilesPerBatch).ToArray();
            var many=WireBatch.Describe(id,max,()=>false);
            many.Files.ActualFileSizes[0]=RemoteFilePasteBridge.MaxBatchTotalBytes-128L*(max.Length-1);
            using (var batch=WireBatch.Begin(id,many.Manifest(),drop))
                Check(batch.Files.LocalFilePaths.Distinct(StringComparer.OrdinalIgnoreCase).Count()==max.Length &&
                    batch.Files.TotalBytes==RemoteFilePasteBridge.MaxBatchTotalBytes,"128 duplicate names exactly 100 MiB");
            many.Files.ActualFileSizes[0]++;
            Rejected(id,many.Manifest(),drop,"aggregate over 100 MiB");
            Check(Directory.GetDirectories(drop).Length==0,"clean failed batches");
        }

        static void Rejected(Guid id,byte[] manifest,string drop,string name)
        {
            bool rejected=false;
            try { using (var bad=WireBatch.Begin(id,manifest,drop)) {} }
            catch (InvalidDataException) { rejected=true; }
            Check(rejected,name+" rejected");
        }

        static async Task SendFiles(string path,string drop,WireIdentity host,WireIdentity guest,WireIdentity invitation)
        {
            string sample=Path.Combine(path,"synthetic.pptx");
            string file=Path.Combine(drop,File.Exists(sample)?"打开中的汇报 (4).pptx":"打开中的文件 (4).bin");
            byte[] bytes=new byte[3336609];
            new Random(12).NextBytes(bytes);
            if (File.Exists(sample)) bytes=File.ReadAllBytes(sample);
            File.WriteAllBytes(file,bytes);
            RemoteFileMaterializeResult arrived=null;
            int count=0,fail=0,started=0;
            Action onBegin=null;
            Func<RemoteFileMaterializeResult,Func<bool>,Task<bool>> publish=(batch,stale)=>{
                if (stale()) return Task.FromResult(false);
                if (Interlocked.Exchange(ref fail,0)>0) return Task.FromResult(false);
                Interlocked.Exchange(ref arrived,batch);
                Interlocked.Increment(ref count);
                return Task.FromResult(true);
            };
            Func<Task> begin=()=>{
                Interlocked.Increment(ref started);
                var callback=Interlocked.Exchange(ref onBegin,null);
                if (callback!=null) callback();
                return Task.FromResult(true);
            };
            using (var cloud=new WirePeer(host,drop,begin,publish))
            using (var pc=new WirePeer(guest,drop,begin,publish))
            {
                Task a=cloud.Run();
                await Task.Delay(600);
                Check(await Denied(invitation),"old invitation not a device token");
                Task b=pc.Run();
                await Until(()=>cloud.Online && pc.Online);
                Check(true,"authenticated connection");
                var edges=new List<string>();
                var rng=new Random(387);
                foreach (int size in new[]{0,1,65535,65536,65537,131072,0})
                {
                    var data=new byte[size];
                    rng.NextBytes(data);
                    string edge=Path.Combine(drop,"edge"+edges.Count+".bin");
                    File.WriteAllBytes(edge,data);
                    edges.Add(edge);
                }
                foreach (var sender in new[]{cloud,pc})
                {
                    int previous=count;
                    sender.Copy(edges,()=>false);
                    await Until(()=>count>previous);
                    await Until(()=>sender.Status=="对方已接收");
                    Check(arrived.LocalFilePaths.Count==edges.Count && !edges.Where((p,i)=>
                        !File.ReadAllBytes(p).SequenceEqual(File.ReadAllBytes(arrived.LocalFilePaths[i]))).Any(),
                        (sender==cloud?"down":"up")+" short tails, full chunks and zero-length files");
                    arrived.Discard();
                }
                // Compressible multi-file coalesced batch + wake/network ReconnectNow recovery
                var csvA = Path.Combine(drop, "orders_a.csv");
                var csvB = Path.Combine(drop, "orders_b.log");
                string csvText = string.Concat(Enumerable.Repeat("2026-12-30,SnapDeck,FastDeflate,ShanghaiRelay,200Mbps,OK\r\n", 3200));
                File.WriteAllText(csvA, csvText, Encoding.UTF8);
                File.WriteAllText(csvB, csvText + "tail", Encoding.UTF8);
                foreach (var sender in new[] { cloud, pc })
                {
                    int prev = count;
                    sender.Copy(new[] { csvA, csvB }, () => false);
                    await Until(() => count > prev);
                    await Until(() => sender.Status == "对方已接收");
                    Check(arrived.LocalFilePaths.Count == 2 &&
                        File.ReadAllText(arrived.LocalFilePaths[0], Encoding.UTF8) == csvText &&
                        File.ReadAllText(arrived.LocalFilePaths[1], Encoding.UTF8) == csvText + "tail",
                        (sender == cloud ? "down" : "up") + " coalesced deflate batch");
                    arrived.Discard();
                }
                cloud.ReconnectNow();
                await Until(() => cloud.Online && pc.Online);
                Check(true, "instant reconnect after sleep or network switch");
                using (var editor=new FileStream(file,FileMode.Open,FileAccess.ReadWrite,FileShare.Read))
                {
                    foreach (var sender in new[]{cloud,pc})
                    {
                        int prev=count;
                        var clock=Stopwatch.StartNew();
                        sender.Copy(new[]{file},()=>false);
                        await Until(()=>Volatile.Read(ref count)>prev,40000);
                        Check(File.ReadAllBytes(arrived.LocalFilePaths.Single()).SequenceEqual(bytes),
                            (sender==cloud?"down":"up")+" 3336609 locked bytes "+clock.ElapsedMilliseconds+"ms");
                        if (File.Exists(sample)) File.Copy(arrived.LocalFilePaths.Single(),Path.Combine(path,sender==cloud?"down.pptx":"up.pptx"),true);
                        await Until(()=>sender.Status=="对方已接收");
                        arrived.Discard();
                    }
                }
                string other=Path.Combine(drop,"second.docx");
                byte[] second=new byte[87000];
                new Random(48).NextBytes(second);
                File.WriteAllBytes(other,second);
                int last=count;
                onBegin=()=>cloud.Copy(new[]{other},()=>false);
                cloud.Copy(new[]{file},()=>false);
                await Until(()=>count>last);
                Check(count==last+1 && File.ReadAllBytes(arrived.LocalFilePaths.Single()).SequenceEqual(second),"A replaced by B mid-flight");
                await Until(()=>cloud.Status=="对方已接收");
                arrived.Discard();
                int starts=started;
                fail=1; last=count;
                cloud.Copy(new[]{other},()=>false);
                await Until(()=>count>last);
                await Until(()=>cloud.Status=="对方已接收");
                Check(started==starts+2 && count==last+1,"retry and single publication");
                arrived.Discard();
                string twin=Directory.CreateDirectory(Path.Combine(drop,"same")).FullName;
                string twinFile=Path.Combine(twin,Path.GetFileName(other));
                File.WriteAllBytes(twinFile,new byte[]{2,3,9});
                last=count;
                pc.Copy(new[]{other,twinFile},()=>false);
                await Until(()=>count>last);
                Check(arrived.LocalFilePaths.Distinct().Count()==2 &&
                    File.ReadAllBytes(arrived.LocalFilePaths[1]).SequenceEqual(new byte[]{2,3,9}),"same-name multi-selection");
                await Until(()=>pc.Status=="对方已接收");
                arrived.Discard();
                last=count;
                onBegin=pc.LocalChange;
                cloud.Copy(new[]{other},()=>false);
                await Until(()=>cloud.Status.StartsWith("未送达"));
                Check(count==last,"local clipboard supersedes pending and retries");
                var edited=Path.Combine(drop,"edited.bin");
                File.WriteAllBytes(edited,bytes);
                onBegin=()=>{
                    var change=(byte[])bytes.Clone();
                    change[0]^=1;
                    File.WriteAllBytes(edited,change);
                };
                cloud.Copy(new[]{edited},()=>false);
                await Until(()=>cloud.Status.StartsWith("未送达"));
                Check(count==last,"editor changed same-length content during copy");
                // Remove the receiving endpoint during the first chunk, reconnect
                // with the paired identity and require the exact same selection.
                onBegin=pc.Dispose;
                cloud.Copy(new[]{file},()=>false);
                await Until(()=>b.IsCompleted);
                await b;
                await Until(()=>!cloud.Online);
                using (var back=new WirePeer(guest,drop,begin,publish))
                {
                    Task run=back.Run();
                    await Until(()=>count>last,30000);
                    Check(count==last+1 && File.ReadAllBytes(arrived.LocalFilePaths.Single()).SequenceEqual(bytes),"reconnect after interrupted transfer");
                    await Until(()=>cloud.Status=="对方已接收");
                    arrived.Discard();
                    cloud.Dispose();
                    await Until(()=>!back.Online);
                    Check(true,"owner revocation disconnects companion");
                    back.Dispose();
                    await Task.WhenAll(a,run);
                }
            }
        }

        public static void Run(string temp)
        {
            typeof(AppSettings).GetField("_cachedDataDir",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,temp);
            Test(temp).GetAwaiter().GetResult();
            Console.WriteLine("WIRE PASS "+passed);
        }
    }
}
