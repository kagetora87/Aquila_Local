using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AquilaLocal;

/// <summary>What the phone link keeps on this laptop (Data\phone\link.json): the pairing key the phone proves itself
/// with, the password of the link's own certificate, and the key that signs picture links.</summary>
public sealed class PhoneSecrets
{
	public string Token { get; set; } = "";

	public string CertPassword { get; set; } = "";

	public string FileKey { get; set; } = "";

	public DateTimeOffset PairedAt { get; set; }
}

/// <summary>One address the phone can try: home Wi-Fi or Tailscale.</summary>
public sealed record PhoneAddress(string Host, string Kind);

/// <summary>
/// The phone link: a small private web server inside Aquila that only your paired phone can use. It's encrypted with
/// Aquila's own certificate (the phone checks its fingerprint, which it learned from the pairing QR code), and every
/// request has to carry the pairing key. At home the phone reaches it over Wi-Fi; away, through Tailscale.
/// </summary>
public sealed class PhoneLink : IAsyncDisposable
{
	private static readonly JsonSerializerOptions Json = new JsonSerializerOptions { WriteIndented = true };

	private WebApplication? app;

	private X509Certificate2? certificate;

	public PhoneLink(string folder)
	{
		Folder = folder;
	}

	public string Folder { get; }

	public string SecretsPath => Path.Combine(Folder, "link.json");

	public string CertificatePath => Path.Combine(Folder, "link.pfx");

	public PhoneSecrets Secrets { get; private set; } = new PhoneSecrets();

	public bool Running => app != null;

	public int Port { get; private set; }

	/// <summary>When the phone last asked for something, and from where.</summary>
	public DateTimeOffset? LastSeen { get; private set; }

	public string LastFrom { get; private set; } = "";

	/// <summary>SHA-256 of the certificate, as the phone pins it (lower-case hex).</summary>
	public string Fingerprint { get; private set; } = "";

	/// <summary>Loads (or makes, the first time) the pairing key and the certificate.</summary>
	public void Prepare()
	{
		Directory.CreateDirectory(Folder);
		PhoneSecrets? saved = null;
		if (File.Exists(SecretsPath))
		{
			try
			{
				saved = JsonSerializer.Deserialize<PhoneSecrets>(File.ReadAllText(SecretsPath));
			}
			catch (JsonException)
			{
			}
		}
		bool changed = false;
		if (saved == null || saved.Token.Length < 32 || saved.FileKey.Length < 32 || saved.CertPassword.Length < 16)
		{
			saved = new PhoneSecrets { Token = NewKey(), FileKey = NewKey(), CertPassword = NewKey(), PairedAt = DateTimeOffset.Now };
			changed = true;
		}
		Secrets = saved;
		X509Certificate2? cert = null;
		if (!changed && File.Exists(CertificatePath))
		{
			try
			{
				cert = new X509Certificate2(File.ReadAllBytes(CertificatePath), Secrets.CertPassword, X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable);
				if (cert.NotAfter < DateTime.Now.AddDays(30) || !cert.HasPrivateKey)
				{
					cert = null;
				}
			}
			catch (CryptographicException)
			{
				cert = null;
			}
		}
		if (cert == null)
		{
			byte[] pfx = MakeCertificate(Secrets.CertPassword);
			File.WriteAllBytes(CertificatePath, pfx);
			cert = new X509Certificate2(pfx, Secrets.CertPassword, X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable);
		}
		if (changed)
		{
			Save();
		}
		certificate = cert;
		Fingerprint = Convert.ToHexString(SHA256.HashData(cert.RawData)).ToLowerInvariant();
	}

	/// <summary>A new pairing key: the phone that had the old one can't get in until it scans the new code.</summary>
	public void NewPairing()
	{
		Secrets.Token = NewKey();
		Secrets.FileKey = NewKey();
		Secrets.PairedAt = DateTimeOffset.Now;
		LastSeen = null;
		LastFrom = "";
		Save();
	}

	private void Save()
	{
		Directory.CreateDirectory(Folder);
		string temp = SecretsPath + ".tmp";
		File.WriteAllText(temp, JsonSerializer.Serialize(Secrets, Json));
		File.Move(temp, SecretsPath, overwrite: true);
	}

	private static string NewKey() => Base64Url(RandomNumberGenerator.GetBytes(32));

	public static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

	public static byte[] FromBase64Url(string text)
	{
		string s = text.Replace('-', '+').Replace('_', '/');
		s += (s.Length % 4) switch { 2 => "==", 3 => "=", _ => "" };
		return Convert.FromBase64String(s);
	}

	private static byte[] MakeCertificate(string password)
	{
		using RSA rsa = RSA.Create(2048);
		CertificateRequest request = new CertificateRequest("CN=Aquila phone link", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
		request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
		request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
		request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
		SubjectAlternativeNameBuilder names = new SubjectAlternativeNameBuilder();
		names.AddDnsName("aquila.local");
		names.AddDnsName(Environment.MachineName);
		request.CertificateExtensions.Add(names.Build());
		using X509Certificate2 made = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddYears(20));
		return made.Export(X509ContentType.Pfx, password);
	}

