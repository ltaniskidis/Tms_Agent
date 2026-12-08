using System;
using System.IO;

namespace Tms.Agent.Core.Services
{
    /// <summary>
    /// Handles copying Agent binaries to the installation folder safely for both
    /// multi-file setup directories and standalone single-file setup executables.
    /// </summary>
    public static class AgentInstallHelper
    {
        public const string InstalledExeName = "Tms.Agent.Wpf.exe";

        public static bool IsSingleFileDeployment(string? sourceFolder)
        {
            if (string.IsNullOrWhiteSpace(sourceFolder))
            {
                return true;
            }

            return !File.Exists(Path.Combine(sourceFolder, "Tms.Agent.Core.dll"));
        }

        public static void CopyAgentFilesForInstall(string sourceExe, string targetFolder)
        {
            if (string.IsNullOrWhiteSpace(sourceExe))
            {
                throw new ArgumentException("Source executable path is required.", nameof(sourceExe));
            }

            if (string.IsNullOrWhiteSpace(targetFolder))
            {
                throw new ArgumentException("Target folder path is required.", nameof(targetFolder));
            }

            if (!Directory.Exists(targetFolder))
            {
                Directory.CreateDirectory(targetFolder);
            }

            string sourceFolder = Path.GetDirectoryName(sourceExe) ?? string.Empty;
            if (IsSingleFileDeployment(sourceFolder))
            {
                string targetExe = Path.Combine(targetFolder, InstalledExeName);
                File.Copy(sourceExe, targetExe, overwrite: true);
                return;
            }

            foreach (var file in Directory.GetFiles(sourceFolder))
            {
                try
                {
                    string destFile = Path.Combine(targetFolder, Path.GetFileName(file));
                    File.Copy(file, destFile, overwrite: true);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    if (ex is UnauthorizedAccessException)
                    {
                        throw;
                    }
                    System.Diagnostics.Debug.WriteLine($"Failed to copy file '{file}': {ex.Message}");
                }
            }
        }
    }
}
