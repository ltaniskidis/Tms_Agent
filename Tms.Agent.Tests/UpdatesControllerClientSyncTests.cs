using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Tms.CentralManagement.Controllers;
using Tms.CentralManagement.Data;
using Tms.CentralManagement.Services;
using Tms.Shared.Models;
using Xunit;

namespace Tms.Agent.Tests
{
    public class UpdatesControllerClientSyncTests : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly CentralDbContext _context;
        private readonly UpdatesController _controller;

        public UpdatesControllerClientSyncTests()
        {
            _connection = new SqliteConnection("Data Source=:memory:");
            _connection.Open();

            var options = new DbContextOptionsBuilder<CentralDbContext>()
                .UseSqlite(_connection)
                .Options;

            _context = new CentralDbContext(options);
            _context.Database.EnsureCreated();

            var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
            _controller = new UpdatesController(
                _context,
                config,
                NullLogger<UpdatesController>.Instance,
                new ServerUrlValidator(NullLogger<ServerUrlValidator>.Instance));
        }

        public void Dispose()
        {
            _context.Dispose();
            _connection.Dispose();
        }

        private async Task<(Customer customer, ClientMachine clientMachine)> SeedCustomerWithVersionAsync(
            bool includeScripts = true,
            string oldServerDbVersion = "2345",
            string? activeServerDbVersion = null,
            bool oldServerPendingDelete = false,
            bool clientAuthorizedForUpdate = false,
            string clientCurrentProgVersion = "2026.7.2",
            string clientCurrentDbVersion = "2343")
        {
            var customer = new Customer { Name = "ΔΑΣ ΜΕΤΑΦΟΡΙΚΗ" };
            _context.Customers.Add(customer);
            await _context.SaveChangesAsync();

            var oldServer = new ClientMachine
            {
                CustomerId = customer.Id,
                MachineName = "DAS",
                MachineRole = "Both",
                ApiKey = "key-old-server",
                IsUpgradeEnabled = true,
                LastCommunicationTime = DateTime.UtcNow.AddDays(-20),
                Profiles = new List<ClientProfile>
                {
                    new ClientProfile
                    {
                        ProfileId = "das",
                        ProfileName = "ΔΑΣ ΟΕ",
                        Afm = "123456789",
                        DbName = "DAS_DB",
                        LastUpdatedVersion = "2026.7.2",
                        LastUpdatedProgramVersion = "2026.7.2",
                        LastUpdatedDbVersion = oldServerDbVersion,
                        LastUpdateStatus = "Success",
                        IsPendingDelete = oldServerPendingDelete,
                        LastUpdatedTime = DateTime.UtcNow.AddDays(-20)
                    }
                }
            };
            _context.Clients.Add(oldServer);

            if (activeServerDbVersion != null)
            {
                var activeServer = new ClientMachine
                {
                    CustomerId = customer.Id,
                    MachineName = "STATHOPOULOS-PC",
                    MachineRole = "Both",
                    ApiKey = "key-active-server",
                    IsUpgradeEnabled = true,
                    LastCommunicationTime = DateTime.UtcNow,
                    Profiles = new List<ClientProfile>
                    {
                        new ClientProfile
                        {
                            ProfileId = "das",
                            ProfileName = "ΔΑΣ ΟΕ",
                            Afm = "123456789",
                            DbName = "DAS_DB",
                            LastUpdatedVersion = "2026.12.05",
                            LastUpdatedProgramVersion = "2026.12.05",
                            LastUpdatedDbVersion = activeServerDbVersion,
                            LastUpdateStatus = "Success",
                            LastUpdatedTime = DateTime.UtcNow
                        }
                    }
                };
                _context.Clients.Add(activeServer);
            }

            var clientMachine = new ClientMachine
            {
                CustomerId = customer.Id,
                MachineName = "PC9-PC",
                MachineRole = "Client",
                ApiKey = "key-client-1",
                IsUpgradeEnabled = true,
                Profiles = new List<ClientProfile>
                {
                    new ClientProfile
                    {
                        ProfileId = "das",
                        ProfileName = "ΔΑΣ ΟΕ",
                        Afm = "123456789",
                        DbName = "DAS_DB",
                        LastUpdatedVersion = clientCurrentProgVersion,
                        LastUpdatedProgramVersion = clientCurrentProgVersion,
                        LastUpdatedDbVersion = clientCurrentDbVersion,
                        LastUpdateStatus = "Success",
                        IsAuthorizedForUpdate = clientAuthorizedForUpdate,
                        LastUpdatedTime = DateTime.UtcNow.AddDays(-10)
                    }
                }
            };
            _context.Clients.Add(clientMachine);

            var version = new VersionInfo
            {
                VersionNumber = "2026.12.05",
                TargetType = "Program",
                IsActive = true,
                BinaryFileUrl = "/packages/app_2026.12.05.zip",
                ReleaseDate = DateTime.UtcNow,
                Description = "Νέα έκδοση ERP"
            };
            if (includeScripts)
            {
                version.Scripts.Add(new SqlScript
                {
                    ScriptName = "UPDATE_VERSION_2026_01_01.sql",
                    SequenceOrder = 1,
                    ScriptContent = @"
---NEW SCRIPT 2364
INSERT INTO SQL_HISTORY_UPDATE_SCRIPTS (LAST_SCRIPT_NUMBER) VALUES ('2364');
---END SCRIPT 2364
---NEW SCRIPT 2365
---END SCRIPT 2365
"
                });
            }
            _context.Versions.Add(version);
            await _context.SaveChangesAsync();

            return (customer, clientMachine);
        }

