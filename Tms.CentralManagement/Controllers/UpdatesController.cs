using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Tms.CentralManagement.Data;
using Tms.Shared.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.AspNetCore.Http;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.AspNetCore.Hosting;
using Tms.CentralManagement.Services;

namespace Tms.CentralManagement.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class UpdatesController : ControllerBase
    {
        private readonly CentralDbContext _context;
        private readonly IConfiguration _configuration;
        private readonly ILogger<UpdatesController> _logger;
        private readonly IServerUrlValidator _urlValidator;
        private readonly VersionMetadataCache _metadataCache;
        private readonly IWebHostEnvironment? _env;

        public UpdatesController(
            CentralDbContext context,
            IConfiguration configuration,
            ILogger<UpdatesController> logger,
            IServerUrlValidator urlValidator,
            VersionMetadataCache? metadataCache = null,
            IWebHostEnvironment? env = null)
        {
            _context = context;
            _configuration = configuration;
            _logger = logger;
            _urlValidator = urlValidator;
            _metadataCache = metadataCache ?? new VersionMetadataCache(new MemoryCache(new MemoryCacheOptions()));
            _env = env;
        }

        // 0. Health / Connectivity Ping endpoint
        [HttpGet("ping")]
        public async Task<IActionResult> Ping()
        {
            var sys = await _metadataCache.GetCurrentSystemVersionAsync(_context);
            var ver = sys.VersionNumber ?? "1.5.0";

            return Ok(new
            {
                status = "ok",
                service = "Tms.CentralManagement",
                version = ver,
                timestamp = DateTime.UtcNow
            });
        }

        // Lightweight endpoint to check monitored database names without pulling update payloads
        [HttpGet("monitored-dbs")]
        public async Task<IActionResult> GetMonitoredDatabases([FromQuery] string apiKey)
        {
            if (string.IsNullOrEmpty(apiKey))
            {
                return Unauthorized("API Key is required.");
            }

            var client = await _context.Clients
                .AsNoTracking()
                .Where(c => c.ApiKey == apiKey || (c.TestApiKey != null && c.TestApiKey == apiKey))
                .Select(c => new { c.Id })
                .FirstOrDefaultAsync();

            if (client == null)
            {
                return Unauthorized("Invalid API Key.");
            }

            var monitored = await _context.ClientDatabases
                .AsNoTracking()
                .Where(d => d.ClientMachineId == client.Id && d.IsMonitored && d.DatabaseName != null)
                .Select(d => d.DatabaseName!)
                .ToListAsync();

            return Ok(monitored);
        }

        // Streaming script download endpoint (serves static file from disk when available, fallback to DB once)
        [HttpGet("scripts/{id:int}")]
        public async Task<IActionResult> DownloadScript(int id)
        {
            var scriptMeta = await _context.SqlScripts
                .AsNoTracking()
                .Where(s => s.Id == id)
                .Select(s => new { s.Id, s.ScriptName })
                .FirstOrDefaultAsync();

            if (scriptMeta == null)
            {
                return NotFound();
            }

            var physicalPath = ScriptStorageService.TryGetExistingPhysicalPath(scriptMeta.Id, scriptMeta.ScriptName, _env);
            if (physicalPath != null)
            {
                return PhysicalFile(physicalPath, "text/plain; charset=utf-8");
            }

            var content = await _context.SqlScripts
                .AsNoTracking()
                .Where(s => s.Id == id)
                .Select(s => s.ScriptContent)
                .FirstOrDefaultAsync();

            if (content == null)
            {
                return NotFound();
            }

            try
            {
                ScriptStorageService.EnsureScriptFileOnDisk(scriptMeta.Id, scriptMeta.ScriptName, content, _env);
                var createdPath = ScriptStorageService.TryGetExistingPhysicalPath(scriptMeta.Id, scriptMeta.ScriptName, _env);
                if (createdPath != null)
                {
                    return PhysicalFile(createdPath, "text/plain; charset=utf-8");
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not persist script {ScriptId} to disk; streaming from DB.", id);
            }

            return Content(content, "text/plain", Encoding.UTF8);
        }

        // Live URL validation endpoint
        [HttpGet("validate-url")]
        public async Task<IActionResult> ValidateUrl([FromQuery] string? url)
        {
            var result = await _urlValidator.ValidateAsync(url, allowEmpty: false);
            return Ok(result);
        }

        // 1. Check for updates from Agents
        [HttpPost("check")]
        public async Task<ActionResult<UpdateCheckResponse>> CheckForUpdates([FromBody] UpdateCheckRequest request)
        {
            if (string.IsNullOrEmpty(request.ApiKey))
            {
                return Unauthorized("API Key is required.");
            }

            // Register / Update Client Machine in DB by ApiKey
            var client = await _context.Clients
                .Include(c => c.Profiles)
                .Include(c => c.Databases)
                .Include(c => c.LocalUsers)
                .Include(c => c.Permissions)
                .FirstOrDefaultAsync(c => c.ApiKey == request.ApiKey || (c.TestApiKey != null && c.TestApiKey == request.ApiKey));

            if (client == null)
            {
                return Unauthorized("Invalid API Key.");
            }

            // Pair/Sync details
            client.ClientGuid = request.ClientId;
            client.MachineName = request.MachineName;
            client.MachineRole = request.MachineRole;
            
            client.LastCommunicationTime = DateTime.UtcNow;
            if (client.LastAgentUpgradeTime == null || client.AgentVersion != request.AgentVersion)
            {
                client.LastAgentUpgradeTime = DateTime.UtcNow;
            }
            client.AgentVersion = request.AgentVersion ?? "1.0.0";
            
            if (string.Equals(request.SelectedEnvironment, "Test", StringComparison.OrdinalIgnoreCase))
            {
                client.TestServerUrl = request.ServerUrl;
            }
            else
            {
                client.ServerUrl = request.ServerUrl;
            }

            if (string.IsNullOrEmpty(client.SelectedEnvironment))
            {
                client.SelectedEnvironment = request.SelectedEnvironment ?? "Production";
            }

            bool isClient = string.Equals(request.MachineRole, "Client", StringComparison.OrdinalIgnoreCase);

            if (request.ForceSyncStartWithWindows)
            {
                client.StartWithWindows = request.StartWithWindows;
            }

            // Sync discovered databases
            if (request.DiscoveredDatabases != null)
            {
                foreach (var discDb in request.DiscoveredDatabases)
                {
                    var existingDb = client.Databases.FirstOrDefault(d => 
                        d.InstanceName == discDb.InstanceName && 
                        d.DatabaseName == discDb.DatabaseName);

                    if (existingDb == null)
                    {
                        bool isUsedByProfile = request.Profiles != null && request.Profiles.Any(p => 
                            string.Equals(p.DbName, discDb.DatabaseName, StringComparison.OrdinalIgnoreCase));

                        existingDb = new ClientDatabase
                        {
                            InstanceName = discDb.InstanceName,
                            DatabaseName = discDb.DatabaseName,
                            ConnectionString = discDb.ConnectionString,
                            IsMonitored = isUsedByProfile,
                            LastUpdatedVersion = "", // Satisfy SQLite NOT NULL constraint
                            LastUpdateStatus = "",  // Satisfy SQLite NOT NULL constraint
                            LastUpdatedTime = DateTime.UtcNow // Satisfy SQLite NOT NULL constraint if any
                        };
                        client.Databases.Add(existingDb);
                    }
                    else
                    {
                        existingDb.ConnectionString = discDb.ConnectionString;
                    }
                }
            }

            var response = new UpdateCheckResponse();
            response.IsUpgradeAllowed = client.IsUpgradeEnabled;
            response.StartWithWindows = client.StartWithWindows;

            var currentSystemVersionObj = await _metadataCache.GetCurrentSystemVersionAsync(_context);
            response.CurrentSystemVersion = currentSystemVersionObj.VersionNumber;
            response.SystemBinaryUrl = currentSystemVersionObj.BinaryFileUrl;

            // Sync users
            response.LocalUsers = client.LocalUsers.Select(u => new AgentUserDto
            {
                Username = u.Username,
                Password = u.Password,
                Role = u.Role
            }).ToList();

            // Inject console users that have Scope 'Agent' or 'Both'
            var consoleSyncedUsers = await _metadataCache.GetAgentConsoleUsersAsync(_context);

            foreach (var cu in consoleSyncedUsers)
            {
                var existing = response.LocalUsers.FirstOrDefault(u => u.Username.Equals(cu.Username, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    existing.Password = cu.Password;
                    existing.Role = cu.Role;
                }
                else
                {
                    response.LocalUsers.Add(new AgentUserDto
                    {
                        Username = cu.Username,
                        Password = cu.Password,
                        Role = cu.Role
                    });
                }
            }

            // Sync permissions
            if (client.Permissions != null)
            {
                response.Permissions = new AgentPermissionsDto
                {
                    CanOperatorViewLogs = client.Permissions.CanOperatorViewLogs,
                    CanOperatorRunUpdates = client.Permissions.CanOperatorRunUpdates
                };
            }
            else
            {
                response.Permissions = new AgentPermissionsDto
                {
                    CanOperatorViewLogs = true,
                    CanOperatorRunUpdates = false
                };
            }

            response.MonitoredDatabaseNames = new List<string>();

            var allActiveVersions = await _metadataCache.GetActiveProgramVersionsAsync(_context);
            var latestUpdate = allActiveVersions.FirstOrDefault();
            var latestProgramVersionObj = allActiveVersions.FirstOrDefault(v => !string.IsNullOrEmpty(v.BinaryFileUrl));

            List<ServerProfileCandidate>? customerServerProfiles = null;
            if (isClient && client.CustomerId != null)
            {
                customerServerProfiles = await LoadCustomerServerProfilesAsync(client.CustomerId.Value);
            }

            bool supportsScriptUrl = Version.TryParse(request.AgentVersion, out var parsedReqAgentVer) &&
                                     parsedReqAgentVer >= new Version(1, 5, 105);
            bool hasPendingAgentSelfUpgrade = !string.IsNullOrEmpty(response.SystemBinaryUrl) &&
                                              !string.Equals(response.CurrentSystemVersion, request.AgentVersion, StringComparison.OrdinalIgnoreCase);

            var requestedProfiles = request.Profiles ?? new List<LocalProfileDto>();
            var pendingInlineScriptRequests = new List<(ProfileUpdateDto UpdateDto, List<CachedScriptMeta> Scripts)>();

            // 1. Process client reported profiles
            foreach (var localProfile in requestedProfiles)
            {
                var dbProfile = client.Profiles.FirstOrDefault(p => p.ProfileId == localProfile.ProfileId);
                
                string dbVerStr = dbProfile?.LastUpdatedDbVersion ?? "0";
                if (isClient && customerServerProfiles != null)
                {
                    var serverProfile = ResolveBestServerProfile(customerServerProfiles, localProfile);
                    if (serverProfile != null && !string.IsNullOrEmpty(serverProfile.LastUpdatedDbVersion))
                    {
                        dbVerStr = serverProfile.LastUpdatedDbVersion;
                    }
                }

                if (dbProfile == null)
                {
                    // Registration
                    dbProfile = new ClientProfile
                    {
                        ProfileId = localProfile.ProfileId,
                        ProfileName = localProfile.ProfileName,
                        Afm = localProfile.Afm,
                        SerialNumber = localProfile.SerialNumber,
                        ActiveUsersCount = localProfile.ActiveUsersCount,
                        LastUpdatedVersion = localProfile.CurrentVersion,
                        LastUpdatedProgramVersion = localProfile.CurrentProgramVersion ?? localProfile.CurrentVersion,
                        LastUpdatedDbVersion = isClient ? dbVerStr : (localProfile.CurrentDbVersion ?? localProfile.CurrentVersion),
                        LastUpdateStatus = "Registered",
                        LastUpdatedTime = DateTime.UtcNow,
                        TargetFolder = localProfile.TargetFolder ?? string.Empty,
                        TargetExeName = localProfile.TargetExeName ?? "TIMOLOGISI.exe",
                        ConnectionString = localProfile.ConnectionString ?? string.Empty,
                        ConnectionStringType = localProfile.ConnectionStringType ?? "Direct",
                        DbServer = localProfile.DbServer ?? string.Empty,
                        DbName = localProfile.DbName ?? string.Empty,
                        DbUser = localProfile.DbUser ?? string.Empty,
                        DbPassword = localProfile.DbPassword ?? string.Empty,
                        DbUseWindowsAuth = localProfile.DbUseWindowsAuth,
                        ConfigFilePath = localProfile.ConfigFilePath ?? string.Empty
                    };
                    client.Profiles.Add(dbProfile);
                }
                else
                {
                    // Clean up profile from server if it is marked as pending delete and client has deleted it (or we delete it now)
                    if (dbProfile.IsPendingDelete)
                    {
                        response.ConfigCommands.Add(new ProfileConfigCommandDto
                        {
                            CommandType = "DeleteProfile",
                            ProfileId = dbProfile.ProfileId
                        });
                        continue;
                    }

                    // Check if server config is different. If so, push to client.
                    bool versionNeedsSync = isClient
                        ? IsNewerVersion(dbVerStr, localProfile.CurrentDbVersion ?? localProfile.CurrentVersion)
                        : IsNewerVersion(dbProfile.LastUpdatedProgramVersion, localProfile.CurrentProgramVersion ?? localProfile.CurrentVersion);

                    bool needsSync = dbProfile.ProfileName != localProfile.ProfileName ||
                                     dbProfile.Afm != localProfile.Afm ||
                                     dbProfile.SerialNumber != localProfile.SerialNumber ||
                                     dbProfile.ActiveUsersCount != localProfile.ActiveUsersCount ||
                                     dbProfile.TargetFolder != localProfile.TargetFolder ||
                                     dbProfile.TargetExeName != localProfile.TargetExeName ||
                                     dbProfile.ConnectionString != localProfile.ConnectionString ||
                                     dbProfile.ConnectionStringType != localProfile.ConnectionStringType ||
                                     dbProfile.DbServer != localProfile.DbServer ||
                                     dbProfile.DbName != localProfile.DbName ||
                                     dbProfile.DbUser != localProfile.DbUser ||
                                     dbProfile.DbPassword != localProfile.DbPassword ||
                                     dbProfile.DbUseWindowsAuth != localProfile.DbUseWindowsAuth ||
                                     dbProfile.ConfigFilePath != localProfile.ConfigFilePath ||
                                     versionNeedsSync;

                    if (needsSync)
                    {
                        if (isClient && !string.IsNullOrEmpty(dbVerStr))
                        {
                            dbProfile.LastUpdatedDbVersion = dbVerStr;
                        }

                        response.ConfigCommands.Add(new ProfileConfigCommandDto
                        {
                            CommandType = "SaveProfile",
                            ProfileId = dbProfile.ProfileId,
                            ProfileName = dbProfile.ProfileName,
                            Afm = dbProfile.Afm,
                            TargetFolder = dbProfile.TargetFolder,
                            TargetExeName = dbProfile.TargetExeName,
                            ConnectionString = dbProfile.ConnectionString,
                            ConnectionStringType = dbProfile.ConnectionStringType,
                            DbServer = dbProfile.DbServer,
                            DbName = dbProfile.DbName,
                            DbUser = dbProfile.DbUser,
                            DbPassword = dbProfile.DbPassword,
                            DbUseWindowsAuth = dbProfile.DbUseWindowsAuth,
                            ConfigFilePath = dbProfile.ConfigFilePath,
                            CurrentVersion = isClient ? (localProfile.CurrentProgramVersion ?? localProfile.CurrentVersion) : dbProfile.LastUpdatedVersion,
                            CurrentProgramVersion = isClient ? (localProfile.CurrentProgramVersion ?? localProfile.CurrentVersion) : dbProfile.LastUpdatedProgramVersion,
                            CurrentDbVersion = isClient ? dbVerStr : dbProfile.LastUpdatedDbVersion,
                            SerialNumber = dbProfile.SerialNumber,
                            ActiveUsersCount = dbProfile.ActiveUsersCount
                        });
                    }
                    else
                    {
                        if (IsNewerVersion(localProfile.CurrentVersion, dbProfile.LastUpdatedVersion))
                        {
                            dbProfile.LastUpdatedVersion = localProfile.CurrentVersion;
                        }
                        if (IsNewerVersion(localProfile.CurrentProgramVersion ?? localProfile.CurrentVersion, dbProfile.LastUpdatedProgramVersion))
                        {
                            dbProfile.LastUpdatedProgramVersion = localProfile.CurrentProgramVersion ?? localProfile.CurrentVersion;
                        }
                        if (isClient)
                        {
                            dbProfile.LastUpdatedDbVersion = dbVerStr;
                        }
                        else if (IsNewerVersion(localProfile.CurrentDbVersion ?? localProfile.CurrentVersion, dbProfile.LastUpdatedDbVersion))
                        {
                            dbProfile.LastUpdatedDbVersion = localProfile.CurrentDbVersion ?? localProfile.CurrentVersion;
                        }
                    }
                }



                // Check for updates (only if upgrade is enabled)
                if (client.IsUpgradeEnabled)
                {
                    if (!Version.TryParse(localProfile.CurrentProgramVersion, out var currentProgVer))
                    {
                        if (!Version.TryParse(localProfile.CurrentVersion, out currentProgVer))
                        {
                            currentProgVer = new Version(0, 0, 0);
                        }
                    }

                    if (!Version.TryParse(localProfile.CurrentDbVersion, out var currentDbVer))
                    {
                        if (IsRealDbVersion(localProfile.CurrentDbVersion))
                        {
                            // CurrentDbVersion is a script number (e.g. "2364"), not a dotted Version.
                            // Do not fall back to CurrentVersion (program version) or pending SQL scripts will be skipped.
                            currentDbVer = new Version(0, 0, 0);
                        }
                        else if (!Version.TryParse(localProfile.CurrentVersion, out currentDbVer))
                        {
                            currentDbVer = new Version(0, 0, 0);
                        }
                    }

                    if (latestUpdate != null)
                    {
                        var latestParsed = latestUpdate.ParsedVersion;
                        var latestProgParsed = latestProgramVersionObj?.ParsedVersion ?? new Version(0, 0, 0);
                        var latestProgUrl = latestProgramVersionObj?.BinaryFileUrl ?? string.Empty;

                        // Collect lightweight script metadata from cached versions in range (never loads ScriptContent!)
                        var versionsInRange = allActiveVersions
                            .Where(v => v.ParsedVersion > currentDbVer && v.ParsedVersion <= latestParsed)
                            .OrderBy(v => v.ParsedVersion)
                            .ToList();

                        var allScriptsInRange = versionsInRange
                            .SelectMany(v => v.Scripts.OrderBy(s => s.SequenceOrder))
                            .ToList();

                        string clientDbVersionStr = localProfile.CurrentDbVersion ?? localProfile.CurrentVersion ?? string.Empty;
                        var pendingScripts = allScriptsInRange
                            .Where(s => !IsScriptExecuted(s.LastScriptIdentifier, s.ScriptName, clientDbVersionStr))
                            .ToList();

                        bool hasPendingScripts = pendingScripts.Any();

                        bool needsUpdate = false;
                        bool isDbUpToDate = false;

                        if (isClient)
                        {
                            // Allow Client machines to always see new program versions, but keep them waiting
                            // until at least one Server/Both machine has upgraded the database.
                            isDbUpToDate = EvaluateClientDbUpToDate(dbVerStr, latestParsed, allScriptsInRange);
                            needsUpdate = latestProgParsed > currentProgVer;
                        }
                        else
                        {
                            bool isAlreadyUpdated = !string.IsNullOrEmpty(dbProfile.LastUpdatedVersion) && 
                                                    !IsNewerVersion(latestUpdate.VersionNumber, dbProfile.LastUpdatedVersion) &&
                                                    dbProfile.LastUpdateStatus != "Failed";

                            if (isAlreadyUpdated && !dbProfile.IsAuthorizedForUpdate && !hasPendingScripts)
                            {
                                needsUpdate = false;
                            }
                            else
                            {
                                needsUpdate = latestParsed > currentProgVer || hasPendingScripts;
                            }
                        }

                        if (needsUpdate)
                        {
                            bool isWaitingForDb = isClient && !isDbUpToDate;

                            // Client workstations never run SQL scripts; send an empty script list to avoid unnecessary payload.
                            var sortedScripts = isClient
                                ? new List<ScriptDto>()
                                : pendingScripts
                                    .Select(s => new ScriptDto
                                    {
                                        Id = s.Id,
                                        ScriptName = s.ScriptName,
                                        ScriptContent = string.Empty,
                                        ScriptFileUrl = s.ScriptFileUrl,
                                        SequenceOrder = s.SequenceOrder
                                    })
                                    .ToList();

                            var updateDto = new ProfileUpdateDto
                            {
                                ProfileId = localProfile.ProfileId,
                                Afm = localProfile.Afm,
                                IsAuthorizedByAdmin = isClient
                                    ? (!isWaitingForDb && (dbProfile.IsAuthorizedForUpdate || isDbUpToDate))
                                    : (dbProfile.IsAuthorizedForUpdate || isDbUpToDate),
                                IsWaitingForDb = isWaitingForDb,
                                NewVersion = new VersionDto
                                {
                                    Id = latestUpdate.Id,
                                    VersionNumber = latestUpdate.VersionNumber,
                                    ReleaseDate = latestUpdate.ReleaseDate,
                                    Description = latestUpdate.Description,
                                    BinaryFileUrl = (currentProgVer >= latestProgParsed) ? string.Empty : latestProgUrl,
                                    SecurityCode = latestUpdate.SecurityCode,
                                    ReleaseNotes = latestUpdate.ReleaseNotes,
                                    Scripts = sortedScripts
                                }
                            };

                            if (!isClient && !supportsScriptUrl && !hasPendingAgentSelfUpgrade && pendingScripts.Count > 0)
                            {
                                pendingInlineScriptRequests.Add((updateDto, pendingScripts));
                            }

                            response.Updates.Add(updateDto);
                        }
                    }
                }
            }

            // Legacy compatibility: only if an older Both/SqlServer agent has no pending Agent self-upgrade,
            // hydrate ScriptContent once for its pending scripts so existing installations continue working smoothly.
            if (pendingInlineScriptRequests.Count > 0)
            {
                var neededIds = pendingInlineScriptRequests
                    .SelectMany(x => x.Scripts.Select(s => s.Id))
                    .Distinct()
                    .ToList();

                var contentById = await _context.SqlScripts
                    .AsNoTracking()
                    .Where(s => neededIds.Contains(s.Id))
                    .Select(s => new { s.Id, s.ScriptContent })
                    .ToDictionaryAsync(s => s.Id, s => s.ScriptContent ?? string.Empty);

                foreach (var (updateDto, _) in pendingInlineScriptRequests)
                {
                    foreach (var scriptDto in updateDto.NewVersion.Scripts)
                    {
                        if (contentById.TryGetValue(scriptDto.Id, out var content))
                        {
                            scriptDto.ScriptContent = content;
                        }
                    }
                }
            }

            // 2. Scan DB for profiles to delete (client acknowledged deletion by not sending it) or profiles to add
            var clientProfileIds = requestedProfiles.Select(p => p.ProfileId).ToList();
            
            // Remove profiles that are marked as deleted and no longer reported by the client
            var deletedProfiles = client.Profiles.Where(p => p.IsPendingDelete && !clientProfileIds.Contains(p.ProfileId)).ToList();
            foreach (var del in deletedProfiles)
            {
                client.Profiles.Remove(del);
            }

            // Push server-created profiles to the client
            var serverOnlyProfiles = client.Profiles
                .Where(p => !p.IsPendingDelete && !clientProfileIds.Contains(p.ProfileId))
                .ToList();

            foreach (var serverProfile in serverOnlyProfiles)
            {
                response.ConfigCommands.Add(new ProfileConfigCommandDto
                {
                    CommandType = "SaveProfile",
                    ProfileId = serverProfile.ProfileId,
                    ProfileName = serverProfile.ProfileName,
                    Afm = serverProfile.Afm,
                    TargetFolder = serverProfile.TargetFolder,
                    TargetExeName = serverProfile.TargetExeName,
                    ConnectionString = serverProfile.ConnectionString,
                    ConnectionStringType = serverProfile.ConnectionStringType,
                    DbServer = serverProfile.DbServer,
                    DbName = serverProfile.DbName,
                    DbUser = serverProfile.DbUser,
                    DbPassword = serverProfile.DbPassword,
                    DbUseWindowsAuth = serverProfile.DbUseWindowsAuth,
                    ConfigFilePath = serverProfile.ConfigFilePath,
                    CurrentVersion = serverProfile.LastUpdatedVersion,
                    CurrentProgramVersion = serverProfile.LastUpdatedProgramVersion,
                    CurrentDbVersion = serverProfile.LastUpdatedDbVersion,
                    SerialNumber = serverProfile.SerialNumber,
                    ActiveUsersCount = serverProfile.ActiveUsersCount
                });
            }

            // Auto-enable monitoring for databases used by any configured profile
            foreach (var profile in client.Profiles.Where(p => !p.IsPendingDelete))
            {
                if (!string.IsNullOrEmpty(profile.DbName))
                {
                    var matchingDb = client.Databases.FirstOrDefault(d => 
                        string.Equals(d.DatabaseName, profile.DbName, StringComparison.OrdinalIgnoreCase));
                    if (matchingDb != null)
                    {
                        if (!matchingDb.IsMonitored)
                        {
                            matchingDb.IsMonitored = true;
                        }
                    }
                    else
                    {
                        matchingDb = new ClientDatabase
                        {
                            InstanceName = "Remote / Configured",
                            DatabaseName = profile.DbName,
                            ConnectionString = profile.ConnectionString ?? string.Empty,
                            IsMonitored = true,
                            LastUpdatedVersion = "",
                            LastUpdateStatus = "Configured",
                            LastUpdatedTime = DateTime.UtcNow
                        };
                        client.Databases.Add(matchingDb);
                    }
                }
            }

            response.MonitoredDatabaseNames = client.Databases
                .Where(d => d.IsMonitored)
                .Select(d => d.DatabaseName)
                .ToList();

            await _context.SaveChangesAsync();

            // Fetch active broadcast messages for this client from cache
            var cachedBroadcasts = await _metadataCache.GetActiveBroadcastsAsync(_context);
            response.Broadcasts = cachedBroadcasts
                .Where(b => string.IsNullOrEmpty(b.TargetClientApiKey) || b.TargetClientApiKey == client.ApiKey || (client.TestApiKey != null && b.TargetClientApiKey == client.TestApiKey))
                .Select(b => new BroadcastMessageDto
                {
                    Id = b.Id,
                    Title = b.Title,
                    Content = b.Content,
                    CreatedDate = b.CreatedDate
                })
                .ToList();

            var systemSetting = await _metadataCache.GetRedirectSettingsAsync(_context);
            var redirectUrl = systemSetting.AgentRedirectServerUrl ?? _configuration["AgentRedirectServerUrl"];
            var redirectTestUrl = systemSetting.AgentRedirectTestServerUrl ?? _configuration["AgentRedirectTestServerUrl"];

            bool isTestEnv = string.Equals(client.SelectedEnvironment, "Test", StringComparison.OrdinalIgnoreCase);
            bool isOldAgent = true;
            if (Version.TryParse(request.AgentVersion, out var agentVer))
            {
                if (agentVer >= new Version(1, 5, 93))
                {
                    isOldAgent = false;
                }
            }

            if (isOldAgent)
            {
                if (isTestEnv)
                {
                    if (!string.IsNullOrEmpty(redirectTestUrl))
                    {
                        response.NewServerUrl = redirectTestUrl.Trim();
                    }
                }
                else
                {
                    if (!string.IsNullOrEmpty(redirectUrl))
                    {
                        response.NewServerUrl = redirectUrl.Trim();
                    }
                }
            }
            else
            {
                if (!string.IsNullOrEmpty(redirectUrl))
                {
                    response.NewServerUrl = redirectUrl.Trim();
                }
                if (!string.IsNullOrEmpty(redirectTestUrl))
                {
                    response.NewTestServerUrl = redirectTestUrl.Trim();
                }
            }

            response.TargetEnvironment = client.SelectedEnvironment;
            response.NewProductionApiKey = client.ApiKey;
            response.NewTestApiKey = client.TestApiKey;

            response.HasUpdates = response.Updates.Any();
            return Ok(response);
        }

        // POST: api/updates/authorize
        [HttpPost("authorize")]
        public async Task<IActionResult> AuthorizeUpdate([FromBody] AuthorizeUpdateRequest request)
        {
            if (string.IsNullOrEmpty(request.ApiKey))
            {
                return Unauthorized("API Key is required.");
            }

            var client = await _context.Clients
                .Include(c => c.Profiles)
                .FirstOrDefaultAsync(c => c.ApiKey == request.ApiKey || (c.TestApiKey != null && c.TestApiKey == request.ApiKey));

            if (client == null)
            {
                return Unauthorized("Invalid API Key.");
            }

            if (string.Equals(request.ProfileId, "all", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var p in client.Profiles)
                {
                    p.IsAuthorizedForUpdate = true;
                }
            }
            else
            {
                var profile = client.Profiles.FirstOrDefault(p => p.ProfileId == request.ProfileId);
                if (profile == null)
                {
                    return NotFound("Profile not found.");
                }
                profile.IsAuthorizedForUpdate = true;
            }
            await _context.SaveChangesAsync();
            return Ok();
        }

        // 2. Submit logs from Agents
        [HttpPost("log")]
        public async Task<IActionResult> SubmitLog([FromBody] UpdateLogSubmissionDto request)
        {
            if (string.IsNullOrEmpty(request.ApiKey))
            {
                return Unauthorized("API Key is required.");
            }

            var client = await _context.Clients
                .Include(c => c.Profiles)
                .FirstOrDefaultAsync(c => c.ApiKey == request.ApiKey || (c.TestApiKey != null && c.TestApiKey == request.ApiKey));

            if (client == null)
            {
                return Unauthorized("Invalid API Key.");
            }

            var profile = client.Profiles.FirstOrDefault(p => p.ProfileId == request.ProfileId);
            if (profile == null)
            {
                // Fallback: create profile if not exists
                profile = new ClientProfile
                {
                    ProfileId = request.ProfileId,
                    ProfileName = request.ProfileName,
                    Afm = request.Afm
                };
                client.Profiles.Add(profile);
                await _context.SaveChangesAsync();
            }

            // Create log
            var log = new UpdateLog
            {
                ClientProfileId = profile.Id,
                VersionNumber = request.VersionNumber,
                ProgramVersion = !string.IsNullOrEmpty(request.ProgramVersion) ? request.ProgramVersion : request.VersionNumber,
                DbVersion = !string.IsNullOrEmpty(request.DbVersion) ? request.DbVersion : request.VersionNumber,
                ExecutionTime = request.ExecutionTime,
                Success = request.Success,
                ErrorMessage = request.ErrorMessage,
                LogDetails = request.LogDetails
            };

            _context.UpdateLogs.Add(log);

            // Update profile status
            profile.LastUpdatedVersion = request.VersionNumber;
            profile.LastUpdatedProgramVersion = !string.IsNullOrEmpty(request.ProgramVersion) ? request.ProgramVersion : request.VersionNumber;
            profile.LastUpdatedDbVersion = !string.IsNullOrEmpty(request.DbVersion) ? request.DbVersion : request.VersionNumber;
            profile.LastUpdateStatus = request.Success ? "Success" : "Failed";
            profile.LastUpdatedTime = request.ExecutionTime;
            if (request.Success)
            {
                profile.IsAuthorizedForUpdate = false; // Clear authorization on success
            }

            await _context.SaveChangesAsync();
            return Ok();
        }

        // 3. Admin: Get all clients and their profiles (omits heavy UpdateLogs.LogDetails blobs)
        [HttpGet("admin/clients")]
        public async Task<ActionResult<IEnumerable<ClientMachine>>> GetClients()
        {
            var clients = await _context.Clients
                .AsNoTracking()
                .Include(c => c.Profiles)
                .ToListAsync();

            return Ok(clients);
        }

        // 4. Admin: Get all versions
        [HttpGet("admin/versions")]
        public async Task<ActionResult<IEnumerable<VersionInfo>>> GetVersions()
        {
            var versions = await _context.Versions
                .AsNoTracking()
                .Include(v => v.Scripts)
                .Include(v => v.ReleaseNotes)
                .ToListAsync();

            return Ok(versions);
        }

        // 5. Admin: Create a new version
        [HttpPost("admin/versions")]
        public async Task<ActionResult<VersionInfo>> CreateVersion([FromBody] VersionDto dto)
        {
            if (string.IsNullOrEmpty(dto.VersionNumber))
            {
                return BadRequest("Version number is required.");
            }

            var version = new VersionInfo
                {
                    VersionNumber = dto.VersionNumber,
                    ReleaseDate = dto.ReleaseDate == default ? DateTime.UtcNow : dto.ReleaseDate,
                    Description = dto.Description,
                    BinaryFileUrl = dto.BinaryFileUrl,
                    SecurityCode = dto.SecurityCode,
                    TargetType = dto.TargetType ?? "Program",
                    IsActive = true
                };

            // Add release notes
            foreach (var noteText in dto.ReleaseNotes)
            {
                version.ReleaseNotes.Add(new ReleaseNote { NotesContent = noteText });
            }

            // Add SQL Scripts with precomputed identifier
            foreach (var scriptDto in dto.Scripts)
            {
                var content = scriptDto.ScriptContent ?? string.Empty;
                version.Scripts.Add(new SqlScript
                {
                    ScriptName = scriptDto.ScriptName,
                    ScriptContent = content,
                    LastScriptIdentifier = ScriptStorageService.ExtractLastScriptIdentifier(scriptDto.ScriptName, content),
                    SequenceOrder = scriptDto.SequenceOrder
                });
            }

            _context.Versions.Add(version);
            await _context.SaveChangesAsync();

            // Persist scripts to static files on disk and store their URLs
            if (version.Scripts.Count > 0)
            {
                foreach (var script in version.Scripts)
                {
                    try
                    {
                        script.ScriptFileUrl = ScriptStorageService.EnsureScriptFileOnDisk(
                            script.Id,
                            script.ScriptName,
                            script.ScriptContent,
                            _env,
                            overwrite: true);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to write script {ScriptId} to disk.", script.Id);
                        script.ScriptFileUrl = $"/api/updates/scripts/{script.Id}";
                    }
                }
                await _context.SaveChangesAsync();
            }

            _metadataCache.Invalidate();

            return CreatedAtAction(nameof(GetVersions), new { id = version.Id }, version);
        }

        // 6. Admin: Toggle version status
        [HttpPost("admin/versions/{id}/toggle")]
        public async Task<IActionResult> ToggleVersionActive(int id)
        {
            var version = await _context.Versions.FindAsync(id);
            if (version == null)
            {
                return NotFound();
            }

            version.IsActive = !version.IsActive;
            await _context.SaveChangesAsync();
            _metadataCache.Invalidate();

            return Ok(new { id = version.Id, isActive = version.IsActive });
        }

        // 7. Agent: Sync local users back to Central Server
        [HttpPost("sync-users")]
        public async Task<IActionResult> SyncUsers([FromBody] SyncUsersRequest request)
        {
            if (string.IsNullOrEmpty(request.ApiKey))
            {
                return Unauthorized("API Key is required.");
            }

            var client = await _context.Clients
                .Include(c => c.LocalUsers)
                .FirstOrDefaultAsync(c => c.ApiKey == request.ApiKey || (c.TestApiKey != null && c.TestApiKey == request.ApiKey));

            if (client == null)
            {
                return Unauthorized("Invalid API Key.");
            }

            // Remove existing local users
            _context.AgentUsers.RemoveRange(client.LocalUsers);

            // Add new local users (filtering out owner username just in case)
            foreach (var userDto in request.Users)
            {
                if (userDto.Username.ToLower() == "owner" || userDto.Role.ToLower() == "owner")
                {
                    continue;
                }

                client.LocalUsers.Add(new AgentUser
                {
                    ClientMachineId = client.Id,
                    Username = userDto.Username,
                    Password = userDto.Password,
                    Role = userDto.Role
                });
            }

            await _context.SaveChangesAsync();
            return Ok();
        }

        [HttpGet("support-tickets")]
        public async Task<IActionResult> GetSupportTickets([FromQuery] string apiKey, [FromQuery] string clientId)
        {
            if (string.IsNullOrEmpty(apiKey))
            {
                return BadRequest("API Key is required.");
            }
            if (string.IsNullOrEmpty(clientId))
            {
                return BadRequest("Client ID is required.");
            }

            var client = await _context.Clients.AnyAsync(c => c.ApiKey == apiKey || (c.TestApiKey != null && c.TestApiKey == apiKey));
            if (!client)
            {
                return Unauthorized("Invalid API Key.");
            }

            var tickets = await _context.SupportTickets
                .Where(t => t.ApiKey == apiKey && t.ClientGuid == clientId)
                .OrderByDescending(t => t.CreatedDate)
                .Select(t => new SupportTicketDto
                {
                    Id = t.Id,
                    Subject = t.Subject,
                    Body = t.Body,
                    CreatedDate = t.CreatedDate,
                    Status = t.Status,
                    AdminResponse = t.AdminResponse,
                    ResponseDate = t.ResponseDate,
                    AttachmentFileName = t.AttachmentFileName
                })
                .ToListAsync();

            return Ok(tickets);
        }

        // 7b. Agent/Public: Get ERP Changelog
        [HttpGet("erp-changelog")]
        public async Task<ActionResult<IEnumerable<VersionDto>>> GetErpChangelog([FromQuery] string apiKey)
        {
            if (string.IsNullOrEmpty(apiKey))
            {
                return BadRequest("API Key is required.");
            }

            var clientExists = await _context.Clients.AnyAsync(c => c.ApiKey == apiKey || (c.TestApiKey != null && c.TestApiKey == apiKey));
            if (!clientExists)
            {
                return Unauthorized("Invalid API Key.");
            }

            var versions = await _metadataCache.GetActiveProgramVersionsAsync(_context);

            var result = versions
                .Select(v => new VersionDto
                {
                    Id = v.Id,
                    VersionNumber = v.VersionNumber,
                    ReleaseDate = v.ReleaseDate,
                    Description = v.Description,
                    BinaryFileUrl = v.BinaryFileUrl,
                    SecurityCode = v.SecurityCode,
                    TargetType = "Program",
                    ReleaseNotes = v.ReleaseNotes
                })
                .ToList();

            return Ok(result);
        }

        // 8. Agent: Send support email
        [HttpPost("send-support-email")]
        public async Task<IActionResult> SendSupportEmail(
            [FromForm] string subject,
            [FromForm] string body,
            [FromForm] string apiKey,
            IFormFile? attachment)
        {
            if (string.IsNullOrEmpty(apiKey))
            {
                return BadRequest("API Key is required.");
            }

            var client = await _context.Clients
                .Include(c => c.Profiles)
                .FirstOrDefaultAsync(c => c.ApiKey == apiKey || (c.TestApiKey != null && c.TestApiKey == apiKey));

            if (client == null)
            {
                return Unauthorized("Invalid API Key.");
            }

            // Save attachment physical file
            string? attachmentFileName = null;
            var sentEmailsDir = Path.Combine(Directory.GetCurrentDirectory(), "SentEmails");
            if (attachment != null && attachment.Length > 0)
            {
                try
                {
                    if (!Directory.Exists(sentEmailsDir))
                    {
                        Directory.CreateDirectory(sentEmailsDir);
                    }

                    var uniqueId = Guid.NewGuid().ToString("N");
                    attachmentFileName = $"{uniqueId}_{Path.GetFileName(attachment.FileName)}";
                    var targetPath = Path.Combine(sentEmailsDir, attachmentFileName);
                    using (var fs = new FileStream(targetPath, FileMode.Create))
                    {
                        await attachment.CopyToAsync(fs);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error saving attachment");
                }
            }

            // Create and save Support Ticket entity
            var ticket = new SupportTicket
            {
                ClientGuid = client.ClientGuid,
                MachineName = client.MachineName,
                ApiKey = apiKey,
                Subject = subject,
                Body = body,
                CreatedDate = DateTime.UtcNow,
                AttachmentFileName = attachmentFileName,
                Status = "Open"
            };

            _context.SupportTickets.Add(ticket);
            await _context.SaveChangesAsync();

            // Get all profile names for this client
            var companyNames = client.Profiles != null && client.Profiles.Any()
                ? string.Join(", ", client.Profiles.Select(p => p.ProfileName))
                : "Δεν βρέθηκαν καταχωρημένα προφίλ";

            // Append machine detail info to email body
            var fullBody = $"Στοιχεία Μηχανήματος:\n" +
                           $"Επιχείρηση/Εταιρείες: {companyNames}\n" +
                           $"Όνομα Μηχανήματος: {client.MachineName}\n" +
                           $"ApiKey: {client.ApiKey}\n" +
                           $"Έκδοση Agent: {client.AgentVersion}\n" +
                           $"Ημερομηνία: {DateTime.Now}\n\n" +
                           $"Κείμενο:\n{body}";

            var mailSubject = $"[TMS Agent Support] {subject} - {client.MachineName}";

            // Target Emails
            var toAddresses = new[] { "support@cleverdata.gr", "l.taniskidis@cleverdata.gr", "e.kordouli@cleverdata.gr" };
            bool emailSent = false;
            string smtpError = string.Empty;

            try
            {
                var dbSetting = await _context.SmtpSettings.FirstOrDefaultAsync();
                
                string? server;
                string? portStr;
                string? username;
                string? password;
                string? enableSslStr;
                string? sender;

                if (dbSetting != null)
                {
                    server = dbSetting.Server;
                    portStr = dbSetting.Port.ToString();
                    username = dbSetting.Username;
                    password = dbSetting.Password;
                    enableSslStr = dbSetting.EnableSsl.ToString();
                    sender = dbSetting.Sender;
                }
                else
                {
                    var smtpSection = _configuration.GetSection("SmtpSettings");
                    server = smtpSection["Server"];
                    portStr = smtpSection["Port"];
                    username = smtpSection["Username"];
                    password = smtpSection["Password"];
                    enableSslStr = smtpSection["EnableSsl"];
                    sender = smtpSection["Sender"];
                }

                if (!string.IsNullOrEmpty(server) && !string.IsNullOrEmpty(username) && !string.IsNullOrEmpty(password))
                {
                    using (var mail = new System.Net.Mail.MailMessage())
                    {
                        mail.From = new System.Net.Mail.MailAddress(sender ?? username, "Clever_Support");
                        foreach (var addr in toAddresses)
                        {
                            mail.To.Add(addr);
                        }
                        mail.Subject = mailSubject;
                        mail.Body = fullBody;

                        if (!string.IsNullOrEmpty(attachmentFileName))
                        {
                            var targetPath = Path.Combine(sentEmailsDir, attachmentFileName);
                            if (System.IO.File.Exists(targetPath))
                            {
                                var mailAttachment = new System.Net.Mail.Attachment(targetPath);
                                mail.Attachments.Add(mailAttachment);
                            }
                        }

                        int port = int.TryParse(portStr, out var p) ? p : 587;
                        bool enableSsl = bool.TryParse(enableSslStr, out var ssl) ? ssl : true;

                        using (var smtp = new System.Net.Mail.SmtpClient(server, port))
                        {
                            smtp.Credentials = new System.Net.NetworkCredential(username, password);
                            smtp.EnableSsl = enableSsl;
                            await smtp.SendMailAsync(mail);
                            emailSent = true;
                        }
                    }
                }
                else
                {
                    smtpError = "SMTP settings are missing or incomplete.";
                }
            }
            catch (Exception ex)
            {
                smtpError = ex.ToString();
            }

            if (!emailSent)
            {
                try
                {
                    if (!Directory.Exists(sentEmailsDir))
                    {
                        Directory.CreateDirectory(sentEmailsDir);
                    }

                    var timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                    var textFile = Path.Combine(sentEmailsDir, $"SupportEmail_{ticket.Id}_{timestamp}.txt");

                    var fileContent = $"SMTP Error: {smtpError}\n" +
                                      $"To: {string.Join(", ", toAddresses)}\n" +
                                      $"Subject: {mailSubject}\n" +
                                      $"Body:\n{fullBody}\n";

                    if (!string.IsNullOrEmpty(attachmentFileName))
                    {
                        fileContent += $"Attachment Saved Locally As: {attachmentFileName}\n";
                    }

                    await System.IO.File.WriteAllTextAsync(textFile, fileContent, System.Text.Encoding.UTF8);
                }
                catch (Exception fileEx)
                {
                    _logger.LogError(fileEx, "Failed to write local email file");
                }
            }

            return Ok(new { Success = true });
        }

        private sealed class ServerProfileCandidate
        {
            public string ProfileId { get; init; } = string.Empty;
            public string? DbName { get; init; }
            public string? Afm { get; init; }
            public string? LastUpdatedDbVersion { get; init; }
            public DateTime? LastUpdatedTime { get; init; }
            public DateTime? LastCommunicationTime { get; init; }
        }

        private async Task<List<ServerProfileCandidate>> LoadCustomerServerProfilesAsync(int customerId)
        {
            return await _context.ClientProfiles
                .AsNoTracking()
                .Join(_context.Clients.AsNoTracking(),
                      p => p.ClientMachineId,
                      c => c.Id,
                      (p, c) => new { Profile = p, Client = c })
                .Where(x => !x.Profile.IsPendingDelete &&
                            x.Client.CustomerId == customerId &&
                            x.Client.MachineRole != "Client")
                .Select(x => new ServerProfileCandidate
                {
                    ProfileId = x.Profile.ProfileId,
                    DbName = x.Profile.DbName,
                    Afm = x.Profile.Afm,
                    LastUpdatedDbVersion = x.Profile.LastUpdatedDbVersion,
                    LastUpdatedTime = x.Profile.LastUpdatedTime,
                    LastCommunicationTime = x.Client.LastCommunicationTime
                })
                .ToListAsync();
        }

        private static ServerProfileCandidate? ResolveBestServerProfile(List<ServerProfileCandidate> nonClientProfiles, LocalProfileDto localProfile)
        {
            if (nonClientProfiles.Count == 0)
            {
                return null;
            }

            var matched = nonClientProfiles
                .Where(x => string.Equals(x.ProfileId, localProfile.ProfileId, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (matched.Count == 0 && !string.IsNullOrWhiteSpace(localProfile.DbName))
            {
                matched = nonClientProfiles
                    .Where(x => !string.IsNullOrWhiteSpace(x.DbName) &&
                                string.Equals(x.DbName, localProfile.DbName, StringComparison.OrdinalIgnoreCase) &&
                                (string.IsNullOrWhiteSpace(localProfile.Afm) ||
                                 string.Equals(x.Afm, localProfile.Afm, StringComparison.OrdinalIgnoreCase)))
                    .ToList();
            }

            if (matched.Count == 0)
            {
                return null;
            }

            return matched
                .OrderByDescending(x => IsRealDbVersion(x.LastUpdatedDbVersion))
                .ThenByDescending(x => int.TryParse(x.LastUpdatedDbVersion, out var scriptNum) ? scriptNum : -1)
                .ThenByDescending(x => Version.TryParse(x.LastUpdatedDbVersion, out var ver) ? ver : new Version(0, 0, 0))
                .ThenByDescending(x => x.LastUpdatedTime)
                .ThenByDescending(x => x.LastCommunicationTime ?? DateTime.MinValue)
                .FirstOrDefault();
        }

        private static bool IsRealDbVersion(string? dbVer)
        {
            return !string.IsNullOrWhiteSpace(dbVer) && dbVer != "0" && dbVer != "0.0.0";
        }

        private static bool EvaluateClientDbUpToDate(string dbVerStr, Version latestParsed, List<CachedScriptMeta> allScriptsInRange)
        {
            if (Version.TryParse(dbVerStr, out var dbVer))
            {
                return dbVer >= latestParsed;
            }

            if (allScriptsInRange.Count == 0)
            {
                return true;
            }

            if (!IsRealDbVersion(dbVerStr))
            {
                return false;
            }

            return allScriptsInRange.All(s => IsScriptExecuted(s.LastScriptIdentifier, s.ScriptName, dbVerStr));
        }

        private static bool IsNewerVersion(string? newVerStr, string? oldVerStr)
        {
            if (string.IsNullOrEmpty(newVerStr)) return false;
            if (string.IsNullOrEmpty(oldVerStr)) return true;

            if (Version.TryParse(newVerStr, out var newVer) && Version.TryParse(oldVerStr, out var oldVer))
            {
                return newVer > oldVer;
            }

            return string.Compare(newVerStr, oldVerStr, StringComparison.OrdinalIgnoreCase) > 0;
        }

        private static bool IsScriptExecuted(string? precomputedIdentifier, string scriptName, string clientDbVersion)
        {
            if (string.IsNullOrEmpty(clientDbVersion)) return false;

            var scriptIdent = !string.IsNullOrWhiteSpace(precomputedIdentifier)
                ? precomputedIdentifier
                : Path.GetFileNameWithoutExtension(scriptName);

            if (string.Equals(scriptIdent, clientDbVersion, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // If both are numeric, we can compare them
            if (int.TryParse(scriptIdent, out var scriptNum) && int.TryParse(clientDbVersion, out var clientDbNum))
            {
                return scriptNum <= clientDbNum;
            }

            // Fallback: alphabetical comparison if they follow a pattern
            return string.Compare(scriptIdent, clientDbVersion, StringComparison.OrdinalIgnoreCase) <= 0;
        }
    }
}
