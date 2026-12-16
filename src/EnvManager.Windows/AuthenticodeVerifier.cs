using System;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace EnvManager.Windows;

/// <summary>
/// Authenticode 签名验证(24.4):WinVerifyTrust 默认链验证 + 提取签名者主体名。
/// 任何异常/拿不到一律返回 (false, null),不抛。
/// </summary>
public static class AuthenticodeVerifier
{
    private const uint WtdUiNone = 2;
    private const uint WtdRevokeWholechain = 1;
    private const uint WtdChoiceFile = 1;
    private const uint WtdStateactionIgnore = 0;
    private const uint WtdSaferFlag = 0x00000100;
    private const uint WtdDisableMd2Md4 = 0x00001000;
    private const int CertNameSimpleDisplayType = 4;
    private const string CodeSigningEkuOid = "1.3.6.1.5.5.7.3.3";

    /// <summary>验证文件签名并返回签名者主体名(如 "Microsoft Corporation")。</summary>
    public static (bool Valid, string? Subject) Verify(string filePath)
    {
        try
        {
            var action = new Guid("00AAC56B-CD44-11d0-8CC2-006FB9F08CDA");
            var fileInfo = new WintrustFileInfo
            {
                cbStruct = Marshal.SizeOf<WintrustFileInfo>(),
                pcwszFilePath = filePath,
                hFile = IntPtr.Zero,
                pgKnownSubject = IntPtr.Zero,
            };
            var pFileInfo = Marshal.AllocHGlobal(Marshal.SizeOf<WintrustFileInfo>());
            try
            {
                Marshal.StructureToPtr(fileInfo, pFileInfo, fDeleteOld: false);
                var data = new WintrustData
                {
                    cbStruct = Marshal.SizeOf<WintrustData>(),
                    pPolicyCallbackData = IntPtr.Zero,
                    pSIPClientData = IntPtr.Zero,
                    dwUIChoice = WtdUiNone,
                    fdwRevocationChecks = WtdRevokeWholechain,
                    dwUnionChoice = WtdChoiceFile,
                    pFile = pFileInfo,
                    dwStateAction = WtdStateactionIgnore,
                    hWVTStateData = IntPtr.Zero,
                    pwszURLReference = IntPtr.Zero,
                    dwProvFlags = WtdSaferFlag | WtdDisableMd2Md4,
                    dwUIContext = 0,
                    pSignatureSettings = IntPtr.Zero,
                };
                var hr = WinVerifyTrust(IntPtr.Zero, ref action, ref data);
                if (hr != 0)
                {
                    return (false, null);
                }

                return (true, GetSubjectName(filePath));
            }
            finally
            {
                Marshal.DestroyStructure<WintrustFileInfo>(pFileInfo);
                Marshal.FreeHGlobal(pFileInfo);
            }
        }
        catch (Exception)
        {
            return (false, null);
        }
    }

    /// <summary>从嵌入的 PKCS#7 签名中提取签名者主体;优先代码签名 EKU 的叶子证书。</summary>
    private static string? GetSubjectName(string filePath)
    {
        var pPath = Marshal.StringToHGlobalUni(filePath);
        var store = IntPtr.Zero;
        try
        {
            // CERT_QUERY_OBJECT_FILE=1; CONTENT_FLAG_PKCS7_SIGNED_EMBED=1<<5; FORMAT_FLAG_BINARY=1<<1
            if (!CryptQueryObject(
                    1, pPath, 1 << 5, 1 << 1, 0,
                    out _, out _, out _, ref store, IntPtr.Zero, IntPtr.Zero)
                || store == IntPtr.Zero)
            {
                return null;
            }

            string? fallback = null;
            var ctx = IntPtr.Zero;
            while ((ctx = CertEnumCertificatesInStore(store, ctx)) != IntPtr.Zero)
            {
                try
                {
                    using var cert = new X509Certificate2(ctx);
                    var name = GetNameString(ctx);
                    if (name is null)
                    {
                        continue;
                    }

                    fallback ??= name;
                    foreach (var ext in cert.Extensions)
                    {
                        if (ext is X509EnhancedKeyUsageExtension eku
                            && HasCodeSigningOid(eku.EnhancedKeyUsages))
                        {
                            return name;
                        }
                    }
                }
                catch (Exception)
                {
                    // 单张证书异常,继续枚举
                }
            }

            return fallback;
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            Marshal.FreeHGlobal(pPath);
            if (store != IntPtr.Zero)
            {
                CertCloseStore(store, 0);
            }
        }
    }

    private static bool HasCodeSigningOid(OidCollection oids)
    {
        foreach (Oid oid in oids)
        {
            if (string.Equals(oid.Value, CodeSigningEkuOid, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string? GetNameString(IntPtr certContext)
    {
        var buf = new char[512];
        var len = CertGetNameStringW(certContext, CertNameSimpleDisplayType, 0, IntPtr.Zero, buf, buf.Length);
        return len > 1 ? new string(buf, 0, len - 1) : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WintrustFileInfo
    {
        public int cbStruct;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WintrustData
    {
        public int cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false, CallingConvention = CallingConvention.StdCall)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid pgActionID, ref WintrustData pWVTData);

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CryptQueryObject(
        int dwObjectType,
        IntPtr pvObject,
        int dwExpectedContentTypeFlags,
        int dwExpectedFormatTypeFlags,
        int dwFlags,
        out int pdwMsgAndCertEncodingType,
        out int pdwContentType,
        out int pdwFormatType,
        ref IntPtr phCertStore,
        IntPtr phMsg,
        IntPtr ppvContext);

    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern IntPtr CertEnumCertificatesInStore(IntPtr hCertStore, IntPtr pPrevCertContext);

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int CertGetNameStringW(
        IntPtr pCertContext, int dwType, int dwFlags, IntPtr pvTypePara, char[]? lpszNameString, int cchNameString);

    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern bool CertCloseStore(IntPtr hCertStore, int dwFlags);
}
