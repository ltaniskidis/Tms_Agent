using System;
using System.IO;
using Tms.Agent.Core.Services;

namespace Tms.Agent.Tests
{
    public class AgentInstallHelperTests
    {
        [Fact]
        public void CopyAgentFilesForInstall_SingleFileSetup_CopiesOnlyExecutableAsTmsAgentWpf()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "TmsInstallTest_" + Guid.NewGuid().ToString("N"));
            string sourceDir = Path.Combine(tempRoot, "Desktop");
            string targetDir = Path.Combine(tempRoot, "ProgramFiles", "TmsAgent");
            Directory.CreateDirectory(sourceDir);

            try
            {
                string setupExe = Path.Combine(sourceDir, "TmsAgentSetup_v1.5.104.exe");
                string unrelatedFile = Path.Combine(sourceDir, "MyInvoices.xlsx");
                File.WriteAllText(setupExe, "fake-single-file-exe");
                File.WriteAllText(unrelatedFile, "should-not-be-copied");

                AgentInstallHelper.CopyAgentFilesForInstall(setupExe, targetDir);

                Assert.True(File.Exists(Path.Combine(targetDir, AgentInstallHelper.InstalledExeName)));
                Assert.False(File.Exists(Path.Combine(targetDir, "MyInvoices.xlsx")));
                Assert.False(File.Exists(Path.Combine(targetDir, "TmsAgentSetup_v1.5.104.exe")));
            }
            finally
            {
                if (Directory.Exists(tempRoot))
                {
                    Directory.Delete(tempRoot, recursive: true);
                }
            }
        }

        [Fact]
        public void CopyAgentFilesForInstall_MultiFileFolder_CopiesAllBinaries()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "TmsInstallMultiTest_" + Guid.NewGuid().ToString("N"));
            string sourceDir = Path.Combine(tempRoot, "AgentSetup");
            string targetDir = Path.Combine(tempRoot, "ProgramFiles", "TmsAgent");
            Directory.CreateDirectory(sourceDir);

            try
            {
                string exe = Path.Combine(sourceDir, "Tms.Agent.Wpf.exe");
                string coreDll = Path.Combine(sourceDir, "Tms.Agent.Core.dll");
                File.WriteAllText(exe, "exe-bytes");
                File.WriteAllText(coreDll, "core-dll-bytes");

                AgentInstallHelper.CopyAgentFilesForInstall(exe, targetDir);

                Assert.True(File.Exists(Path.Combine(targetDir, "Tms.Agent.Wpf.exe")));
                Assert.True(File.Exists(Path.Combine(targetDir, "Tms.Agent.Core.dll")));
            }
            finally
            {
                if (Directory.Exists(tempRoot))
                {
                    Directory.Delete(tempRoot, recursive: true);
                }
            }
        }
    }
}
