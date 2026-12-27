using System;
using System.Collections.Generic;
using System.Text;

namespace Sona.Installer
{
    /// <summary>
    /// Which start files a computer refuses by their generation (SBAT).
    ///
    /// Shim, and each program it starts, has a section .sbat with lines
    /// "grub,5,...": a component and its generation. The firmware keeps a list
    /// of the lowest ones that may still start (shim's variable SbatLevelRT),
    /// which updates of Windows raise when a flaw is found. Shim shows a refusal
    /// on the screen, which nobody reads aloud, so it is better known before.
    /// </summary>
    public static class Sbat
    {
        /// <summary>"component,generation" of each line. Lines that are not that are left out.</summary>
        public static Dictionary<string, int> Parse(string text)
        {
            var found = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (string line in (text ?? "").Trim('\0', '\uFEFF').Split('\n'))
            {
                string[] f = line.Trim('\r', ' ', '\0').Split(',');
                if (f.Length >= 2 && int.TryParse(f[1], out int generation)) found[f[0]] = generation;
            }
            return found;
        }

        /// <summary>The section .sbat of a UEFI program (a PE file), or "" when it has none.</summary>
        public static string SectionOf(byte[] pe)
        {
            try
            {
                int header = BitConverter.ToInt32(pe, 0x3C);
                if (Encoding.ASCII.GetString(pe, header, 4) != "PE\0\0") return "";
                int sections = BitConverter.ToUInt16(pe, header + 6);
                int table = header + 24 + BitConverter.ToUInt16(pe, header + 20);
                for (int i = 0; i < sections; i++)
                {
                    int at = table + 40 * i;
                    if (Encoding.ASCII.GetString(pe, at, 8).TrimEnd('\0') != ".sbat") continue;
                    int size = Math.Min(BitConverter.ToInt32(pe, at + 8), BitConverter.ToInt32(pe, at + 16));
                    return Encoding.UTF8.GetString(pe, BitConverter.ToInt32(pe, at + 20), size);
                }
            }
            catch (ArgumentException) { }
            return "";
        }

        /// <summary>The first component of a program that this list refuses, or null.</summary>
        public static string Refused(string list, byte[] program)
        {
            var lowest = Parse(list);
            foreach (var has in Parse(SectionOf(program)))
                if (lowest.TryGetValue(has.Key, out int wanted) && has.Value < wanted) return has.Key;
            return null;
        }
    }
}