        private async Task<UpdateCheckResponse> InvokeCheckAsync(ClientMachine clientMachine, string progVer = "2026.7.2", string dbVer = "2343", string profileId = "das", string agentVersion = "1.5.101")
        {
            var result = await _controller.CheckForUpdates(new UpdateCheckRequest
            {
                ApiKey = clientMachine.ApiKey,
                ClientId = "guid-1",
                MachineName = clientMachine.MachineName,
                MachineRole = clientMachine.MachineRole,
                AgentVersion = agentVersion,
                Profiles = new List<LocalProfileDto>
                {
                    new LocalProfileDto
                    {
                        ProfileId = profileId,
                        ProfileName = "ΔΑΣ ΟΕ",
                        Afm = "123456789",
                        DbName = "DAS_DB",
                        CurrentVersion = progVer,
                        CurrentProgramVersion = progVer,
                        CurrentDbVersion = dbVer
                    }
                }
            });

            var ok = Assert.IsType<OkObjectResult>(result.Result);
            return Assert.IsType<UpdateCheckResponse>(ok.Value);
        }

        [Fact]
        public async Task Client_BeforeServerUpgrade_ReceivesVisibleUpdateWithIsWaitingForDb()
        {
            var (_, clientMachine) = await SeedCustomerWithVersionAsync(
                includeScripts: true,
                oldServerDbVersion: "2345",
                activeServerDbVersion: null);

            var response = await InvokeCheckAsync(clientMachine);

            Assert.True(response.HasUpdates);
            var update = Assert.Single(response.Updates);
            Assert.Equal("2026.12.05", update.NewVersion.VersionNumber);
            Assert.True(update.IsWaitingForDb);
            Assert.False(update.IsAuthorizedByAdmin);
        }

        [Fact]
        public async Task Client_WhenInactiveOldServerIsStaleButActiveServerUpgraded_UnlocksUpdate()
        {
            var (_, clientMachine) = await SeedCustomerWithVersionAsync(
                includeScripts: true,
                oldServerDbVersion: "2345",
                activeServerDbVersion: "2364");

            var response = await InvokeCheckAsync(clientMachine);

            Assert.True(response.HasUpdates);
            var update = Assert.Single(response.Updates);
            Assert.Equal("2026.12.05", update.NewVersion.VersionNumber);
            Assert.False(update.IsWaitingForDb);
            Assert.True(update.IsAuthorizedByAdmin);
        }

        [Fact]
        public async Task Client_WhenServerHasHigherScriptNumberThanPackage_UnlocksUpdate()
        {
            var (_, clientMachine) = await SeedCustomerWithVersionAsync(
                includeScripts: true,
                oldServerDbVersion: "2345",
                activeServerDbVersion: "2365");

            var response = await InvokeCheckAsync(clientMachine);

            Assert.True(response.HasUpdates);
            var update = Assert.Single(response.Updates);
            Assert.False(update.IsWaitingForDb);
            Assert.True(update.IsAuthorizedByAdmin);
        }

