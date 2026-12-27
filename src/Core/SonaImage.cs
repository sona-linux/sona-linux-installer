using System;
using System.Collections.Generic;
using System.Linq;

namespace Sona.Installer
{
    public enum ImageKind { Regular, Full, SecureBoot }

    /// <summary>Whether this computer's firmware trusts the key that Ubuntu's start files are signed with.</summary>
    public enum KeyTrust { Unknown, Yes, No }

    /// <summary>What the server said about an image. Null: it was not asked, or gave no answer.</summary>
    public sealed class OnServer
    {
        public bool? Found;
        public long Bytes = -1;
    }

    /// <summary>
    /// The images of Sona a person can choose between. Each is an install
    /// disc on sonalinux.com, with its fingerprint beside it (NAME.sha256).
    /// </summary>
    public sealed class SonaImage
    {
        public const string Server = "https://sonalinux.com/";

        public ImageKind Kind { get; private set; }
        /// <summary>For the answers file and the log.</summary>
        public string Id { get; private set; }
        public string FileName { get; private set; }
        /// <summary>In a sentence: "the full image".</summary>
        public string Name { get; private set; }
        /// <summary>What the download takes, said as "about 5 GB".</summary>
        public int AboutGB { get; private set; }
        /// <summary>SONAWIN's usual size. A disc that needs more gets more (DiskPlan.BytesFor).</summary>
        public long InstallerBytes { get; private set; }

        /// <summary>Installs without the internet.</summary>
        public bool Offline => Kind == ImageKind.Full;
        /// <summary>Starts with Ubuntu's signed files, so with Secure Boot on too.</summary>
        public bool Signed => Kind == ImageKind.SecureBoot;
        public string Url => Server + FileName;
        public string SumUrl => Url + ".sha256";
        /// <summary>The disc sits on drive C until it is on SONAWIN, so drive C keeps this much for it.</summary>
        public long Reserve => (AboutGB + 1) * DiskPlan.GB;
        /// <summary>What has to be free on drive C before the download.</summary>
        public long FreeNeeded => Reserve + DiskPlan.GB;

        public static readonly SonaImage Regular = new SonaImage
        {
            Kind = ImageKind.Regular, Id = "regular", FileName = "sona.iso", Name = "the regular image",
            AboutGB = 5, InstallerBytes = DiskPlan.InstallerBytes,
        };
        public static readonly SonaImage Full = new SonaImage
        {
            Kind = ImageKind.Full, Id = "full", FileName = "sona-full.iso", Name = "the full image",
            AboutGB = 11, InstallerBytes = 12 * DiskPlan.GiB,
        };
        public static readonly SonaImage SecureBoot = new SonaImage
        {
            Kind = ImageKind.SecureBoot, Id = "secureboot", FileName = "sona-secure-boot.iso", Name = "the Secure Boot image",
            AboutGB = 5, InstallerBytes = DiskPlan.InstallerBytes,
        };
        public static readonly SonaImage[] All = { Regular, Full, SecureBoot };

        public static SonaImage ById(string id) =>
            All.FirstOrDefault(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));

        public override string ToString() => Name;

        /// <summary>The choice's own line, with its access key.</summary>
        public string Label
        {
            get
            {
                switch (Kind)
                {
                    case ImageKind.Full: return $"&Full image, about {AboutGB} GB. Installs without the internet";
                    case ImageKind.SecureBoot: return $"Secure Boo&t image, about {AboutGB} GB. May not start on every computer. Needs the internet while installing";
                    default: return $"&Regular image, about {AboutGB} GB. Needs the internet while installing";
                }
            }
        }

        /// <summary>What the page says about it.</summary>
        public string About
        {
            get
            {
                switch (Kind)
                {
                    case ImageKind.Full:
                        return $"The full image, about {AboutGB} GB. Once it is downloaded, Sona installs from it without the internet. " +
                               "The first update brings what is newer by then. It has NVIDIA's graphics drivers on it too. It can't start with Secure Boot on.";
                    case ImageKind.SecureBoot:
                        return $"The Secure Boot image, about {AboutGB} GB. It is for computers on which Secure Boot is on and stays on. " +
                               "It may or may not start on your computer: that depends on the firmware its maker put in. If you hear nothing for five minutes after the restart, hold the power button to switch the computer off, and switch it on again: Windows starts as before. " +
                               "It needs the internet twice: for the download, and again while Sona installs. " +
                               "With it, NVIDIA's own graphics driver and some Broadcom Wi-Fi cards don't work.";
                    default:
                        return $"The regular image, about {AboutGB} GB. It needs the internet twice: for the download, and again while Sona installs, " +
                               "when it fetches the rest of Sona. It can't start with Secure Boot on.";
                }
            }
        }

        /// <summary>
        /// Why this image can't be used on this computer, in sentences, or
        /// null when nothing is known to be in the way.
        /// </summary>
        public string Problem(bool secureBootOn, KeyTrust trust, long cFreeBytes, bool alreadyDownloaded, OnServer server)
        {
            if (server?.Found == false)
                return $"{Upper(Name)} is not on sonalinux.com at the moment. Choose another one, or try again another day.";
            if (secureBootOn && !Signed)
                return $"Secure Boot is on, and {Name} can't start with it on. Choose the Secure Boot image, " +
                       "or go back and use the Firmware settings button, where a sighted helper can switch Secure Boot off.";
            if (secureBootOn && trust == KeyTrust.No)
                return $"{Upper(Name)} can't start on this computer as it is set up now: its firmware trusts only Windows, and not the key of Microsoft's that Linux is signed with. " +
                       "A sighted helper can change that in the firmware settings. It is often called Allow Microsoft third-party UEFI CA. Or Secure Boot can be switched off there.";
            if (cFreeBytes >= 0 && !alreadyDownloaded && cFreeBytes < FreeNeeded)
                return $"Drive C has only {cFreeBytes / DiskPlan.GB} GB free, and {Name} needs about {FreeNeeded / DiskPlan.GB} GB free there while it is downloaded. " +
                       "Free some space, or choose a smaller one.";
            return null;
        }

        /// <summary>The one to point at, and why, in a sentence. The person chooses.</summary>
        public static SonaImage Suggest(bool secureBootOn, out string why)
        {
            why = secureBootOn
                ? "Suggested for this computer: the Secure Boot image, because Secure Boot is on here."
                : "Suggested for this computer: the regular image, or the full one if your internet is slow or not always there.";
            return secureBootOn ? SecureBoot : Regular;
        }

        static string Upper(string text) => char.ToUpperInvariant(text[0]) + text.Substring(1);
    }
}
