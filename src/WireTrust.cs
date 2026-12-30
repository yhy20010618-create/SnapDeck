using System;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace TableClipImg
{
    internal sealed class WireCertificateException : IOException
    {
        internal WireCertificateException(string status,Exception cause):base(status,cause) {}
    }

    // This policy is attached to one relay request. Never install certificates,
    // change the process TLS callback, or accept a key supplied by an invitation.
    internal sealed class WireTrust
    {
        readonly string host;
        internal string Failure;
        internal WireTrust(string target) { host=target; }

        internal static bool MissingRootOnly(SslPolicyErrors errors,X509ChainStatusFlags flags)
        {
            const X509ChainStatusFlags allowed=X509ChainStatusFlags.PartialChain | X509ChainStatusFlags.UntrustedRoot;
            return errors==SslPolicyErrors.RemoteCertificateChainErrors && flags!=0 && (flags & ~allowed)==0;
        }

        internal bool Verify(object sender,X509Certificate certificate,X509Chain chain,SslPolicyErrors errors)
        {
            Failure=null;
            if (errors==SslPolicyErrors.None && certificate!=null) return true;
            try
            {
                var flags=X509ChainStatusFlags.NoError;
                if (chain!=null) foreach (var status in chain.ChainStatus) flags|=status.Status;
                Failure=errors+" "+flags;
                if (chain==null || certificate==null || !MissingRootOnly(errors,flags)) return false;
                using (var leaf=new X509Certificate2(certificate))
                {
                    if (!VerifyPublicChain(host,leaf,chain)) return false;
                }
                Failure=null;
                AppLogger.Log("WIRE certificate verified via ISRG X2");
                return true;
            }
            catch { Failure="CertificateCheckFailed"; return false; }
        }

        internal static string Explain(string error)
        {
            if (error.Contains("NameMismatch")) return "证书与中继域名不符。请核对中继地址和当前网络。";
            if (error.Contains("Revoked") || error.Contains("ExplicitDistrust")) return "证书已被吊销或明确禁用，已停止连接。";
            if (error.Contains("NotTimeValid")) return "证书不在有效期内，请核对电脑日期和中继证书。";
            if (error.Contains("Revocation")) return "无法核实证书吊销状态，请检查网络。";
            if (error.Contains("UntrustedRoot") || error.Contains("PartialChain")) return "无法验证中继的证书链，请检查网络代理和中继证书。";
            return "无法验证中继的证书，连接已停止。";
        }

        // https://letsencrypt.org/certs/isrg-root-x2.der (public self-signed
        // ISRG Root X2). Use the CA's published trust sunset, not its NotAfter.
        internal static X509Certificate2 PublicRoot()
        {
            using (var data=typeof(WireTrust).Assembly.GetManifestResourceStream("ISRGRootX2.der"))
            using (var sha=SHA256.Create())
            {
                if (data==null || data.Length>4096) throw new InvalidDataException();
                byte[] raw=new BinaryReader(data).ReadBytes((int)data.Length);
                if (BitConverter.ToString(sha.ComputeHash(raw)).Replace("-","")!=
                    "69729B8E15A86EFC177A57AFB7171DFC64ADD28C2FCA8CF1507E34453CCB1470")
                    throw new InvalidDataException();
                return new X509Certificate2(raw);
            }
        }

        static bool Blocked(X509Certificate2 root)
        {
            foreach (var location in new[]{StoreLocation.CurrentUser,StoreLocation.LocalMachine})
            {
                using (var store=new X509Store(StoreName.Disallowed,location))
                {
                    store.Open(OpenFlags.ReadOnly|OpenFlags.OpenExistingOnly);
                    if (store.Certificates.Contains(root)) return true;
                }
            }
            return false;
        }

        // Windows builds and validates a fresh TLS server chain with exactly
        // one public anchor in memory. The peer supplies intermediates only.
        // No certificate policy errors are ignored.
        internal static bool VerifyPublicChain(string name,X509Certificate2 leaf,X509Chain presented)
        {
            if (string.IsNullOrEmpty(name) || presented.ChainElements.Count<2 ||
                DateTime.UtcNow>=new DateTime(2035,9,4,0,0,0,DateTimeKind.Utc)) return false;
            using (var root=PublicRoot())
                return !Blocked(root) && VerifyServer(name,leaf,presented,root);
        }

        static bool VerifyServer(string name,X509Certificate2 leaf,X509Chain presented,X509Certificate2 root)
        {
            IntPtr anchors=IntPtr.Zero, intermediates=IntPtr.Zero, engine=IntPtr.Zero, verified=IntPtr.Zero;
            IntPtr oid=IntPtr.Zero, usage=IntPtr.Zero, dns=IntPtr.Zero, ssl=IntPtr.Zero;
            try
            {
                anchors=CertOpenStore((IntPtr)2,0,IntPtr.Zero,0,IntPtr.Zero);
                intermediates=CertOpenStore((IntPtr)2,0,IntPtr.Zero,0,IntPtr.Zero);
                if (anchors==IntPtr.Zero || intermediates==IntPtr.Zero ||
                    !CertAddCertificateContextToStore(anchors,root.Handle,4,IntPtr.Zero)) return false;
                for (int i=1;i<presented.ChainElements.Count;i++)
                    if (!CertAddCertificateContextToStore(intermediates,presented.ChainElements[i].Certificate.Handle,4,IntPtr.Zero)) return false;
                var config=new EngineConfig { Size=Marshal.SizeOf(typeof(EngineConfig)), ExclusiveRoot=anchors };
                if (!CertCreateCertificateChainEngine(ref config,out engine)) return false;
                oid=Marshal.StringToHGlobalAnsi("1.3.6.1.5.5.7.3.1"); // id-kp-serverAuth
                usage=Marshal.AllocHGlobal(IntPtr.Size);
                Marshal.WriteIntPtr(usage,oid);
                var parameters=new ChainParameters { Size=Marshal.SizeOf(typeof(ChainParameters)),
                    Requested=new Usage { Oids=new OidList { Count=1, Identifiers=usage } }, Timeout=3500 };
                // Use the supplied chain; retain the process revocation policy.
                uint options=0x00002000u | 0x00000100u; // DISABLE_AIA | DISABLE_AUTH_ROOT_AUTO_UPDATE
                if (ServicePointManager.CheckCertificateRevocationList) options|=0x40000000u;
                if (!CertGetCertificateChain(engine,leaf.Handle,IntPtr.Zero,intermediates,ref parameters,
                    options,IntPtr.Zero,out verified) || verified==IntPtr.Zero ||
                    Marshal.ReadInt32(verified,4)!=0) return false; // CERT_TRUST_STATUS.dwErrorStatus
                dns=Marshal.StringToHGlobalUni(name);
                var server=new SslPolicy { Size=Marshal.SizeOf(typeof(SslPolicy)), AuthType=2, Name=dns };
                ssl=Marshal.AllocHGlobal(server.Size);
                Marshal.StructureToPtr(server,ssl,false);
                var policy=new ChainPolicy { Size=Marshal.SizeOf(typeof(ChainPolicy)), Extra=ssl };
                var result=new PolicyResult { Size=Marshal.SizeOf(typeof(PolicyResult)) };
                return CertVerifyCertificateChainPolicy((IntPtr)4,verified,ref policy,ref result) && result.Error==0;
            }
            finally
            {
                if (verified!=IntPtr.Zero) CertFreeCertificateChain(verified);
                if (engine!=IntPtr.Zero) CertFreeCertificateChainEngine(engine);
                if (intermediates!=IntPtr.Zero) CertCloseStore(intermediates,0);
                if (anchors!=IntPtr.Zero) CertCloseStore(anchors,0);
                Marshal.FreeHGlobal(ssl);
                Marshal.FreeHGlobal(dns);
                Marshal.FreeHGlobal(usage);
                Marshal.FreeHGlobal(oid);
                GC.KeepAlive(leaf);
                GC.KeepAlive(presented);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct EngineConfig
        {
            internal int Size;
            internal IntPtr RestrictedRoot,RestrictedTrust,RestrictedOther;
            internal int Count;
            internal IntPtr Additional;
            internal int Flags,Timeout,MaxCached,Cycle;
            internal IntPtr ExclusiveRoot,ExclusivePeople;
            internal int ExclusiveFlags;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct OidList { internal int Count; internal IntPtr Identifiers; }
        [StructLayout(LayoutKind.Sequential)]
        struct Usage { internal int Type; internal OidList Oids; }
        [StructLayout(LayoutKind.Sequential)]
        struct ChainParameters
        {
            internal int Size;
            internal Usage Requested,Issuance;
            internal int Timeout,Freshness,FreshnessTime;
            internal IntPtr Resync,Strong;
            internal int StrongFlags;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct SslPolicy { internal int Size,AuthType,Checks; internal IntPtr Name; }
        [StructLayout(LayoutKind.Sequential)]
        struct ChainPolicy { internal int Size,Flags; internal IntPtr Extra; }
        [StructLayout(LayoutKind.Sequential)]
        struct PolicyResult { internal int Size,Error,Chain,Element; internal IntPtr Extra; }
        const string Crypt="crypt32.dll";
        [DllImport(Crypt)] static extern IntPtr CertOpenStore(IntPtr provider,int encoding,IntPtr crypt,int flags,IntPtr param);
        [DllImport(Crypt)] static extern bool CertCloseStore(IntPtr store,int flags);
        [DllImport(Crypt)] static extern bool CertAddCertificateContextToStore(IntPtr store,IntPtr context,int disposition,IntPtr result);
        [DllImport(Crypt)] static extern bool CertCreateCertificateChainEngine(ref EngineConfig config,out IntPtr engine);
        [DllImport(Crypt)] static extern void CertFreeCertificateChainEngine(IntPtr engine);
        [DllImport(Crypt)] static extern bool CertGetCertificateChain(IntPtr engine,IntPtr cert,IntPtr time,IntPtr store,
            ref ChainParameters parameters,uint flags,IntPtr reserved,out IntPtr chain);
        [DllImport(Crypt)] static extern void CertFreeCertificateChain(IntPtr chain);
        [DllImport(Crypt)] static extern bool CertVerifyCertificateChainPolicy(IntPtr oid,IntPtr chain,ref ChainPolicy policy,ref PolicyResult result);
    }
}
