using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace BenQPower
{
    /// <summary>Content of update.json, published as a GitHub release asset.</summary>
    [DataContract]
    public sealed class UpdateManifest
    {
        /// <summary>Assembly version of the new executable, e.g. "0.2.0.0".</summary>
        [DataMember(Name = "version")]
        public string Version;

        /// <summary>Download URL of the executable. May be relative to the manifest URL.</summary>
        [DataMember(Name = "url")]
        public string Url;

        /// <summary>SHA-256 of the executable, lower-case hex.</summary>
        [DataMember(Name = "sha256")]
        public string Sha256;

        /// <summary>Optional release notes (logged only).</summary>
        [DataMember(Name = "notes")]
        public string Notes;

        /// <summary>
        /// Optional display files shipped with this version (boot animation,
        /// boot logo, intro, no-signal app). Downloaded next to the exe when they
        /// differ from the local copy; ADB maintenance then puts them on the display.
        /// </summary>
        [DataMember(Name = "files", EmitDefaultValue = false)]
        public UpdateFile[] Files;
    }

    /// <summary>One display file in update.json. Downloaded from the manifest folder by its name.</summary>
    [DataContract]
    public sealed class UpdateFile
    {
        [DataMember(Name = "name")]
        public string Name;

        /// <summary>SHA-256 of the downloaded file (the .enc file when encrypted), lower-case hex.</summary>
        [DataMember(Name = "sha256")]
        public string Sha256;

        [DataMember(Name = "size")]
        public long Size;

        /// <summary>
        /// True: the release holds &lt;name&gt;.enc, AES-256-CBC with the assetKey
        /// from config.json (16-byte IV followed by the ciphertext).
        /// </summary>
        [DataMember(Name = "encrypted", EmitDefaultValue = false)]
        public bool Encrypted;

        /// <summary>SHA-256 of the decrypted file (only when encrypted).</summary>
        [DataMember(Name = "plainSha256", EmitDefaultValue = false)]
        public string PlainSha256;

        /// <summary>SHA-256 the file has once installed next to the exe.</summary>
        public string InstalledSha256
        {
            get { return Encrypted ? PlainSha256 : Sha256; }
        }

        /// <summary>Asset name in the release.</summary>
        public string DownloadName
        {
            get { return Encrypted ? Name + ".enc" : Name; }
        }
    }

    /// <summary>
    /// Self-update from a public URL (by default the "latest" GitHub release).
    ///
    /// Trust model:
    ///  - update.json is signed with an offline RSA private key (update.json.sig,
    ///    RSA-SHA256, base64). The public key is compiled in (UpdateKey.cs).
    ///  - The signed manifest pins the SHA-256 and the version of the executable.
    ///  - Only versions newer than the running one are installed (no downgrade or
    ///    replay of an old signed manifest).
    /// HTTPS alone is not trusted: whoever can publish a release on the repo
    /// could otherwise push code to every room.
    ///
    /// Install: the running exe is renamed to .old (Windows allows renaming a
    /// running executable), the verified download is moved into place and the
    /// new version is started with --after-update. It waits for this process to
    /// release the single-instance mutex.
    /// </summary>
    public static class Updater
    {
        private const int MaxManifestBytes = 64 * 1024;
        private const int MaxSignatureBytes = 16 * 1024;
        private const int MaxExeBytes = 32 * 1024 * 1024;
        private const int MaxAssetBytes = 64 * 1024 * 1024;
        private const int HttpTimeoutMs = 60000;

        /// <summary>
        /// The only files an update may place next to the exe (no paths, no
        /// config.json: room settings stay local). Same names as on the USB stick.
        /// </summary>
        public static readonly string[] AssetNames = new string[]
        {
            "bootanimation.zip", "bootlogo.jpg", "intro.zip", "nosignal.apk"
        };

        public static string CurrentExePath
        {
            get { return Assembly.GetExecutingAssembly().Location; }
        }

        public static Version RunningVersion
        {
            get { return Assembly.GetExecutingAssembly().GetName().Version; }
        }

        /// <summary>Returns null if self-update can run, otherwise the reason why not.</summary>
        public static string WhyNotConfigured(Config cfg)
        {
            if (string.IsNullOrEmpty(UpdateKey.PublicKeyXml))
                return "no update public key compiled in (src/UpdateKey.cs)";
            if (string.IsNullOrEmpty(cfg.UpdateManifestUrl))
                return "updateManifestUrl is empty";
            Uri u;
            if (!Uri.TryCreate(cfg.UpdateManifestUrl, UriKind.Absolute, out u) || u.Scheme != Uri.UriSchemeHttps)
                return "updateManifestUrl must be an absolute https:// URL";
            return null;
        }

        /// <summary>
        /// Downloads and verifies the manifest. Returns it if it offers a version
        /// newer than <paramref name="than"/>, otherwise null. Throws on errors,
        /// including an invalid signature.
        /// </summary>
        public static UpdateManifest CheckForUpdate(Config cfg, Version than, out Uri manifestUri)
        {
            EnableTls12();
            manifestUri = new Uri(cfg.UpdateManifestUrl);
            Logger.Info("Update check: " + manifestUri);

            byte[] manifestBytes = Download(manifestUri, MaxManifestBytes);
            byte[] sigBytes = Download(new Uri(manifestUri.AbsoluteUri + ".sig"), MaxSignatureBytes);

            byte[] signature;
            try
            {
                signature = Convert.FromBase64String(Encoding.ASCII.GetString(sigBytes).Trim());
            }
            catch (FormatException)
            {
                throw new InvalidDataException("update.json.sig is not valid base64.");
            }
            if (!VerifySignature(manifestBytes, signature))
                throw new InvalidDataException("update.json signature is INVALID. Update rejected.");

            UpdateManifest m = ParseManifest(manifestBytes);
            Version offered = new Version(m.Version);
            Logger.Info("Signed manifest OK: version " + offered + ", running " + than
                + (string.IsNullOrEmpty(m.Notes) ? "" : ", notes: " + m.Notes));
            return offered > than ? m : null;
        }

        /// <summary>
        /// Downloads the executable next to the current one as .new, checks the
        /// SHA-256 and the assembly version from the signed manifest, and
        /// returns its path. Deletes the file again on any mismatch.
        /// </summary>
        public static string DownloadAndVerify(UpdateManifest m, Uri manifestUri)
        {
            Uri exeUri = new Uri(manifestUri, m.Url);
            if (exeUri.Scheme != Uri.UriSchemeHttps)
                throw new InvalidDataException("Executable URL must be https: " + exeUri);

            Logger.Info("Downloading " + exeUri);
            byte[] exe = Download(exeUri, MaxExeBytes);

            string hash = Sha256Hex(exe);
            if (!string.Equals(hash, m.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("SHA-256 mismatch: expected " + m.Sha256 + ", got " + hash + ". Update rejected.");

            string newPath = CurrentExePath + ".new";
            File.WriteAllBytes(newPath, exe);
            try
            {
                Version fileVersion = AssemblyName.GetAssemblyName(newPath).Version;
                if (fileVersion != new Version(m.Version))
                    throw new InvalidDataException("Downloaded assembly is version " + fileVersion + ", manifest says " + m.Version + ".");
            }
            catch
            {
                TryDelete(newPath);
                throw;
            }
            Logger.Info("Download verified (" + exe.Length + " bytes, sha256 " + hash + ").");
            return newPath;
        }

        /// <summary>
        /// Downloads the display files from the signed manifest that differ from
        /// the local copy next to the exe, checks each SHA-256 and writes them as
        /// &lt;name&gt;.new. Returns the target paths to pass to <see cref="ApplyFiles"/>.
        /// Nothing is replaced yet; on any error the .new files are removed.
        /// </summary>
        public static string[] StageFiles(UpdateManifest m, Uri manifestUri, byte[] assetKey)
        {
            if (m.Files == null || m.Files.Length == 0) return new string[0];
            string dir = Path.GetDirectoryName(CurrentExePath);
            System.Collections.Generic.List<string> staged = new System.Collections.Generic.List<string>();
            try
            {
                foreach (UpdateFile f in m.Files)
                {
                    string target = Path.Combine(dir, f.Name);
                    if (File.Exists(target) && string.Equals(Sha256Hex(File.ReadAllBytes(target)), f.InstalledSha256, StringComparison.OrdinalIgnoreCase))
                    {
                        Logger.Info("Display file " + f.Name + " is up to date.");
                        continue;
                    }
                    if (f.Encrypted && assetKey == null)
                    {
                        // The exe update still goes ahead; the file follows once the key is in config.json.
                        Logger.Warn("Display file " + f.Name + " is encrypted and config.json has no assetKey; skipped.");
                        continue;
                    }
                    Uri uri = new Uri(manifestUri, f.DownloadName);
                    if (uri.Scheme != Uri.UriSchemeHttps)
                        throw new InvalidDataException("File URL must be https: " + uri);
                    Logger.Info("Downloading " + uri);
                    byte[] data = Download(uri, MaxAssetBytes);
                    string hash = Sha256Hex(data);
                    if (!string.Equals(hash, f.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("SHA-256 mismatch for " + f.DownloadName + ": expected " + f.Sha256 + ", got " + hash + ". Update rejected.");
                    if (f.Encrypted)
                    {
                        try
                        {
                            data = Decrypt(data, assetKey);
                        }
                        catch (CryptographicException)
                        {
                            data = null;
                        }
                        // A wrong key almost always fails the padding check; the hash catches the rest.
                        if (data == null || !string.Equals(Sha256Hex(data), f.PlainSha256, StringComparison.OrdinalIgnoreCase))
                        {
                            Logger.Warn("Display file " + f.Name + " could not be decrypted: assetKey in config.json does not match the release; skipped.");
                            continue;
                        }
                    }
                    File.WriteAllBytes(target + ".new", data);
                    staged.Add(target);
                    Logger.Info("Display file " + f.Name + " verified (" + data.Length + " bytes).");
                }
            }
            catch
            {
                DiscardFiles(staged.ToArray());
                throw;
            }
            return staged.ToArray();
        }

        /// <summary>Moves the staged &lt;name&gt;.new files into place.</summary>
        public static void ApplyFiles(string[] staged)
        {
            foreach (string target in staged)
            {
                if (File.Exists(target)) File.Delete(target);
                File.Move(target + ".new", target);
                Logger.Info("Installed display file " + Path.GetFileName(target)
                    + "; ADB maintenance puts it on the display at its next run.");
            }
        }

        /// <summary>Removes staged &lt;name&gt;.new files after a failed update.</summary>
        public static void DiscardFiles(string[] staged)
        {
            foreach (string target in staged) TryDelete(target + ".new");
        }

        /// <summary>
        /// Downloads and verifies everything in the signed manifest, then installs
        /// the display files and the new exe. Nothing is replaced unless all
        /// downloads are verified.
        /// </summary>
        public static void DownloadAndInstall(UpdateManifest m, Uri manifestUri, Config cfg)
        {
            string[] staged = StageFiles(m, manifestUri, cfg.AssetKeyBytes);
            string newPath;
            try
            {
                newPath = DownloadAndVerify(m, manifestUri);
            }
            catch
            {
                DiscardFiles(staged);
                throw;
            }
            ApplyFiles(staged);
            SwapIn(newPath);
        }

        /// <summary>Replaces the current executable with <paramref name="newPath"/>. Rolls back on failure.</summary>
        public static void SwapIn(string newPath)
        {
            string current = CurrentExePath;
            string old = current + ".old";

            if (File.Exists(old)) File.Delete(old); // Fails if an older instance still runs from it.
            File.Move(current, old);
            try
            {
                File.Move(newPath, current);
            }
            catch
            {
                File.Move(old, current);
                throw;
            }
            Logger.Info("Installed new executable; previous version kept as " + Path.GetFileName(old) + ".");
        }

        /// <summary>Starts the (new) executable with the same arguments plus --after-update.</summary>
        public static void StartNewInstance()
        {
            string[] all = Environment.GetCommandLineArgs();
            StringBuilder args = new StringBuilder();
            for (int i = 1; i < all.Length; i++)
            {
                if (string.Equals(all[i], "--after-update", StringComparison.OrdinalIgnoreCase)) continue;
                args.Append(Quote(all[i])).Append(' ');
            }
            args.Append("--after-update");

            ProcessStartInfo psi = new ProcessStartInfo(CurrentExePath, args.ToString());
            psi.UseShellExecute = false;
            psi.WorkingDirectory = Path.GetDirectoryName(CurrentExePath);
            Process.Start(psi);
            Logger.Info("Started new instance: " + psi.FileName + " " + psi.Arguments);
        }

        /// <summary>Removes the .old executable left by a previous update, if possible.</summary>
        public static void CleanupOld()
        {
            string old = CurrentExePath + ".old";
            if (File.Exists(old) && TryDelete(old)) Logger.Info("Removed " + Path.GetFileName(old) + ".");
            string stale = CurrentExePath + ".new";
            if (File.Exists(stale)) TryDelete(stale);
            string dir = Path.GetDirectoryName(CurrentExePath);
            foreach (string name in AssetNames)
            {
                string staleAsset = Path.Combine(dir, name + ".new");
                if (File.Exists(staleAsset)) TryDelete(staleAsset);
            }
        }

        // ------------------------------------------------------------------
        // Release tooling (run on the maintainer's PC, not on the room PC)
        // ------------------------------------------------------------------

        /// <summary>--keygen: creates an RSA-3072 key pair in <paramref name="outDir"/>.</summary>
        public static int KeyGen(string outDir)
        {
            Directory.CreateDirectory(outDir);
            string priv = Path.Combine(outDir, "benqpower-private.xml");
            string pub = Path.Combine(outDir, "benqpower-public.xml");
            if (File.Exists(priv))
            {
                Console.WriteLine("Refusing to overwrite existing " + priv);
                return 1;
            }
            using (RSACryptoServiceProvider rsa = new RSACryptoServiceProvider(3072))
            {
                rsa.PersistKeyInCsp = false;
                File.WriteAllText(priv, rsa.ToXmlString(true), Encoding.ASCII);
                File.WriteAllText(pub, rsa.ToXmlString(false), Encoding.ASCII);
                Console.WriteLine("Private key: " + priv + "  (keep it offline, never commit it)");
                Console.WriteLine("Public key:  " + pub);
                Console.WriteLine();
                Console.WriteLine("Put this line in src\\UpdateKey.cs and rebuild:");
                Console.WriteLine("        public const string PublicKeyXml = \"" + rsa.ToXmlString(false) + "\";");
            }
            return 0;
        }

        /// <summary>Name of the display-file key, next to benqpower-private.xml.</summary>
        public const string AssetKeyFileName = "benqpower-asset.key";

        /// <summary>
        /// --keygen-asset: creates the AES-256 key for encrypted display files in
        /// <paramref name="outDir"/> and prints the line for config.json.
        /// </summary>
        public static int KeyGenAsset(string outDir)
        {
            Directory.CreateDirectory(outDir);
            string path = Path.Combine(outDir, AssetKeyFileName);
            if (File.Exists(path))
            {
                Console.WriteLine("Refusing to overwrite existing " + path);
                return 1;
            }
            byte[] key = new byte[32];
            using (RandomNumberGenerator rng = new RNGCryptoServiceProvider()) rng.GetBytes(key);
            string b64 = Convert.ToBase64String(key);
            File.WriteAllText(path, b64, Encoding.ASCII);
            Console.WriteLine("Display-file key: " + path + "  (keep it with the private key, never commit it)");
            Console.WriteLine();
            Console.WriteLine("Put this line in the template config.json next to BenQPowerSetup.exe (USB stick),");
            Console.WriteLine("so every room gets it through the setup or a USB update:");
            Console.WriteLine("  \"assetKey\": \"" + b64 + "\"");
            return 0;
        }

        private static byte[] ReadAssetKey(string path)
        {
            byte[] key = Convert.FromBase64String(File.ReadAllText(path, Encoding.ASCII).Trim());
            if (key.Length != 32) throw new InvalidDataException(path + " is not a 32-byte base64 key.");
            return key;
        }

        /// <summary>AES-256-CBC, PKCS7. Output: 16-byte random IV followed by the ciphertext.</summary>
        public static byte[] Encrypt(byte[] plain, byte[] key)
        {
            using (RijndaelManaged aes = NewAes(key))
            {
                aes.GenerateIV();
                using (ICryptoTransform t = aes.CreateEncryptor())
                {
                    byte[] cipher = t.TransformFinalBlock(plain, 0, plain.Length);
                    byte[] result = new byte[16 + cipher.Length];
                    Buffer.BlockCopy(aes.IV, 0, result, 0, 16);
                    Buffer.BlockCopy(cipher, 0, result, 16, cipher.Length);
                    return result;
                }
            }
        }

        /// <summary>
        /// Reverses <see cref="Encrypt"/>. Integrity comes from the signed
        /// manifest (sha256 of the .enc file and plainSha256 of the result).
        /// </summary>
        public static byte[] Decrypt(byte[] data, byte[] key)
        {
            if (data.Length < 32 || data.Length % 16 != 0)
                throw new CryptographicException("Encrypted file has an invalid length.");
            using (RijndaelManaged aes = NewAes(key))
            {
                byte[] iv = new byte[16];
                Buffer.BlockCopy(data, 0, iv, 0, 16);
                aes.IV = iv;
                using (ICryptoTransform t = aes.CreateDecryptor())
                {
                    return t.TransformFinalBlock(data, 16, data.Length - 16);
                }
            }
        }

        private static RijndaelManaged NewAes(byte[] key)
        {
            RijndaelManaged aes = new RijndaelManaged();
            aes.BlockSize = 128; // AES
            aes.KeySize = 256;
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.PKCS7;
            aes.Key = key;
            return aes;
        }

        /// <summary>
        /// --make-release: writes update.json and update.json.sig next to
        /// <paramref name="exePath"/>. The version is read from the executable.
        /// </summary>
        public static int MakeRelease(string exePath, string privateKeyPath, string url)
        {
            exePath = Path.GetFullPath(exePath);
            byte[] exe = File.ReadAllBytes(exePath);
            Version v = AssemblyName.GetAssemblyName(exePath).Version;

            UpdateManifest m = new UpdateManifest();
            m.Version = v.ToString();
            m.Url = string.IsNullOrEmpty(url) ? Path.GetFileName(exePath) : url;
            m.Sha256 = Sha256Hex(exe);

            // Display files next to the exe go into the release too, encrypted when
            // benqpower-asset.key sits next to the private key (--keygen-asset).
            string dir = Path.GetDirectoryName(exePath);
            string assetKeyPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(privateKeyPath)), AssetKeyFileName);
            byte[] assetKey = File.Exists(assetKeyPath) ? ReadAssetKey(assetKeyPath) : null;
            System.Collections.Generic.List<UpdateFile> files = new System.Collections.Generic.List<UpdateFile>();
            foreach (string name in AssetNames)
            {
                string p = Path.Combine(dir, name);
                if (!File.Exists(p)) continue;
                byte[] data = File.ReadAllBytes(p);
                UpdateFile f = new UpdateFile();
                f.Name = name;
                if (assetKey != null)
                {
                    byte[] enc = Encrypt(data, assetKey);
                    File.WriteAllBytes(p + ".enc", enc);
                    f.Encrypted = true;
                    f.PlainSha256 = Sha256Hex(data);
                    f.Sha256 = Sha256Hex(enc);
                    f.Size = enc.LongLength;
                }
                else
                {
                    f.Sha256 = Sha256Hex(data);
                    f.Size = data.LongLength;
                }
                files.Add(f);
            }
            if (files.Count > 0) m.Files = files.ToArray();

            byte[] manifestBytes;
            using (MemoryStream ms = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(UpdateManifest)).WriteObject(ms, m);
                manifestBytes = ms.ToArray();
            }

            byte[] signature;
            using (RSACryptoServiceProvider rsa = new RSACryptoServiceProvider())
            {
                rsa.PersistKeyInCsp = false;
                rsa.FromXmlString(File.ReadAllText(privateKeyPath));
                if (rsa.PublicOnly)
                {
                    Console.WriteLine("That is a public key; --make-release needs the private key.");
                    return 1;
                }
                using (SHA256 sha = new SHA256CryptoServiceProvider())
                {
                    signature = rsa.SignData(manifestBytes, sha);
                }
            }

            string manifestPath = Path.Combine(dir, "update.json");
            File.WriteAllBytes(manifestPath, manifestBytes);
            File.WriteAllText(manifestPath + ".sig", Convert.ToBase64String(signature), Encoding.ASCII);

            Console.WriteLine("Version " + m.Version + ", sha256 " + m.Sha256);
            foreach (UpdateFile f in files)
                Console.WriteLine("Display file " + f.DownloadName + (f.Encrypted ? " (encrypted)" : "") + ", " + f.Size + " bytes, sha256 " + f.Sha256);
            if (files.Count == 0)
                Console.WriteLine("No display files next to the exe (" + string.Join(", ", AssetNames) + "); only the exe is updated.");
            else if (assetKey == null)
                Console.WriteLine("WARNING: no " + assetKeyPath + "; display files are published UNENCRYPTED. Create one with --keygen-asset.");
            Console.WriteLine("Wrote " + manifestPath);
            Console.WriteLine("Wrote " + manifestPath + ".sig");
            Console.WriteLine();
            StringBuilder assets = new StringBuilder(Path.GetFileName(exePath) + ", update.json, update.json.sig");
            foreach (UpdateFile f in files) assets.Append(", ").Append(f.DownloadName);
            Console.WriteLine("Create GitHub release v" + v.ToString(3) + " and upload these " + (3 + files.Count) + " assets:");
            Console.WriteLine("  " + assets);
            if (string.IsNullOrEmpty(UpdateKey.PublicKeyXml))
                Console.WriteLine("WARNING: this build has no public key in UpdateKey.cs; installed copies cannot verify updates.");
            return 0;
        }

        // ------------------------------------------------------------------
        // Helpers
        // ------------------------------------------------------------------

        private static bool VerifySignature(byte[] data, byte[] signature)
        {
            using (RSACryptoServiceProvider rsa = new RSACryptoServiceProvider())
            {
                rsa.PersistKeyInCsp = false;
                rsa.FromXmlString(UpdateKey.PublicKeyXml);
                using (SHA256 sha = new SHA256CryptoServiceProvider())
                {
                    return rsa.VerifyData(data, sha, signature);
                }
            }
        }

        private static UpdateManifest ParseManifest(byte[] bytes)
        {
            UpdateManifest m;
            using (MemoryStream ms = new MemoryStream(bytes))
            {
                m = (UpdateManifest)new DataContractJsonSerializer(typeof(UpdateManifest)).ReadObject(ms);
            }
            if (m == null || string.IsNullOrEmpty(m.Version) || string.IsNullOrEmpty(m.Url) || string.IsNullOrEmpty(m.Sha256))
                throw new InvalidDataException("update.json is missing version, url or sha256.");
            new Version(m.Version); // Throws on a malformed version.
            if (m.Files != null)
            {
                System.Collections.Generic.Dictionary<string, bool> seen = new System.Collections.Generic.Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                foreach (UpdateFile f in m.Files)
                {
                    // Names come from a fixed list: no paths, nothing else can be written.
                    if (f == null || Array.IndexOf(AssetNames, f.Name) < 0)
                        throw new InvalidDataException("update.json lists a file that is not allowed: " + (f == null ? "null" : f.Name));
                    if (seen.ContainsKey(f.Name))
                        throw new InvalidDataException("update.json lists " + f.Name + " twice.");
                    seen[f.Name] = true;
                    if (f.Sha256 == null || f.Sha256.Length != 64)
                        throw new InvalidDataException("update.json has no valid sha256 for " + f.Name + ".");
                    if (f.Encrypted && (f.PlainSha256 == null || f.PlainSha256.Length != 64))
                        throw new InvalidDataException("update.json has no valid plainSha256 for encrypted " + f.Name + ".");
                }
            }
            return m;
        }

        private static byte[] Download(Uri uri, int maxBytes)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(uri);
            req.Timeout = HttpTimeoutMs;
            req.ReadWriteTimeout = HttpTimeoutMs;
            req.AllowAutoRedirect = true; // GitHub redirects release downloads to its CDN.
            req.UserAgent = "BenQPower/" + RunningVersion;
            req.CachePolicy = new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore);

            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (Stream s = resp.GetResponseStream())
            using (MemoryStream ms = new MemoryStream())
            {
                byte[] buf = new byte[81920];
                int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    ms.Write(buf, 0, n);
                    if (ms.Length > maxBytes)
                        throw new InvalidDataException("Download larger than " + maxBytes + " bytes: " + uri);
                }
                return ms.ToArray();
            }
        }

        private static void EnableTls12()
        {
            // .NET 4.x may default to TLS 1.0, which GitHub refuses.
            // 3072 = SecurityProtocolType.Tls12 (no named constant on 4.0).
            try
            {
                ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;
            }
            catch (NotSupportedException)
            {
                Logger.Warn("TLS 1.2 not supported by this .NET runtime; update download may fail.");
            }
        }

        private static string Sha256Hex(byte[] data)
        {
            using (SHA256 sha = new SHA256CryptoServiceProvider())
            {
                byte[] h = sha.ComputeHash(data);
                StringBuilder sb = new StringBuilder(h.Length * 2);
                foreach (byte b in h) sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }

        private static string Quote(string arg)
        {
            if (arg.Length > 0 && arg.IndexOfAny(new char[] { ' ', '\t', '"' }) < 0) return arg;
            return "\"" + arg.Replace("\"", "\\\"") + "\"";
        }

        private static bool TryDelete(string path)
        {
            try { File.Delete(path); return true; }
            catch { return false; }
        }
    }

    /// <summary>
    /// Update check in the background app: daily at a fixed local time
    /// (updateTimeOfDay, e.g. "22:30") or, if that is empty, every
    /// updateCheckHours. A one-minute tick compares against the wall clock, so
    /// a check that was due while the PC slept runs right after resume.
    /// When a verified update has been installed it starts the new version
    /// and asks the UI thread to exit.
    /// </summary>
    public sealed class UpdateScheduler : IDisposable
    {
        private const int TickMs = 60 * 1000;

        private readonly Config _cfg;
        private readonly Action _requestExit;
        private readonly Timer _timer;
        private DateTime _nextDue;
        private int _busy;
        private bool _done;

        public UpdateScheduler(Config cfg, Action requestExit)
        {
            _cfg = cfg;
            _requestExit = requestExit;
            DateTime now = DateTime.Now;
            if (_cfg.UpdateTime.HasValue)
            {
                _nextDue = NextDailyTime(now, _cfg.UpdateTime.Value);
                Logger.Info("Self-update enabled: daily at " + _cfg.UpdateTimeOfDay + ", next check " + Format(_nextDue) + ".");
            }
            else
            {
                _nextDue = now.AddMinutes(_cfg.UpdateInitialDelayMinutes);
                Logger.Info("Self-update enabled: first check " + Format(_nextDue) + ", then every " + _cfg.UpdateCheckHours + " h.");
            }
            _timer = new Timer(OnTick, null, TickMs, TickMs);
        }

        private static DateTime NextDailyTime(DateTime now, TimeSpan timeOfDay)
        {
            DateTime today = now.Date + timeOfDay;
            return today > now ? today : today.AddDays(1);
        }

        private static string Format(DateTime t)
        {
            return t.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        }

        private void OnTick(object state)
        {
            if (_done || DateTime.Now < _nextDue) return;
            if (Interlocked.Exchange(ref _busy, 1) == 1) return;
            try
            {
                DateTime now = DateTime.Now;
                _nextDue = _cfg.UpdateTime.HasValue
                    ? NextDailyTime(now, _cfg.UpdateTime.Value)
                    : now.AddHours(_cfg.UpdateCheckHours);
                RunCheck();
                if (!_done) Logger.Info("Next update check " + Format(_nextDue) + ".");
            }
            finally
            {
                Interlocked.Exchange(ref _busy, 0);
            }
        }

        private void RunCheck()
        {
            try
            {
                Updater.CleanupOld();

                // Someone may already have replaced the exe on disk (e.g. with
                // --update from an admin prompt); then just restart into it.
                Version onDisk = AssemblyName.GetAssemblyName(Updater.CurrentExePath).Version;
                if (onDisk > Updater.RunningVersion)
                {
                    Logger.Info("Newer executable on disk (" + onDisk + "); restarting into it.");
                    Restart();
                    return;
                }

                Uri manifestUri;
                UpdateManifest m = Updater.CheckForUpdate(_cfg, Updater.RunningVersion, out manifestUri);
                if (m == null)
                {
                    Logger.Info("No update available.");
                    return;
                }
                Updater.DownloadAndInstall(m, manifestUri, _cfg);
                Restart();
            }
            catch (Exception ex)
            {
                Logger.Error("Update failed (will retry at the next check)", ex);
            }
        }

        private void Restart()
        {
            Updater.StartNewInstance();
            _done = true;
            _requestExit();
        }

        public void Dispose()
        {
            _timer.Dispose();
        }
    }
}
