using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Noun
{
    // The per-user shortcut is the source of truth, independent of preferences.json.
    internal sealed class StartupShortcut
    {
        const string FileName = "PulseRun.lnk";
        const string Marker = "PULSE Desktop (sign-in)";
        readonly string folder, executable;

        public StartupShortcut() : this(Environment.GetFolderPath(Environment.SpecialFolder.Startup), Application.ExecutablePath) { }

        internal StartupShortcut(string folder, string executable)
        {
            this.folder = folder;
            this.executable = executable;
        }

        string Link => Path.Combine(folder, FileName);

        string Shortcut(string file, bool write)
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
            try
            {
                dynamic link = shell.CreateShortcut(file);
                try
                {
                    if (write)
                    {
                        link.TargetPath = executable;
                        link.WorkingDirectory = Path.GetDirectoryName(executable);
                        link.Description = Marker;
                        link.Arguments = "--startup";
                        link.Save();
                    }
                    if ((string)link.Description != Marker || (string)link.Arguments != "--startup")
                        throw new IOException(FileName);
                    return (string)link.TargetPath;
                }
                finally { Marshal.ReleaseComObject(link); }
            }
            finally { Marshal.ReleaseComObject(shell); }
        }

        public bool Registered => !string.IsNullOrWhiteSpace(folder) && File.Exists(Link);
        public bool Enabled => Registered && string.Equals(Shortcut(Link, false), executable, StringComparison.OrdinalIgnoreCase);

        public void Set(bool enabled)
        {
            if (string.IsNullOrWhiteSpace(folder)) throw new DirectoryNotFoundException();
            if (Enabled == enabled) return;
            if (!enabled)
            {
                File.Delete(Link);
                return;
            }
            Directory.CreateDirectory(folder);
            string temp = Path.Combine(folder, "PULSE-" + Guid.NewGuid().ToString("N") + ".lnk");
            try
            {
                Shortcut(temp, true);
                if (!string.Equals(Shortcut(temp, false), executable, StringComparison.OrdinalIgnoreCase))
                    throw new IOException(FileName);
                if (File.Exists(Link)) File.Replace(temp, Link, null);
                else File.Move(temp, Link);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
}