        [Fact]
        public async Task Client_WithPushEnabledBeforeDbUpgrade_StillWaitsForDb()
        {
            var (_, clientMachine) = await SeedCustomerWithVersionAsync(
                includeScripts: true,
                oldServerDbVersion: "2345",
                activeServerDbVersion: null,
                clientAuthorizedForUpdate: true);

            var response = await InvokeCheckAsync(clientMachine);

            Assert.True(response.HasUpdates);
            var update = Assert.Single(response.Updates);
            Assert.True(update.IsWaitingForDb);
            Assert.False(update.IsAuthorizedByAdmin);
        }

        [Fact]
        public async Task Client_WhenVersionHasNoSqlScripts_UnlocksImmediately()
        {
            var (_, clientMachine) = await SeedCustomerWithVersionAsync(
                includeScripts: false,
                oldServerDbVersion: "2345",
                activeServerDbVersion: null);

            var response = await InvokeCheckAsync(clientMachine);

            Assert.True(response.HasUpdates);
            var update = Assert.Single(response.Updates);
            Assert.False(update.IsWaitingForDb);
            Assert.True(update.IsAuthorizedByAdmin);
        }

        [Fact]
        public async Task Client_NeverReceivesSqlScriptsInCheckForUpdatesPayload()
        {
            var (_, clientMachine) = await SeedCustomerWithVersionAsync(
                includeScripts: true,
                oldServerDbVersion: "2345",
                activeServerDbVersion: "2364");

            var response = await InvokeCheckAsync(clientMachine, agentVersion: "1.5.105");

            Assert.True(response.HasUpdates);
            var update = Assert.Single(response.Updates);
            Assert.Empty(update.NewVersion.Scripts);
        }

        [Fact]
        public async Task ServerAgent105_ReceivesScriptFileUrlWithoutInlineScriptContent()
        {
            var (customer, _) = await SeedCustomerWithVersionAsync(
                includeScripts: true,
                oldServerDbVersion: "2345",
                activeServerDbVersion: null);

            var serverMachine = _context.Clients.First(c => c.CustomerId == customer.Id && c.MachineRole == "Both");
            var response = await InvokeCheckAsync(serverMachine, progVer: "2026.7.2", dbVer: "2343", agentVersion: "1.5.105");

            Assert.True(response.HasUpdates);
            var update = Assert.Single(response.Updates);
            var script = Assert.Single(update.NewVersion.Scripts);
            Assert.Equal(string.Empty, script.ScriptContent);
            Assert.False(string.IsNullOrWhiteSpace(script.ScriptFileUrl));
        }

        [Fact]
        public async Task ServerLegacyAgent_WithPendingSystemUpgrade_DoesNotReceiveInlineScriptContent()
        {
            _context.Versions.Add(new VersionInfo
            {
                VersionNumber = "1.5.105",
                TargetType = "System",
                IsCurrent = true,
                IsActive = true,
                BinaryFileUrl = "/packages/app_1.5.105.zip"
            });
            await _context.SaveChangesAsync();

            var (customer, _) = await SeedCustomerWithVersionAsync(
                includeScripts: true,
                oldServerDbVersion: "2345",
                activeServerDbVersion: null);

            var serverMachine = _context.Clients.First(c => c.CustomerId == customer.Id && c.MachineRole == "Both");
            var response = await InvokeCheckAsync(serverMachine, progVer: "2026.7.2", dbVer: "2343", agentVersion: "1.5.101");

            Assert.Equal("1.5.105", response.CurrentSystemVersion);
            Assert.Equal("/packages/app_1.5.105.zip", response.SystemBinaryUrl);
            var update = Assert.Single(response.Updates);
            var script = Assert.Single(update.NewVersion.Scripts);
            Assert.Equal(string.Empty, script.ScriptContent);
            Assert.False(string.IsNullOrWhiteSpace(script.ScriptFileUrl));
        }

        [Fact]
        public async Task ServerLegacyAgent_WithoutPendingSystemUpgrade_ReceivesInlineScriptContent()
        {
            var (customer, _) = await SeedCustomerWithVersionAsync(
                includeScripts: true,
                oldServerDbVersion: "2345",
                activeServerDbVersion: null);

            var serverMachine = _context.Clients.First(c => c.CustomerId == customer.Id && c.MachineRole == "Both");
            var response = await InvokeCheckAsync(serverMachine, progVer: "2026.7.2", dbVer: "2343", agentVersion: "1.5.101");

            var update = Assert.Single(response.Updates);
            var script = Assert.Single(update.NewVersion.Scripts);
            Assert.Contains("NEW SCRIPT 2364", script.ScriptContent);
        }

