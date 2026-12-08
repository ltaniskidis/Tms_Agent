using System;
using System.Collections.Generic;
using System.Linq;
using Tms.CentralManagement.Data;

namespace Tms.CentralManagement.Services
{
    public enum CustomerErpSyncStatus
    {
        None = 0,
        AllUpdated = 1,
        PartiallyUpdated = 2,
        NoneUpdated = 3
    }

    public sealed class CustomerErpStatusSummary
    {
        public CustomerErpSyncStatus Status { get; init; } = CustomerErpSyncStatus.None;
        public string LatestErpVersion { get; init; } = string.Empty;
        public int UpdatedProfilesCount { get; init; }
        public int TotalProfilesCount { get; init; }
        public int UpdatedMachinesCount { get; init; }
        public int TotalMachinesWithProfilesCount { get; init; }
    }

    /// <summary>
    /// Computes per-customer ERP rollout status across all machines and active company profiles.
    /// </summary>
    public static class CustomerErpStatusHelper
    {
        public static VersionInfo? ResolveLatestActiveErpVersion(IEnumerable<VersionInfo>? versions)
        {
            if (versions == null) return null;

            var activePrograms = versions
                .Where(v => v != null &&
                            v.IsActive &&
                            string.Equals(v.TargetType, "Program", StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (activePrograms.Count == 0)
            {
                return null;
            }

            var withBinary = activePrograms
                .Where(v => !string.IsNullOrEmpty(v.BinaryFileUrl))
                .ToList();

            var pool = withBinary.Count > 0 ? withBinary : activePrograms;

            return pool
                .Select(v => new
                {
                    Version = v,
                    Parsed = Version.TryParse(v.VersionNumber, out var parsed) ? parsed : new Version(0, 0, 0)
                })
                .OrderByDescending(x => x.Parsed)
                .FirstOrDefault()?.Version;
        }

        public static CustomerErpStatusSummary EvaluateCustomer(Customer? customer, string? latestErpVersionNumber)
        {
            if (customer == null ||
                string.IsNullOrWhiteSpace(latestErpVersionNumber) ||
                !Version.TryParse(latestErpVersionNumber, out var latestParsed))
            {
                return new CustomerErpStatusSummary();
            }

            var machinesWithProfiles = (customer.Machines ?? new List<ClientMachine>())
                .Select(m => new
                {
                    Machine = m,
                    ActiveProfiles = (m.Profiles ?? new List<ClientProfile>())
                        .Where(p => !p.IsPendingDelete)
                        .ToList()
                })
                .Where(x => x.ActiveProfiles.Count > 0)
                .ToList();

            if (machinesWithProfiles.Count == 0)
            {
                return new CustomerErpStatusSummary
                {
                    Status = CustomerErpSyncStatus.None,
                    LatestErpVersion = latestErpVersionNumber
                };
            }

            int totalProfiles = 0;
            int updatedProfiles = 0;
            int updatedMachines = 0;

            foreach (var item in machinesWithProfiles)
            {
                int machineUpdated = 0;
                foreach (var profile in item.ActiveProfiles)
                {
                    totalProfiles++;
                    if (IsProfileAtLeastVersion(profile, latestParsed))
                    {
                        updatedProfiles++;
                        machineUpdated++;
                    }
                }

                if (machineUpdated == item.ActiveProfiles.Count)
                {
                    updatedMachines++;
                }
            }

            CustomerErpSyncStatus status = updatedProfiles == totalProfiles
                ? CustomerErpSyncStatus.AllUpdated
                : (updatedProfiles > 0 ? CustomerErpSyncStatus.PartiallyUpdated : CustomerErpSyncStatus.NoneUpdated);

            return new CustomerErpStatusSummary
            {
                Status = status,
                LatestErpVersion = latestErpVersionNumber,
                UpdatedProfilesCount = updatedProfiles,
                TotalProfilesCount = totalProfiles,
                UpdatedMachinesCount = updatedMachines,
                TotalMachinesWithProfilesCount = machinesWithProfiles.Count
            };
        }

        public static bool IsProfileAtLeastVersion(ClientProfile? profile, Version targetVersion)
        {
            if (profile == null) return false;

            var verStr = !string.IsNullOrWhiteSpace(profile.LastUpdatedProgramVersion)
                ? profile.LastUpdatedProgramVersion
                : profile.LastUpdatedVersion;

            return !string.IsNullOrWhiteSpace(verStr) &&
                   Version.TryParse(verStr.Trim(), out var parsed) &&
                   parsed >= targetVersion;
        }
    }
}
