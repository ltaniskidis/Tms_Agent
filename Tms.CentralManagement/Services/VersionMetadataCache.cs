using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Primitives;
using Tms.CentralManagement.Data;
using Tms.Shared.Models;

namespace Tms.CentralManagement.Services
{
    public sealed class CachedScriptMeta
    {
        public int Id { get; init; }
        public int VersionInfoId { get; init; }
        public string ScriptName { get; init; } = string.Empty;
        public int SequenceOrder { get; init; }
        public string LastScriptIdentifier { get; set; } = string.Empty;
        public string ScriptFileUrl { get; init; } = string.Empty;
    }

    public sealed class CachedProgramVersionMeta
    {
        public int Id { get; init; }
        public string VersionNumber { get; init; } = string.Empty;
        public Version ParsedVersion { get; init; } = new(0, 0, 0);
        public DateTime ReleaseDate { get; init; }
        public string Description { get; init; } = string.Empty;
        public string BinaryFileUrl { get; init; } = string.Empty;
        public string? SecurityCode { get; init; }
        public List<string> ReleaseNotes { get; init; } = new();
        public List<CachedScriptMeta> Scripts { get; init; } = new();
    }

    public sealed class CachedSystemVersionMeta
    {
        public string VersionNumber { get; init; } = "1.5.0";
        public string BinaryFileUrl { get; init; } = string.Empty;
    }

    public sealed class CachedRedirectSettingsMeta
    {
        public string? AgentRedirectServerUrl { get; init; }
        public string? AgentRedirectTestServerUrl { get; init; }
    }

    public sealed class CachedBroadcastMeta
    {
        public int Id { get; init; }
        public string Title { get; init; } = string.Empty;
        public string Content { get; init; } = string.Empty;
        public DateTime CreatedDate { get; init; }
        public string? TargetClientApiKey { get; init; }
    }

    /// <summary>
    /// In-memory cache for lightweight version, script metadata, console user, broadcast, and redirect settings
    /// so CheckForUpdates polls never query multi-megabyte SQL blobs or hit SQLite on every request.
    /// </summary>
    public sealed class VersionMetadataCache
    {
        private const string ProgramVersionsKey = "tms_meta_program_versions";
        private const string SystemVersionKey = "tms_meta_system_version";
        private const string ConsoleUsersKey = "tms_meta_console_users";
        private const string RedirectSettingsKey = "tms_meta_redirect_settings";
        private const string BroadcastsKey = "tms_meta_broadcasts";

        private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(2);

        private readonly IMemoryCache _cache;
        private readonly object _tokenLock = new();
        private CancellationTokenSource _invalidationCts = new();

        public VersionMetadataCache(IMemoryCache cache)
        {
            _cache = cache;
        }

        public void Invalidate()
        {
            lock (_tokenLock)
            {
                var old = _invalidationCts;
                _invalidationCts = new CancellationTokenSource();
                try
                {
                    old.Cancel();
                }
                finally
                {
                    old.Dispose();
                }
            }
        }

        private MemoryCacheEntryOptions CreateEntryOptions()
        {
            CancellationChangeToken changeToken;
            lock (_tokenLock)
            {
                changeToken = new CancellationChangeToken(_invalidationCts.Token);
            }

            return new MemoryCacheEntryOptions()
                .SetAbsoluteExpiration(CacheTtl)
                .AddExpirationToken(changeToken);
        }

