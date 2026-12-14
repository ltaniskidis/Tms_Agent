using System;
using System.IO;
using System.Linq;
using System.ServiceProcess;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Tms.Agent.Core.Models;
using Tms.Agent.Core.Services;
using Tms.Shared.Models;

namespace Tms.Agent.Wpf
{
    public class TmsAgentService : ServiceBase
    {
        private readonly CancellationTokenSource _cts = new();
        private Task? _workerTask;

        public TmsAgentService()
        {
            ServiceName = "TmsAgent";
        }

        protected override void OnStart(string[] args)
        {
            _workerTask = Task.Run(() => RunServiceLoopAsync(_cts.Token));
        }

        protected override void OnStop()
        {
            _cts.Cancel();
            try
            {
                _workerTask?.Wait(5000);
            }
            catch
            {
                // Ignored
            }
        }

        private async Task RunServiceLoopAsync(CancellationToken cancellationToken)
        {
            var updateEngine = new UpdateEngine();
            var settingsManager = new SettingsManager();
            var profileManager = new ProfileManager();

            // Client ID logic: read or create a GUID for this installation
            var appDataPath = PathHelper.GetAgentDataFolder();
            var idFile = Path.Combine(appDataPath, "client_id.txt");
            string clientId;
            if (File.Exists(idFile))
            {
                clientId = File.ReadAllText(idFile).Trim();
            }
            else
            {
                clientId = Guid.NewGuid().ToString();
                File.WriteAllText(idFile, clientId);
            }

            string machineName = Environment.MachineName;

            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    // Reload settings and profiles at each tick to get latest changes from GUI
                    var settings = settingsManager.LoadSettings();
                    bool settingsNeedsInit = false;
                    if (string.IsNullOrEmpty(settings.ProductionServerUrl))
                    {
                        settings.ProductionServerUrl = "https://tmsagent.cdgr.dev";
                        settingsNeedsInit = true;
                    }
                    if (string.IsNullOrEmpty(settings.TestServerUrl))
                    {
                        settings.TestServerUrl = "http://home.dhsweb.gr:5007";
                        settingsNeedsInit = true;
                    }
                    if (string.IsNullOrEmpty(settings.SelectedEnvironment))
                    {
                        settings.SelectedEnvironment = "Production";
                        settingsNeedsInit = true;
                    }
                    string activeServerUrl = string.Equals(settings.SelectedEnvironment, "Test", StringComparison.OrdinalIgnoreCase)
                        ? (string.IsNullOrEmpty(settings.TestServerUrl) ? "http://home.dhsweb.gr:5007" : settings.TestServerUrl)
                        : (string.IsNullOrEmpty(settings.ProductionServerUrl) ? "https://tmsagent.cdgr.dev" : settings.ProductionServerUrl);

                    if (string.IsNullOrEmpty(settings.ServerUrl) || settings.ServerUrl == "http://localhost:5007" || settings.ServerUrl != activeServerUrl)
                    {
                        settings.ServerUrl = activeServerUrl;
                        settingsNeedsInit = true;
                    }

                    if (settingsNeedsInit)
                    {
                        settingsManager.SaveSettings(settings);
                    }

                    var profiles = profileManager.LoadProfiles();

                    string activeApiKey = string.Equals(settings.SelectedEnvironment, "Test", StringComparison.OrdinalIgnoreCase)
                        ? (string.IsNullOrEmpty(settings.TestApiKey) ? settings.ApiKey : settings.TestApiKey)
                        : (string.IsNullOrEmpty(settings.ProductionApiKey) ? settings.ApiKey : settings.ProductionApiKey);

                    if (!string.IsNullOrEmpty(activeApiKey) && !string.IsNullOrEmpty(activeServerUrl))
                    {
                        var response = await updateEngine.CheckForUpdatesAsync(
                            activeServerUrl,
                            clientId,
                            machineName,
                            settings.MachineRole,
                            Tms.Agent.Core.AgentVersionInfo.Version, // Bumped version
                            activeApiKey,
                            profiles,
                            settings.StartWithWindows,
                            false,
                            settings.SelectedEnvironment
                        );

                        if (response != null)
                        {
                            // 0. Handle Server URL Redirection from Server
                            bool settingsChanged = false;
                            
                            if (!string.IsNullOrEmpty(response.NewServerUrl) && response.NewServerUrl.Trim() != settings.ProductionServerUrl)
                            {
                                settings.ProductionServerUrl = response.NewServerUrl.Trim();
                                settingsChanged = true;
                            }
                            if (!string.IsNullOrEmpty(response.NewTestServerUrl) && response.NewTestServerUrl.Trim() != settings.TestServerUrl)
                            {
                                settings.TestServerUrl = response.NewTestServerUrl.Trim();
                                settingsChanged = true;
                            }
                            if (!string.IsNullOrEmpty(response.TargetEnvironment) && !string.Equals(response.TargetEnvironment, settings.SelectedEnvironment, StringComparison.OrdinalIgnoreCase))
                            {
                                settings.SelectedEnvironment = response.TargetEnvironment;
                                settingsChanged = true;
                            }
                            
                            if (!string.IsNullOrEmpty(response.NewProductionApiKey) && response.NewProductionApiKey.Trim() != settings.ProductionApiKey)
                            {
                                settings.ProductionApiKey = response.NewProductionApiKey.Trim();
                                settingsChanged = true;
                            }
                            if (!string.IsNullOrEmpty(response.NewTestApiKey) && response.NewTestApiKey.Trim() != settings.TestApiKey)
                            {
                                settings.TestApiKey = response.NewTestApiKey.Trim();
                                settingsChanged = true;
                            }
                            
                            string targetApiKey = string.Equals(settings.SelectedEnvironment, "Test", StringComparison.OrdinalIgnoreCase)
                                ? settings.TestApiKey
                                : settings.ProductionApiKey;

                            if (!string.IsNullOrEmpty(targetApiKey) && targetApiKey.Trim() != settings.ApiKey)
                            {
                                settings.ApiKey = targetApiKey.Trim();
                                settingsChanged = true;
                            }

                            string targetUrl = string.Equals(settings.SelectedEnvironment, "Test", StringComparison.OrdinalIgnoreCase) 
                                ? settings.TestServerUrl 
                                : settings.ProductionServerUrl;
                                
                            if (!string.IsNullOrEmpty(targetUrl) && targetUrl.TrimEnd('/') != settings.ServerUrl.TrimEnd('/'))
                            {
                                System.Diagnostics.Debug.WriteLine($"Service redirects active Server URL to {targetUrl}...");
                                settings.ServerUrl = targetUrl.Trim();
                                settingsChanged = true;
                            }

                            if (settingsChanged)
                            {
                                settingsManager.SaveSettings(settings);
                            }

                            // Check for Agent self-upgrade
                            if (!string.IsNullOrEmpty(response.CurrentSystemVersion) && response.CurrentSystemVersion != Tms.Agent.Core.AgentVersionInfo.Version && response.IsUpgradeAllowed && !string.IsNullOrEmpty(response.SystemBinaryUrl))
                            {
                                System.Diagnostics.Debug.WriteLine($"Service triggers self upgrade to version {response.CurrentSystemVersion}...");
                                await updateEngine.RunAgentSelfUpgradeAsync(activeServerUrl, response.SystemBinaryUrl, true, msg => System.Diagnostics.Debug.WriteLine(msg));
                                return;
                            }

                            // 1. Handle Configuration Sync Commands from Server
                            if (response.ConfigCommands != null && response.ConfigCommands.Any())
                            {
                                bool profilesChanged = false;
                                foreach (var cmd in response.ConfigCommands)
                                {
                                    if (cmd.CommandType == "SaveProfile")
                                    {
                                        var existing = profiles.FirstOrDefault(p => p.ProfileId == cmd.ProfileId);
                                        if (existing == null)
                                        {
                                             var newProfile = new LocalProfile
                                             {
                                                 ProfileId = cmd.ProfileId,
                                                 ProfileName = cmd.ProfileName,
                                                 Afm = cmd.Afm,
                                                 TargetFolder = cmd.TargetFolder,
                                                 TargetExeName = cmd.TargetExeName,
                                                 ConnectionString = cmd.ConnectionString,
                                                 ConnectionStringType = cmd.ConnectionStringType,
                                                 DbServer = cmd.DbServer,
                                                 DbName = cmd.DbName,
                                                 DbUser = cmd.DbUser,
                                                 DbPassword = cmd.DbPassword,
                                                 DbUseWindowsAuth = cmd.DbUseWindowsAuth,
                                                 ConfigFilePath = cmd.ConfigFilePath,
                                                 CurrentVersion = string.Equals(settings.MachineRole, "Client", StringComparison.OrdinalIgnoreCase) ? (cmd.CurrentProgramVersion ?? cmd.CurrentVersion ?? "0.0.0") : "0.0.0",
                                                 CurrentProgramVersion = string.Equals(settings.MachineRole, "Client", StringComparison.OrdinalIgnoreCase) ? (cmd.CurrentProgramVersion ?? cmd.CurrentVersion ?? "0.0.0") : "0.0.0",
                                                 CurrentDbVersion = string.Equals(settings.MachineRole, "Client", StringComparison.OrdinalIgnoreCase) ? (cmd.CurrentDbVersion ?? "0") : "0",
                                                 SerialNumber = cmd.SerialNumber,
                                                 ActiveUsersCount = cmd.ActiveUsersCount
                                             };

                                            profiles.Add(newProfile);
                                            profilesChanged = true;
                                        }
                                        else
                                        {
                                            existing.ProfileName = cmd.ProfileName;
                                            existing.Afm = cmd.Afm;
                                            existing.TargetFolder = cmd.TargetFolder;
                                            existing.TargetExeName = cmd.TargetExeName;
                                            existing.ConnectionString = cmd.ConnectionString;
                                            existing.ConnectionStringType = cmd.ConnectionStringType;
                                            existing.DbServer = cmd.DbServer;
                                            existing.DbName = cmd.DbName;
                                            existing.DbUser = cmd.DbUser;
                                            existing.DbPassword = cmd.DbPassword;
                                            existing.DbUseWindowsAuth = cmd.DbUseWindowsAuth;
                                            existing.ConfigFilePath = cmd.ConfigFilePath;
                                            
                                            existing.SerialNumber = cmd.SerialNumber;
                                            existing.ActiveUsersCount = cmd.ActiveUsersCount;

                                            if (string.Equals(settings.MachineRole, "Client", StringComparison.OrdinalIgnoreCase))
                                            {
                                                existing.CurrentVersion = cmd.CurrentProgramVersion ?? cmd.CurrentVersion ?? existing.CurrentVersion;
                                                existing.CurrentProgramVersion = cmd.CurrentProgramVersion ?? cmd.CurrentVersion ?? existing.CurrentProgramVersion;
                                                existing.CurrentDbVersion = cmd.CurrentDbVersion ?? existing.CurrentDbVersion;
                                            }

                                            profilesChanged = true;
                                        }
                                    }
                                    else if (cmd.CommandType == "DeleteProfile")
                                    {
                                        var existing = profiles.FirstOrDefault(p => p.ProfileId == cmd.ProfileId);
                                        if (existing != null)
                                        {
                                            profiles.Remove(existing);
                                            profilesChanged = true;
                                        }
                                    }
                                }

                                if (profilesChanged)
                                {
                                    profileManager.SaveProfiles(profiles);
                                }
                            }

                            // 2. Sync local users
                            if (response.LocalUsers != null)
                            {
                                try
                                {
                                    var usersFilePath = Path.Combine(appDataPath, "users.json");
                                    var json = JsonSerializer.Serialize(response.LocalUsers, new JsonSerializerOptions { WriteIndented = true });
                                    File.WriteAllText(usersFilePath, json);
                                }
                                catch
                                {
                                    // Ignored
                                }
                            }
                            
                            // 3. Sync StartWithWindows configuration down from server
                            if (response.StartWithWindows != settings.StartWithWindows)
                            {
                                settings.StartWithWindows = response.StartWithWindows;
                                settingsManager.SaveSettings(settings);
                                
                                // Apply the service install/uninstall change
                                ServiceControlHelper.ApplyStartWithWindows(response.StartWithWindows);
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    try
                    {
                        var logFolder = PathHelper.GetAgentDataFolder();
                        var logFile = Path.Combine(logFolder, "agent.log");
                        File.AppendAllText(logFile, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [ServiceError] {ex.Message}{Environment.NewLine}");
                    }
                    catch { }
                }

                // Poll every ~2 minutes with random jitter to prevent synchronized thundering-herd spikes
                try
                {
                    var jitterDelay = TimeSpan.FromSeconds(105 + Random.Shared.Next(0, 31));
                    await Task.Delay(jitterDelay, cancellationToken);
                }
                catch (TaskCanceledException)
                {
                    break;
                }
            }
        }
    }
}
