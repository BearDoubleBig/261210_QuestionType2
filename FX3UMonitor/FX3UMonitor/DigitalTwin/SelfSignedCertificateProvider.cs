using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace FX3UMonitor.DigitalTwin;

/// <summary>
/// 產生與管理本機／區域網路 HTTPS 自簽憑證（支援 localhost、127.0.0.1、主機名稱與所有本機 LAN IPv4）。
/// 全純 .NET 內建 API，無需外部 openssl 或系統管理員權限。
/// </summary>
public static class SelfSignedCertificateProvider
{
    private const string DefaultPfxPassword = "fx3umonitor-dev-https";

    public static string DefaultCertificatePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FX3UMonitor",
        "fx3umonitor-https.pfx");

    /// <summary>
    /// 取得目前本機所有啟用中的區域網路 IPv4 位址（排除 Loopback 與 169.254.x.x APIPA）。
    /// </summary>
    public static IReadOnlyList<IPAddress> GetLocalLanIpv4Addresses()
    {
        var results = new List<IPAddress>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        try
        {
            foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up)
                {
                    continue;
                }

                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                IPInterfaceProperties ipProps = ni.GetIPProperties();
                foreach (UnicastIPAddressInformation unicast in ipProps.UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork)
                    {
                        continue;
                    }

                    byte[] bytes = unicast.Address.GetAddressBytes();
                    if (IPAddress.IsLoopback(unicast.Address) || (bytes[0] == 169 && bytes[1] == 254))
                    {
                        continue;
                    }

                    string text = unicast.Address.ToString();
                    if (seen.Add(text))
                    {
                        results.Add(unicast.Address);
                    }
                }
            }
        }
        catch
        {
            // 若列舉網卡失敗則回傳已收集項目
        }

        return results;
    }

    /// <summary>
    /// 載入既有自簽憑證；若不存在、即將過期或強制重新產生，則建立包含目前所有 LAN IP 的新憑證。
    /// </summary>
    public static X509Certificate2 GetOrCreateCertificate(string? pfxPath = null, bool forceRegenerate = false)
    {
        string targetPath = string.IsNullOrWhiteSpace(pfxPath) ? DefaultCertificatePath : pfxPath;

        if (!forceRegenerate && File.Exists(targetPath))
        {
            try
            {
                X509Certificate2 existing = X509CertificateLoader.LoadPkcs12FromFile(
                    targetPath,
                    DefaultPfxPassword,
                    X509KeyStorageFlags.Exportable | X509KeyStorageFlags.UserKeySet);

                if (existing.HasPrivateKey && existing.NotAfter > DateTime.UtcNow.AddDays(7))
                {
                    return existing;
                }

                existing.Dispose();
            }
            catch
            {
                // 檔案損毀或密碼不符時重新產生
            }
        }

        X509Certificate2 created = CreateSelfSignedCertificate();
        try
        {
            string? dir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            byte[] pfxBytes = created.Export(X509ContentType.Pfx, DefaultPfxPassword);
            File.WriteAllBytes(targetPath, pfxBytes);
            created.Dispose();

            return X509CertificateLoader.LoadPkcs12FromFile(
                targetPath,
                DefaultPfxPassword,
                X509KeyStorageFlags.Exportable | X509KeyStorageFlags.UserKeySet);
        }
        catch
        {
            // 若寫入磁碟受限，改用記憶體內 PFX 重載（確保 Windows Schannel 可正常存取私鑰）
            byte[] pfxBytes = created.Export(X509ContentType.Pfx, DefaultPfxPassword);
            created.Dispose();
            return X509CertificateLoader.LoadPkcs12(
                pfxBytes,
                DefaultPfxPassword,
                X509KeyStorageFlags.Exportable | X509KeyStorageFlags.UserKeySet);
        }
    }

    private static X509Certificate2 CreateSelfSignedCertificate()
    {
        using RSA rsa = RSA.Create(2048);
        var subject = new X500DistinguishedName("CN=FX3UMonitor Local HTTPS");
        var request = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

        request.CertificateExtensions.Add(
            new X509BasicConstraintsExtension(certificateAuthority: false, hasPathLengthConstraint: false, pathLengthConstraint: 0, critical: false));

        request.CertificateExtensions.Add(
            new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, critical: false));

        request.CertificateExtensions.Add(
            new X509EnhancedKeyUsageExtension(
                new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, // Server Authentication
                critical: false));

        var sanBuilder = new SubjectAlternativeNameBuilder();
        sanBuilder.AddDnsName("localhost");
        if (!string.IsNullOrWhiteSpace(Environment.MachineName))
        {
            sanBuilder.AddDnsName(Environment.MachineName);
        }

        sanBuilder.AddIpAddress(IPAddress.Loopback);
        sanBuilder.AddIpAddress(IPAddress.IPv6Loopback);

        foreach (IPAddress lanIp in GetLocalLanIpv4Addresses())
        {
            sanBuilder.AddIpAddress(lanIp);
        }

        request.CertificateExtensions.Add(sanBuilder.Build());

        DateTimeOffset now = DateTimeOffset.UtcNow;
        return request.CreateSelfSigned(now.AddMinutes(-5), now.AddDays(365));
    }
}