        public async Task<List<CachedProgramVersionMeta>> GetActiveProgramVersionsAsync(CentralDbContext db)
        {
            if (_cache.TryGetValue(ProgramVersionsKey, out List<CachedProgramVersionMeta>? cached) && cached != null)
            {
                return cached;
            }

            var versionsRaw = await db.Versions
                .AsNoTracking()
                .Where(v => v.IsActive && v.TargetType == "Program")
                .Select(v => new
                {
                    v.Id,
                    v.VersionNumber,
                    v.ReleaseDate,
                    v.Description,
                    v.BinaryFileUrl,
                    v.SecurityCode,
                    ReleaseNotes = v.ReleaseNotes.Select(rn => rn.NotesContent).ToList()
                })
                .ToListAsync();

            var versionIds = versionsRaw.Select(v => v.Id).ToList();

            var scriptsRaw = versionIds.Count == 0
                ? new List<CachedScriptMeta>()
                : await db.SqlScripts
                    .AsNoTracking()
                    .Where(s => versionIds.Contains(s.VersionInfoId))
                    .OrderBy(s => s.SequenceOrder)
                    .Select(s => new CachedScriptMeta
                    {
                        Id = s.Id,
                        VersionInfoId = s.VersionInfoId,
                        ScriptName = s.ScriptName,
                        SequenceOrder = s.SequenceOrder,
                        LastScriptIdentifier = s.LastScriptIdentifier ?? string.Empty,
                        ScriptFileUrl = string.IsNullOrEmpty(s.ScriptFileUrl)
                            ? $"/api/updates/scripts/{s.Id}"
                            : s.ScriptFileUrl
                    })
                    .ToListAsync();

            // Fallback: only if a script lacks precomputed LastScriptIdentifier (e.g. unit tests or unmigrated row),
            // read its content once individually and immediately discard the large string after extraction.
            foreach (var scriptMeta in scriptsRaw)
            {
                if (string.IsNullOrEmpty(scriptMeta.LastScriptIdentifier))
                {
                    var content = await db.SqlScripts
                        .AsNoTracking()
                        .Where(s => s.Id == scriptMeta.Id)
                        .Select(s => s.ScriptContent)
                        .FirstOrDefaultAsync();

                    scriptMeta.LastScriptIdentifier = ScriptStorageService.ExtractLastScriptIdentifier(
                        scriptMeta.ScriptName,
                        content);
                }
            }

            var scriptsByVersion = scriptsRaw
                .GroupBy(s => s.VersionInfoId)
                .ToDictionary(g => g.Key, g => g.OrderBy(s => s.SequenceOrder).ToList());

            var result = versionsRaw
                .Select(v => new CachedProgramVersionMeta
                {
                    Id = v.Id,
                    VersionNumber = v.VersionNumber,
                    ParsedVersion = Version.TryParse(v.VersionNumber, out var parsed) ? parsed : new Version(0, 0, 0),
                    ReleaseDate = v.ReleaseDate,
                    Description = v.Description ?? string.Empty,
                    BinaryFileUrl = v.BinaryFileUrl ?? string.Empty,
                    SecurityCode = v.SecurityCode,
                    ReleaseNotes = v.ReleaseNotes ?? new List<string>(),
                    Scripts = scriptsByVersion.TryGetValue(v.Id, out var list) ? list : new List<CachedScriptMeta>()
                })
                .OrderByDescending(v => v.ParsedVersion)
                .ToList();

            _cache.Set(ProgramVersionsKey, result, CreateEntryOptions());
            return result;
        }

        public async Task<CachedSystemVersionMeta> GetCurrentSystemVersionAsync(CentralDbContext db)
        {
            if (_cache.TryGetValue(SystemVersionKey, out CachedSystemVersionMeta? cached) && cached != null)
            {
                return cached;
            }

            var current = await db.Versions
                .AsNoTracking()
                .Where(v => v.TargetType == "System" && v.IsCurrent)
                .Select(v => new CachedSystemVersionMeta
                {
                    VersionNumber = v.VersionNumber ?? "1.5.0",
                    BinaryFileUrl = v.BinaryFileUrl ?? string.Empty
                })
                .FirstOrDefaultAsync() ?? new CachedSystemVersionMeta();

            _cache.Set(SystemVersionKey, current, CreateEntryOptions());
            return current;
        }

        public async Task<List<AgentUserDto>> GetAgentConsoleUsersAsync(CentralDbContext db)
        {
            if (_cache.TryGetValue(ConsoleUsersKey, out List<AgentUserDto>? cached) && cached != null)
            {
                return cached;
            }

            var users = await db.ConsoleUsers
                .AsNoTracking()
                .Where(u => u.Scope == "Agent" || u.Scope == "Both")
                .Select(cu => new AgentUserDto
                {
                    Username = cu.Username,
                    Password = cu.PasswordHash,
                    Role = cu.Username.ToLower() == "owner"
                        ? "Owner"
                        : (cu.Role == "SuperAdmin" ? "Admin" : "Operator")
                })
                .ToListAsync();

            _cache.Set(ConsoleUsersKey, users, CreateEntryOptions());
            return users;
        }

        public async Task<CachedRedirectSettingsMeta> GetRedirectSettingsAsync(CentralDbContext db)
        {
            if (_cache.TryGetValue(RedirectSettingsKey, out CachedRedirectSettingsMeta? cached) && cached != null)
            {
                return cached;
            }

            var settings = await db.SystemSettings
                .AsNoTracking()
                .OrderByDescending(s => s.Id)
                .Select(s => new CachedRedirectSettingsMeta
                {
                    AgentRedirectServerUrl = s.AgentRedirectServerUrl,
                    AgentRedirectTestServerUrl = s.AgentRedirectTestServerUrl
                })
                .FirstOrDefaultAsync() ?? new CachedRedirectSettingsMeta();

            _cache.Set(RedirectSettingsKey, settings, CreateEntryOptions());
            return settings;
        }

        public async Task<List<CachedBroadcastMeta>> GetActiveBroadcastsAsync(CentralDbContext db)
        {
            if (_cache.TryGetValue(BroadcastsKey, out List<CachedBroadcastMeta>? cached) && cached != null)
            {
                return cached;
            }

            var broadcasts = await db.BroadcastMessages
                .AsNoTracking()
                .Where(b => b.IsActive)
                .OrderByDescending(b => b.CreatedDate)
                .Select(b => new CachedBroadcastMeta
                {
                    Id = b.Id,
                    Title = b.Title,
                    Content = b.Content,
                    CreatedDate = b.CreatedDate,
                    TargetClientApiKey = b.TargetClientApiKey
                })
                .ToListAsync();

            _cache.Set(BroadcastsKey, broadcasts, CreateEntryOptions());
            return broadcasts;
        }
    }
}
