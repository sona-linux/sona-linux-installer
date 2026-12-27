using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Sona.Installer
{
    /// <summary>
    /// What the Windows program needs from Sona's install disc (one of the
    /// live discs in SonaImage), and copying it onto the SONAWIN partition.
    ///
    /// The disc's folder sona-wininst holds the kernel, an initrd, the boot
    /// loader and boot.json, which Sona's side of this repository puts there
    /// (nixos/sona-from-windows.nix). In format 2 the boot loader is
    /// systemd-boot. In format 3, the Secure Boot disc's, it is what Ubuntu
    /// signed, shim and GRUB with a menu for it, and "esp_files" says where
    /// each file goes on the EFI partition. The disc's store,
    /// nix-store.squashfs, can be more than one FAT32 file can hold
    /// (4 GiB less one byte). So it is written onto SONAWIN in parts of 2 GiB
    /// (nix-store.squashfs.000, .001, ...), as boot.json says, and Sona's
    /// start joins them again without copying anything into memory.
    /// </summary>
    public sealed class DiscImage
    {
        public string Options = "";        // the kernel's command line
        public string Version = "";
        public long Bytes;                 // what the files take on SONAWIN
        public string PartsPrefix = "/nix-store.squashfs.";
        public int PartsDigits = 3;
        public long PartBytes = 2L * 1024 * 1024 * 1024;
        public long StoreBytes;
        /// <summary>It starts with Ubuntu's signed files, so with Secure Boot on too.</summary>
        public bool Signed;
        /// <summary>Everything Sona needs is on it, and its installer doesn't ask for the internet.</summary>
        public bool Offline;
        /// <summary>What goes on the EFI partition: (file on the disc, file there).</summary>
        public List<KeyValuePair<string, string>> EspFiles = new List<KeyValuePair<string, string>>();

        public const string BootJson = "/sona-wininst/boot.json";
        public const string Store = "/nix-store.squashfs";
        public const string Label = "SONAWIN";
        /// <summary>Copied as they are.</summary>
        public static readonly string[] WholeFiles = { "/sona-wininst/bzImage", "/sona-wininst/initrd", BootJson };
        /// <summary>
        /// The same for this disc. What Ubuntu signed goes onto SONAWIN too:
        /// when Windows is replaced, its EFI partition goes, and Sona's
        /// installer puts these files on the new one (sona_fromwindows.py).
        /// </summary>
        public IEnumerable<string> Whole => Signed ? WholeFiles.Concat(EspFiles.Select(f => f.Key)) : WholeFiles;
        public const string Loader = "/sona-wininst/systemd-bootx64.efi";
        /// <summary>The program's own folder on the EFI partition, and what the firmware starts in it.</summary>
        public const string EspFolder = "EFI/sona-installer/", EspLoader = EspFolder + "BOOTX64.EFI";
        /// <summary>
        /// The first place where Ubuntu's GRUB looks for its menu, on the
        /// partition it was started from. A Sona that is installed with Secure
        /// Boot has a file there too, which leads to its own menu.
        /// </summary>
        public const string GrubWay = "boot/grub/x86_64-efi/grub.cfg";
        /// <summary>What tells this program's file there from another's.</summary>
        public const string GrubWayMark = "sona-installer";
        /// <summary>FAT32's limit for one file: 4 GiB less one byte.</summary>
        public const long Fat32MaxFile = 4L * 1024 * 1024 * 1024 - 1;

        public static DiscImage Check(string isoPath)
        {
            using (var iso = IsoReader.Open(isoPath)) return Check(iso);
        }

        public static DiscImage Check(IsoReader iso)
        {
            if (iso.Find(BootJson) == null)
                throw new InvalidOperationException("This Sona install disc is too old to be started from Windows: it has no sona-wininst folder.");
            var o = Json.Parse(Encoding.UTF8.GetString(iso.ReadAll(BootJson)));
            long format = Json.Long(o, "format");
            if (format != 2 && format != 3 || Json.Str(o, "label") != Label)
                throw new InvalidOperationException("This Sona install disc was made for a different version of this program.");
            var image = new DiscImage
            {
                Options = Json.Str(o, "options") ?? "", Version = Json.Str(o, "version") ?? "",
                Signed = format == 3, Offline = Json.Bool(o, "offline"),
            };
            if (image.Signed)
                foreach (var file in Json.List(Json.Get(o, "esp_files")))
                    image.EspFiles.Add(new KeyValuePair<string, string>(Json.Str(file, "from") ?? "", Json.Str(file, "to") ?? ""));
            else
                image.EspFiles.Add(new KeyValuePair<string, string>(Loader, EspLoader));
            if (!image.EspFiles.Any(f => f.Value == EspLoader) || !image.EspFiles.All(f => GoodEspFile(f.Key, f.Value)))
                throw new InvalidOperationException("This Sona install disc asks for start files in a place this program does not know.");
            var parts = Json.Get(o, "squashfs_parts");
            if (parts != null)
            {
                image.PartsPrefix = Json.Str(parts, "prefix") ?? image.PartsPrefix;
                image.PartsDigits = (int)Json.Long(parts, "digits", image.PartsDigits);
                image.PartBytes = Json.Long(parts, "bytes", image.PartBytes);
            }
            if (image.PartBytes <= 0 || image.PartBytes > Fat32MaxFile || image.PartBytes % 4096 != 0 ||
                image.PartsDigits < 1 || image.PartsDigits > 4 || image.PartsPrefix != "/nix-store.squashfs.")
                throw new InvalidOperationException("This Sona install disc asks for its store to be split in a way this program does not know.");
            foreach (string f in WholeFiles.Concat(image.EspFiles.Select(x => x.Key)))
            {
                var e = iso.Find(f) ?? throw new InvalidOperationException($"The Sona install disc has no {f}.");
                if (e.Size > Fat32MaxFile)
                    throw new InvalidOperationException($"{f} is too big for a FAT32 partition.");
                if (image.Whole.Contains(f)) image.Bytes += e.Size;
            }
            var store = iso.Find(Store) ?? throw new InvalidOperationException($"The Sona install disc has no {Store}.");
            image.StoreBytes = store.Size;
            if (image.PartCount >= (long)Math.Pow(10, image.PartsDigits))
                throw new InvalidOperationException("The Sona install disc's store is too big for this program.");
            image.Bytes += store.Size + 4096;
            return image;
        }

        /// <summary>Only from the disc's own folder, and only into the program's folder on the EFI partition, or GRUB's menu.</summary>
        static bool GoodEspFile(string from, string to) =>
            System.Text.RegularExpressions.Regex.IsMatch(from, @"^/sona-wininst/[A-Za-z0-9._-]+$") &&
            (to == GrubWay || System.Text.RegularExpressions.Regex.IsMatch(to, "^" + EspFolder + "[A-Za-z0-9][A-Za-z0-9._-]*$"));

        public long PartCount => (StoreBytes + PartBytes - 1) / PartBytes;

        /// <summary>The name of part number n of the store on SONAWIN: /nix-store.squashfs.000 and so on.</summary>
        public string PartName(long n) => PartsPrefix + n.ToString(new string('0', PartsDigits));

        /// <summary>
        /// Copies the files into target (SONAWIN's root), checking each copy
        /// against the disc. The last part of the store is filled up to a
        /// whole 4 KiB block with zeros, which its file system ignores (the
        /// device that joins the parts counts in 512-byte sectors).
        /// progress gets (bytes so far, all bytes).
        /// </summary>
        public void CopyTo(string isoPath, string target, Action<long, long> progress, Action<string> log, CancellationToken cancel)
        {
            using (var iso = IsoReader.Open(isoPath))
            {
                var store = iso.Find(Store);
                var pieces = new List<Tuple<string, IsoReader.Entry, long, long>>();
                foreach (string f in Whole)
                {
                    var e = iso.Find(f);
                    pieces.Add(Tuple.Create(f, e, 0L, e.Size));
                }
                for (long n = 0; n < PartCount; n++)
                {
                    long offset = n * PartBytes;
                    pieces.Add(Tuple.Create(PartName(n), store, offset, Math.Min(PartBytes, store.Size - offset)));
                }
                long total = pieces.Sum(x => x.Item4), before = 0;
                foreach (var piece in pieces)
                {
                    string path = Path.Combine(target, piece.Item1.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    bool last = piece.Item2 == store && piece.Item3 + piece.Item4 >= store.Size;
                    long pad = last ? (4096 - piece.Item4 % 4096) % 4096 : 0;
                    string wanted;
                    using (var sha = SHA256.Create())
                    using (var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
                    using (var hashing = new CryptoStream(output, sha, CryptoStreamMode.Write))
                    {
                        long start = before;
                        iso.CopyRange(piece.Item2, piece.Item3, piece.Item4, hashing, done =>
                        {
                            cancel.ThrowIfCancellationRequested();
                            progress?.Invoke(start + done, total);
                        });
                        if (pad > 0) hashing.Write(new byte[pad], 0, (int)pad);
                        hashing.FlushFinalBlock();
                        wanted = Hex(sha.Hash);
                    }
                    before += piece.Item4;
                    string got = Downloader.Sha256File(path, cancel);
                    if (got != wanted) throw new IOException($"The copy of {piece.Item1} on the installer's partition is not the same as on the disc.");
                    log?.Invoke($"Copied and checked {piece.Item1} ({(piece.Item4 + pad) / (1024 * 1024)} MB).");
                }
            }
        }

        static string Hex(byte[] bytes)
        {
            var sb = new StringBuilder();
            foreach (byte b in bytes) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }
    }
}
