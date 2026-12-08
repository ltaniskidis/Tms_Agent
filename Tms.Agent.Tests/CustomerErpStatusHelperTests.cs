using System;
using System.Collections.Generic;
using Tms.CentralManagement.Data;
using Tms.CentralManagement.Services;

namespace Tms.Agent.Tests
{
    public class CustomerErpStatusHelperTests
    {
        [Fact]
        public void ResolveLatestActiveErpVersion_IgnoresSystemAndInactiveVersions()
        {
            var versions = new List<VersionInfo>
            {
                new() { VersionNumber = "2026.12.06", TargetType = "Program", IsActive = false, BinaryFileUrl = "/packages/app_2026.12.06.zip" },
                new() { VersionNumber = "2026.12.05", TargetType = "Program", IsActive = true, BinaryFileUrl = "/packages/app_2026.12.05.zip" },
                new() { VersionNumber = "2026.7.2", TargetType = "Program", IsActive = true, BinaryFileUrl = "/packages/app_2026.7.2.zip" },
                new() { VersionNumber = "9999.1.1", TargetType = "System", IsActive = true, BinaryFileUrl = "/packages/app_1.5.103.zip" }
            };

            var latest = CustomerErpStatusHelper.ResolveLatestActiveErpVersion(versions);

            Assert.NotNull(latest);
            Assert.Equal("2026.12.05", latest!.VersionNumber);
        }

        [Fact]
        public void EvaluateCustomer_AllMachinesAndProfilesUpdated_IncludingMachineWithoutProfiles_ReturnsAllUpdated()
        {
            var customer = new Customer
            {
                Id = 1,
                Name = "ΠΕΛΑΤΗΣ Α",
                Machines = new List<ClientMachine>
                {
                    new()
                    {
                        Id = 10,
                        MachineName = "SERVER",
                        Profiles = new List<ClientProfile>
                        {
                            new() { ProfileId = "p1", LastUpdatedProgramVersion = "2026.12.05" },
                            new() { ProfileId = "p2", LastUpdatedProgramVersion = "2026.12.05" }
                        }
                    },
                    new()
                    {
                        Id = 11,
                        MachineName = "PC1",
                        Profiles = new List<ClientProfile>
                        {
                            new() { ProfileId = "p1", LastUpdatedProgramVersion = "2026.12.05" }
                        }
                    },
                    new()
                    {
                        Id = 12,
                        MachineName = "EMPTY-PC",
                        Profiles = new List<ClientProfile>()
                    }
                }
            };

            var result = CustomerErpStatusHelper.EvaluateCustomer(customer, "2026.12.05");

            Assert.Equal(CustomerErpSyncStatus.AllUpdated, result.Status);
            Assert.Equal(3, result.UpdatedProfilesCount);
            Assert.Equal(3, result.TotalProfilesCount);
            Assert.Equal(2, result.UpdatedMachinesCount);
            Assert.Equal(2, result.TotalMachinesWithProfilesCount);
        }

        [Fact]
        public void EvaluateCustomer_SomeProfilesOrMachinesBehind_ReturnsPartiallyUpdated()
        {
            var customer = new Customer
            {
                Id = 2,
                Name = "ΠΕΛΑΤΗΣ Β",
                Machines = new List<ClientMachine>
                {
                    new()
                    {
                        Id = 20,
                        MachineName = "SERVER",
                        Profiles = new List<ClientProfile>
                        {
                            new() { ProfileId = "p1", LastUpdatedProgramVersion = "2026.12.05" },
                            new() { ProfileId = "p2", LastUpdatedProgramVersion = "2026.12.05" }
                        }
                    },
                    new()
                    {
                        Id = 21,
                        MachineName = "PC1",
                        Profiles = new List<ClientProfile>
                        {
                            new() { ProfileId = "p1", LastUpdatedProgramVersion = "2026.12.05" },
                            new() { ProfileId = "p2", LastUpdatedProgramVersion = "2026.7.2" }
                        }
                    }
                }
            };

            var result = CustomerErpStatusHelper.EvaluateCustomer(customer, "2026.12.05");

            Assert.Equal(CustomerErpSyncStatus.PartiallyUpdated, result.Status);
            Assert.Equal(3, result.UpdatedProfilesCount);
            Assert.Equal(4, result.TotalProfilesCount);
            Assert.Equal(1, result.UpdatedMachinesCount);
            Assert.Equal(2, result.TotalMachinesWithProfilesCount);
        }

        [Fact]
        public void EvaluateCustomer_NoProfilesUpdated_ReturnsNoneUpdated()
        {
            var customer = new Customer
            {
                Id = 3,
                Name = "ΠΕΛΑΤΗΣ Γ",
                Machines = new List<ClientMachine>
                {
                    new()
                    {
                        Id = 30,
                        MachineName = "SERVER",
                        Profiles = new List<ClientProfile>
                        {
                            new() { ProfileId = "p1", LastUpdatedProgramVersion = "2026.7.2" }
                        }
                    },
                    new()
                    {
                        Id = 31,
                        MachineName = "PC1",
                        Profiles = new List<ClientProfile>
                        {
                            new() { ProfileId = "p1", LastUpdatedVersion = "2026.7.1" }
                        }
                    }
                }
            };

            var result = CustomerErpStatusHelper.EvaluateCustomer(customer, "2026.12.05");

            Assert.Equal(CustomerErpSyncStatus.NoneUpdated, result.Status);
            Assert.Equal(0, result.UpdatedProfilesCount);
            Assert.Equal(2, result.TotalProfilesCount);
        }

        [Fact]
        public void EvaluateCustomer_IgnoresPendingDeleteAndEmptyCustomers()
        {
            var customerWithPendingDeleteOnly = new Customer
            {
                Id = 4,
                Name = "ΠΕΛΑΤΗΣ Δ",
                Machines = new List<ClientMachine>
                {
                    new()
                    {
                        Id = 40,
                        MachineName = "SERVER",
                        Profiles = new List<ClientProfile>
                        {
                            new() { ProfileId = "p1", LastUpdatedProgramVersion = "2026.12.05", IsPendingDelete = false },
                            new() { ProfileId = "p2", LastUpdatedProgramVersion = "2025.1.1", IsPendingDelete = true }
                        }
                    }
                }
            };

            var updated = CustomerErpStatusHelper.EvaluateCustomer(customerWithPendingDeleteOnly, "2026.12.05");
            Assert.Equal(CustomerErpSyncStatus.AllUpdated, updated.Status);
            Assert.Equal(1, updated.TotalProfilesCount);

            var emptyCustomer = new Customer { Id = 5, Name = "ΚΕΝΟΣ", Machines = new List<ClientMachine>() };
            var emptyResult = CustomerErpStatusHelper.EvaluateCustomer(emptyCustomer, "2026.12.05");
            Assert.Equal(CustomerErpSyncStatus.None, emptyResult.Status);
        }
    }
}
