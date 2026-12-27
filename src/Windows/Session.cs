using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Sona.Installer
{
    /// <summary>
    /// What the window and the unattended (test) mode share: looking at the
    /// computer, downloading, the summary, installing, undoing. Holds no
    /// window of its own.
    /// </summary>
    public sealed class Session
    {
        public Computer Pc;
        public List<Check> Checks = new List<Check>();
        public Choices Choices = new Choices();
        public string DownloadUrl = "", DownloadSha256 = "";   // given on the command line, for tests
        public Action<string> Log = _ => { };
        public Action<string> Say = _ => { };
        public Action<int> Progress = _ => { };

        public static string Version => typeof(Session).Assembly.GetName().Version.ToString(3);

        public void Look()
        {
            Pc = SystemCheck.Look(Say);
            Checks = SystemCheck.Judge(Pc);
            foreach (var c in Checks) Log(c.ToString());
            Server.Clear();
            if (!Pc.Online) return;
            Say("Asking sonalinux.com which images it has.");
            var downloader = new Downloader { Log = Log };
            var asked = SonaImage.All.Select(downloader.Ask).ToArray();
            Task.WaitAll(asked);
            for (int i = 0; i < asked.Length; i++)
            {
                Server[SonaImage.All[i].Kind] = asked[i].Result;
                Log($"{SonaImage.All[i].FileName}: on the server: {asked[i].Result.Found?.ToString() ?? "unknown"}, {asked[i].Result.Bytes} bytes.");
            }
        }

        /// <summary>What sonalinux.com said about each image.</summary>
        public readonly Dictionary<ImageKind, OnServer> Server = new Dictionary<ImageKind, OnServer>();

        /// <summary>Why this image can't be used on this computer, or null. An image that is here as a file already needs no server.</summary>
        public string Problem(SonaImage image)
        {
            bool given = !string.IsNullOrEmpty(DownloadUrl) || !string.IsNullOrEmpty(Choices.IsoPath) && !IsDownload(Choices.IsoPath);
            Server.TryGetValue(image.Kind, out var server);
            return image.Problem(Pc.SecureBoot, Pc.TrustsLinux, given ? -1 : Pc.CFreeBytes, Pc.Downloaded.Contains(image.Kind), given ? null : server);
        }

        public bool Missing(SonaImage image) => Server.TryGetValue(image.Kind, out var server) && server.Found == false;

        public void Choose(SonaImage image)
        {
            // What was downloaded before is another image.
            if (image != Choices.Image && !string.IsNullOrEmpty(Choices.IsoPath) && IsDownload(Choices.IsoPath)) Choices.IsoPath = Choices.IsoSha256 = "";
            Choices.Image = image;
        }

        static bool IsDownload(string path) =>
            string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), Path.GetFullPath(State.Folder), StringComparison.OrdinalIgnoreCase);

        public bool Blocked => Checks.Any(c => c.State == CheckState.Blocker);
        public bool CanGoAlongside => Pc?.C != null && Pc.CSizeMin >= 0 && Pc.MaxSonaBytes(Choices.Image) / DiskPlan.GB >= DiskPlan.MinSonaGB;
        public int MaxSonaGB => Pc == null ? 0 : (int)Math.Min(int.MaxValue, Pc.MaxSonaBytes(Choices.Image) / DiskPlan.GB);

        /// <summary>Downloads the installer image (or checks the one given). Sets Choices.IsoPath.</summary>
        public async Task Download(CancellationToken cancel)
        {
            var image = Choices.Image;
            // (After Back, IsoPath can name the download of an image chosen before.)
            if (!string.IsNullOrEmpty(Choices.IsoPath) && File.Exists(Choices.IsoPath) && !IsDownload(Choices.IsoPath))
            {
                if (!string.IsNullOrEmpty(Choices.IsoSha256))
                {
                    Say("Checking the install disc's fingerprint.");
                    if (!await Downloader.Matches(Choices.IsoPath, Choices.IsoSha256, cancel))
                        throw new InvalidOperationException("The install disc given does not match its fingerprint (SHA-256).");
                }
                CheckChosen(Choices.IsoPath);
                return;
            }
            var downloader = new Downloader { Log = Log };
            Release release;
            if (!string.IsNullOrEmpty(DownloadUrl))
            {
                release = new Release { FileName = image.FileName, Sha256 = DownloadSha256.ToLowerInvariant(), SumFrom = "the command line" };
                release.Sources.Add(new Source { Name = "the address given", Url = DownloadUrl });
            }
            else
            {
                Say($"Finding the newest version of {image.Name}.");
                try { release = await downloader.FindRelease(image); }
                catch (ImageMissingException)
                {
                    Server[image.Kind] = new OnServer { Found = false };
                    throw;
                }
            }
            Log($"Install disc {release.FileName}, SHA-256 {release.Sha256} (from {release.SumFrom}).");
            State.EnsureFolder();
            string path = Path.Combine(State.Folder, image.FileName);
            DropOtherDownloads(image);
            int lastTenth = -1;
            var used = await downloader.Download(release, path, (done, total, source) =>
            {
                if (total > 0)
                {
                    int percent = (int)(100 * done / total);
                    Progress(percent);
                    if (percent / 10 != lastTenth)
                    {
                        lastTenth = percent / 10;
                        Say($"Downloaded {percent} percent, from {source.Name}.");
                    }
                }
            }, cancel);
            Say(used == null ? "The install disc was already downloaded, and its fingerprint matches." :
                $"Downloaded from {used.Name}. Its fingerprint matches.");
            Choices.IsoPath = path;
            Choices.IsoSha256 = release.Sha256;
            CheckChosen(path);
        }

        /// <summary>Drive C has room for one image, so what is there of another one goes.</summary>
        void DropOtherDownloads(SonaImage chosen)
        {
            foreach (var other in SonaImage.All.Where(i => i != chosen))
                foreach (string file in new[] { other.FileName, other.FileName + ".part" }.Select(n => Path.Combine(State.Folder, n)).Where(File.Exists))
                {
                    File.Delete(file);
                    Pc?.Downloaded.Remove(other.Kind);
                    Say($"Removed the earlier download of {other.Name}, to make room.");
                }
        }

        /// <summary>The disc is one this program can use, it is the kind that was chosen, and nothing is known that would keep it from starting.</summary>
        void CheckChosen(string path)
        {
            var disc = Engine.CheckImage(path);
            var image = Choices.Image;
            if (disc.Signed != image.Signed)
                throw new InvalidOperationException(image.Signed
                    ? "This install disc is not one that can start with Secure Boot on."
                    : $"This install disc is the Secure Boot image, and not {image.Name}.");
            if (Pc == null || !Pc.SecureBoot || !disc.Signed) return;
            string list = Firmware.SbatLevel();
            using (var iso = IsoReader.Open(path))
                foreach (var file in disc.EspFiles.Where(f => f.Value.EndsWith(".efi", StringComparison.OrdinalIgnoreCase)))
                {
                    string refused = Sbat.Refused(list, iso.ReadAll(file.Key));
                    if (refused == null) continue;
                    Log($"{file.Key} is refused by this computer's list: {refused}. The list: {list.Replace("\n", "; ")}");
                    throw new InvalidOperationException("This computer has a newer list of start files that Secure Boot must refuse, and one that the Secure Boot image starts with is on it. " +
                        "So it can't start here while Secure Boot is on. Nothing was changed. A sighted helper can switch Secure Boot off in the firmware settings, and then all of Sona's images can start.");
                }
        }

        /// <summary>SONAWIN's size: for the downloaded disc when there is one, otherwise the usual size.</summary>
        public long InstallerBytes()
        {
            var disc = Disc;
            return disc != null ? DiskPlan.BytesFor(disc.Bytes) : Choices.Image.InstallerBytes;
        }

        /// <summary>The disc that will be installed from, once it is here.</summary>
        DiscImage Disc
        {
            get
            {
                try { return string.IsNullOrEmpty(Choices.IsoPath) || !File.Exists(Choices.IsoPath) ? null : Engine.CheckImage(Choices.IsoPath); }
                catch (Exception) { return null; }
            }
        }

        public Answers MakeAnswers()
        {
            var c = Choices;
            return new Answers
            {
                Mode = c.Mode,
                DiskGuid = Pc.DiskGuid,
                DiskDescription = Pc.DiskDescription,
                DiskSize = Pc.DiskSize,
                EspGuid = Pc.Esp?.Guid ?? "",
                TimeZone = WindowsMaps.TimeZone(Pc.TimeZoneId),
                Keymap = WindowsMaps.Keymap(Pc.Keyboard),
                Locale = WindowsMaps.Locale(Pc.Culture),
                HostName = c.HostName,
                UserName = c.UserName,
                FullName = c.FullName,
                PasswordHash = string.IsNullOrEmpty(c.Password) ? "" : ShaCrypt.Hash(c.Password),
                WifiSsid = c.CarryWifi ? c.WifiSsid : "",
                WifiPassword = c.CarryWifi ? c.WifiPassword : "",
                Program = "Sona Linux Installer " + Version,
            };
        }

        /// <summary>Everything that will happen, in sentences, for the last confirmation.</summary>
        public List<string> Summary()
        {
            var c = Choices;
            var lines = new List<string>();
            long installerBytes = InstallerBytes();
            var plan = DiskPlan.Make(c.Mode, Pc.C, Math.Max(0, Pc.CSizeMin), Pc.Partitions, Pc.DiskSize, (long)c.SonaGB * DiskPlan.GB, installerBytes, c.Image.Reserve);
            if (c.Mode == InstallMode.Alongside)
            {
                lines.Add($"Sona will be installed next to Windows, on {Pc.DiskDescription}.");
                lines.Add(plan.Shrink
                    ? $"Drive C will shrink from {plan.OriginalCSize / DiskPlan.GB} GB to {plan.NewCSize / DiskPlan.GB} GB, using Windows' own tools. Your files on it stay as they are."
                    : "Drive C keeps its size: there is free space after it already.");
                lines.Add($"Sona gets {c.SonaGB} GB, and a {installerBytes / DiskPlan.GiB} GB partition holds Sona's install disc until Sona is installed; at Sona's first start, Sona gets that space too.");
                lines.Add("Afterwards, each time the computer starts, a boot menu beeps and starts Sona after a few seconds. Windows is in that menu too.");
            }
            else
            {
                lines.Add($"Sona will REPLACE Windows. Everything on {Pc.DiskDescription} will be erased: Windows, your programs and your files on it.");
                lines.Add("Other disks and USB drives are not touched.");
                if (plan.Shrink) lines.Add($"First drive C shrinks by {(plan.OriginalCSize - plan.NewCSize + DiskPlan.GB / 2) / DiskPlan.GB} GB, to make room for Sona's install disc.");
            }
            lines.Add("Fast Startup will be switched off" + (Pc.BitLocker == BitLockerState.On ? ", and BitLocker paused for the next three restarts." : "."));
            lines.Add($"Sona's install disc, {c.Image.Name}, has been downloaded. It will be copied onto its partition, the download on drive C deleted, and the computer will restart into it once.");
            string tz = WindowsMaps.TimeZone(Pc.TimeZoneId);
            lines.Add($"Your Sona account: user name {c.UserName}" + (string.IsNullOrEmpty(c.FullName) ? "" : $" ({c.FullName})") +
                ", with the password you typed. The computer will be called " + c.HostName + ".");
            if (!string.IsNullOrEmpty(tz)) lines.Add($"Time zone, taken from Windows: {tz.Replace('_', ' ')}.");
            if (c.CarryWifi) lines.Add($"Sona's install disc, and Sona afterwards, will connect to the Wi-Fi network {c.WifiSsid} by themselves.");
            bool offline = Disc != null && Disc.Offline;
            lines.Add("Sona's install disc starts with its desktop and the Linda screen reader talking. It says what it will do, " +
                (offline ? "" : "connects to the internet (a cable, or the Wi-Fi network carried over), ") +
                "gives you 30 seconds to press Escape and stop before it changes anything, then installs Sona from its own partition" +
                (offline ? ". It doesn't need the internet for that. It takes from ten minutes to half an hour."
                         : ", and gets the rest from the internet. That takes from ten minutes to half an hour, longer on a slow connection."));
            if (c.Image.Offline && !offline)
                lines.Add("Please note: this full image is an older one, whose installer still asks for the internet, so the computer has to be online for it.");
            if (c.Image.Signed)
                lines.Add("The Secure Boot image may or may not start on this computer. If it doesn't, a message can stand on the screen that nothing reads aloud. " +
                    "So if you hear nothing five minutes after the restart, hold the power button down for ten seconds, and then switch the computer on again. " +
                    "Windows starts then, with everything on it as before. Run this program again there to remove Sona's installer.");
            lines.Add("If anything goes wrong before the restart, everything is put back as it was.");
            return lines;
        }
    }
}