	/// <summary>Whether a request carries the pairing key (compared in constant time).</summary>
	public bool Check(string? token)
	{
		if (string.IsNullOrEmpty(token) || Secrets.Token.Length == 0)
		{
			return false;
		}
		byte[] a = Encoding.UTF8.GetBytes(token);
		byte[] b = Encoding.UTF8.GetBytes(Secrets.Token);
		return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
	}

	/// <summary>A link to a file on this laptop that only Aquila could have made (so the phone can't ask for any other file).</summary>
	public string FileUrl(string path, int width = 0)
	{
		string p = Base64Url(Encoding.UTF8.GetBytes(path));
		return "/f/" + Sign(path) + "/" + p + (width > 0 ? "?w=" + width : "");
	}

	public string Sign(string path)
	{
		using HMACSHA256 h = new HMACSHA256(Encoding.UTF8.GetBytes(Secrets.FileKey));
		return Convert.ToHexString(h.ComputeHash(Encoding.UTF8.GetBytes(path)))[..32].ToLowerInvariant();
	}

	/// <summary>The path a signed file link stands for, or null when it wasn't made here.</summary>
	public string? Verify(string signature, string encoded)
	{
		try
		{
			string path = Encoding.UTF8.GetString(FromBase64Url(encoded));
			byte[] a = Encoding.ASCII.GetBytes(Sign(path));
			byte[] b = Encoding.ASCII.GetBytes(signature ?? "");
			return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b) ? path : null;
		}
		catch (FormatException)
		{
			return null;
		}
	}

	public void MarkSeen(IPAddress? from)
	{
		LastSeen = DateTimeOffset.Now;
		LastFrom = from == null ? "" : (from.IsIPv4MappedToIPv6 ? from.MapToIPv4() : from).ToString();
	}

	/// <summary>The addresses this laptop has right now: home network first, then Tailscale (100.64.0.0/10).</summary>
	public static List<PhoneAddress> Addresses()
	{
		List<PhoneAddress> home = new List<PhoneAddress>();
		List<PhoneAddress> tailscale = new List<PhoneAddress>();
		try
		{
			foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
			{
				if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
				{
					continue;
				}
				foreach (UnicastIPAddressInformation a in nic.GetIPProperties().UnicastAddresses)
				{
					if (a.Address.AddressFamily != AddressFamily.InterNetwork)
					{
						continue;
					}
					byte[] b = a.Address.GetAddressBytes();
					if (b[0] == 169 && b[1] == 254)
					{
						continue;
					}
					if (b[0] == 100 && b[1] >= 64 && b[1] <= 127)
					{
						tailscale.Add(new PhoneAddress(a.Address.ToString(), "Tailscale"));
					}
					else if (b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168))
					{
						// Virtual adapters (WSL, Hyper-V) are no use to a phone; skip what they're named for.
						string name = (nic.Name + " " + nic.Description).ToLowerInvariant();
						if (name.Contains("vethernet") || name.Contains("hyper-v") || name.Contains("wsl") || name.Contains("virtualbox") || name.Contains("vmware"))
						{
							continue;
						}
						home.Add(new PhoneAddress(a.Address.ToString(), "Home network"));
					}
				}
			}
		}
		catch (NetworkInformationException)
		{
		}
		return home.Concat(tailscale).ToList();
	}

	/// <summary>What the phone scans: where to find this laptop, its certificate's fingerprint and the pairing key.</summary>
	public string PairingCode()
	{
		var data = new
		{
			v = 1,
			n = Environment.MachineName,
			p = Port,
			h = Addresses().Select((PhoneAddress a) => a.Host).ToList(),
			f = Fingerprint,
			t = Secrets.Token
		};
		return "aquila:" + Base64Url(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(data)));
	}

	public async Task StartAsync(int port, Action<WebApplication> map)
	{
		await StopAsync();
		if (certificate == null)
		{
			Prepare();
		}
		WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions
		{
			ContentRootPath = Folder,
			Args = Array.Empty<string>()
		});
		builder.Logging.ClearProviders();
		builder.WebHost.ConfigureKestrel(delegate(KestrelServerOptions k)
		{
			k.AddServerHeader = false;
			k.Limits.MaxRequestBodySize = 40L * 1024 * 1024;
			k.ListenAnyIP(port, delegate(Microsoft.AspNetCore.Server.Kestrel.Core.ListenOptions l)
			{
				l.Protocols = HttpProtocols.Http1AndHttp2;
				l.UseHttps(certificate!);
			});
		});
		WebApplication built = builder.Build();
		map(built);
		await built.StartAsync();
		app = built;
		Port = port;
	}

	public async Task StopAsync()
	{
		WebApplication? running = app;
		app = null;
		if (running != null)
		{
			try
			{
				await running.StopAsync(TimeSpan.FromSeconds(3));
			}
			catch (Exception ex) when (ex is OperationCanceledException || ex is ObjectDisposedException)
			{
			}
			await running.DisposeAsync();
		}
	}

	public async ValueTask DisposeAsync()
	{
		await StopAsync();
	}
}
