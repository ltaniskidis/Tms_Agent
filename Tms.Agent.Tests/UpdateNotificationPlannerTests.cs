using System;
using System.Collections.Generic;
using Tms.Agent.Core.Services;

namespace Tms.Agent.Tests
{
    public class UpdateNotificationPlannerTests
    {
        [Fact]
        public void BuildPlan_ReturnsNull_WhenNoPendingUpdates()
        {
            var plan = UpdateNotificationPlanner.BuildPlan(
                Array.Empty<PendingUpdateCandidate>(),
                null,
                null,
                DateTime.UtcNow);

            Assert.Null(plan);
        }

        [Fact]
        public void BuildPlan_ClientWaitingForDb_ReturnsWaitingNotificationPlan()
        {
            var now = new DateTime(2026, 12, 8, 9, 0, 0, DateTimeKind.Utc);
            var candidates = new List<PendingUpdateCandidate>
            {
                new()
                {
                    ProfileId = "p1",
                    ProfileName = "ΕΤΑΙΡΕΙΑ Α",
                    VersionNumber = "2026.12.05",
                    IsWaitingForDb = true,
                    IsAuthorizedByAdmin = false
                }
            };

            var plan = UpdateNotificationPlanner.BuildPlan(candidates, null, null, now);

            Assert.NotNull(plan);
            Assert.Equal(UpdateNotificationKind.WaitingForServerDb, plan!.Kind);
            Assert.Equal("p1", plan.TargetProfileId);
            Assert.Contains("2026.12.05", plan.Title);
            Assert.Equal("Εκτέλεση", plan.ButtonText);
        }

        [Fact]
        public void BuildPlan_TransitionFromWaitingToReady_BypassesCooldownImmediately()
        {
            var t0 = new DateTime(2026, 12, 8, 9, 0, 0, DateTimeKind.Utc);
            var t1 = t0.AddMinutes(2);

            var waitingPlan = UpdateNotificationPlanner.BuildPlan(
                new[]
                {
                    new PendingUpdateCandidate
                    {
                        ProfileId = "p1",
                        ProfileName = "ΕΤΑΙΡΕΙΑ Α",
                        VersionNumber = "2026.12.05",
                        IsWaitingForDb = true,
                        IsAuthorizedByAdmin = false
                    }
                },
                null,
                null,
                t0);

            Assert.NotNull(waitingPlan);

            var readyPlan = UpdateNotificationPlanner.BuildPlan(
                new[]
                {
                    new PendingUpdateCandidate
                    {
                        ProfileId = "p1",
                        ProfileName = "ΕΤΑΙΡΕΙΑ Α",
                        VersionNumber = "2026.12.05",
                        IsWaitingForDb = false,
                        IsAuthorizedByAdmin = true
                    }
                },
                waitingPlan!.NotificationKey,
                t0,
                t1);

            Assert.NotNull(readyPlan);
            Assert.Equal(UpdateNotificationKind.ReadyToInstall, readyPlan!.Kind);
        }

        [Fact]
        public void BuildPlan_SameStateWithinCooldown_IsSuppressed_AndReenabledAfterCooldown()
        {
            var t0 = new DateTime(2026, 12, 8, 9, 0, 0, DateTimeKind.Utc);
            var candidate = new[]
            {
                new PendingUpdateCandidate
                {
                    ProfileId = "p1",
                    ProfileName = "ΕΤΑΙΡΕΙΑ Α",
                    VersionNumber = "2026.12.05",
                    IsWaitingForDb = false,
                    IsAuthorizedByAdmin = true
                }
            };

            var first = UpdateNotificationPlanner.BuildPlan(candidate, null, null, t0);
            Assert.NotNull(first);

            var withinCooldown = UpdateNotificationPlanner.BuildPlan(candidate, first!.NotificationKey, t0, t0.AddMinutes(10));
            Assert.Null(withinCooldown);

            var afterCooldown = UpdateNotificationPlanner.BuildPlan(candidate, first.NotificationKey, t0, t0.AddMinutes(30));
            Assert.NotNull(afterCooldown);
        }

        [Fact]
        public void BuildPlan_MultipleReadyProfiles_ConsolidatesIntoSingleSummaryPrompt()
        {
            var now = new DateTime(2026, 12, 8, 9, 0, 0, DateTimeKind.Utc);
            var candidates = new[]
            {
                new PendingUpdateCandidate { ProfileId = "p1", ProfileName = "Α", VersionNumber = "2026.12.05", IsWaitingForDb = false, IsAuthorizedByAdmin = true },
                new PendingUpdateCandidate { ProfileId = "p2", ProfileName = "Β", VersionNumber = "2026.12.05", IsWaitingForDb = false, IsAuthorizedByAdmin = true }
            };

            var plan = UpdateNotificationPlanner.BuildPlan(candidates, null, null, now);

            Assert.NotNull(plan);
            Assert.Equal(UpdateNotificationKind.ReadyToInstall, plan!.Kind);
            Assert.Equal(string.Empty, plan.TargetProfileId);
            Assert.Contains("2 εταιρείες", plan.Title);
        }
    }
}