        [Fact]
        public async Task DownloadScript_And_GetMonitoredDatabases_WorkCorrectly()
        {
            var (customer, _) = await SeedCustomerWithVersionAsync(
                includeScripts: true,
                oldServerDbVersion: "2345",
                activeServerDbVersion: null);

            var serverMachine = _context.Clients.First(c => c.CustomerId == customer.Id && c.MachineRole == "Both");
            serverMachine.Databases.Add(new ClientDatabase { DatabaseName = "DAS_DB", IsMonitored = true });
            serverMachine.Databases.Add(new ClientDatabase { DatabaseName = "IGNORED_DB", IsMonitored = false });
            await _context.SaveChangesAsync();

            var scriptId = _context.SqlScripts.Select(s => s.Id).First();
            var downloadResult = await _controller.DownloadScript(scriptId);
            var contentResult = Assert.IsAssignableFrom<IActionResult>(downloadResult);
            if (contentResult is ContentResult cr)
            {
                Assert.Contains("NEW SCRIPT 2364", cr.Content);
            }
            else
            {
                var physical = Assert.IsType<PhysicalFileResult>(contentResult);
                Assert.True(System.IO.File.Exists(physical.FileName));
            }

            var monitoredResult = await _controller.GetMonitoredDatabases(serverMachine.ApiKey);
            var ok = Assert.IsType<OkObjectResult>(monitoredResult);
            var dbs = Assert.IsAssignableFrom<IEnumerable<string>>(ok.Value);
            Assert.Single(dbs, "DAS_DB");
        }

        [Fact]
        public void ScriptStorageService_ExtractLastScriptIdentifier_IgnoresTrailingEmptyBlock()
        {
            const string sql = @"
---NEW SCRIPT 2364
INSERT INTO SQL_HISTORY_UPDATE_SCRIPTS (LAST_SCRIPT_NUMBER) VALUES ('2364');
---END SCRIPT 2364
---NEW SCRIPT 2365
---END SCRIPT 2365
";
            var ident = ScriptStorageService.ExtractLastScriptIdentifier("UPDATE.sql", sql);
            Assert.Equal("2364", ident);
        }

        [Fact]
        public async Task ServerMachine_WithUpdatedProgramVersion_ButPendingDbScriptNumber_ReceivesPendingScripts()
        {
            var (customer, _) = await SeedCustomerWithVersionAsync(
                includeScripts: true,
                oldServerDbVersion: "2364",
                activeServerDbVersion: null);

            var serverMachine = _context.Clients.First(c => c.CustomerId == customer.Id && c.MachineRole == "Both");
            var profile = serverMachine.Profiles.First();
            profile.LastUpdatedVersion = "2026.12.05";
            profile.LastUpdatedProgramVersion = "2026.12.05";
            profile.LastUpdatedDbVersion = "2364";
            profile.LastUpdateStatus = "Success";
            profile.IsAuthorizedForUpdate = false;
            await _context.SaveChangesAsync();

            // Client reports Program already at 2026.12.05 (matching latest version), while DB script is at 2364 (< 2365/2364)
            // Seed a newer version 2026.12.13 with script 2366 and simulate program already bumped to 2026.12.13
            var v2 = new VersionInfo
            {
                VersionNumber = "2026.12.13",
                TargetType = "Program",
                IsActive = true,
                BinaryFileUrl = string.Empty,
                ReleaseDate = DateTime.UtcNow
            };
            v2.Scripts.Add(new SqlScript
            {
                ScriptName = "UPDATE_2026_12_13.sql",
                SequenceOrder = 1,
                LastScriptIdentifier = "2366",
                ScriptContent = "---NEW SCRIPT 2366\nSELECT 1;\n---END SCRIPT 2366\n"
            });
            _context.Versions.Add(v2);
            profile.LastUpdatedVersion = "2026.12.13";
            profile.LastUpdatedProgramVersion = "2026.12.13";
            await _context.SaveChangesAsync();

            var response = await InvokeCheckAsync(
                serverMachine,
                progVer: "2026.12.13",
                dbVer: "2364",
                agentVersion: "1.5.106");

            Assert.True(response.HasUpdates);
            var update = Assert.Single(response.Updates);
            var script = Assert.Single(update.NewVersion.Scripts);
            Assert.Equal("UPDATE_2026_12_13.sql", script.ScriptName);
            Assert.Equal(string.Empty, update.NewVersion.BinaryFileUrl);
        }
    }
}
