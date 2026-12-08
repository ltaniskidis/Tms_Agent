using System;
using System.Collections.Generic;
using System.Linq;

namespace Tms.Agent.Core.Services
{
    public enum UpdateNotificationKind
    {
        None = 0,
        ReadyToInstall = 1,
        WaitingForServerDb = 2
    }

    public sealed class PendingUpdateCandidate
    {
        public string ProfileId { get; init; } = string.Empty;
        public string ProfileName { get; init; } = string.Empty;
        public string VersionNumber { get; init; } = string.Empty;
        public bool IsWaitingForDb { get; init; }
        public bool IsAuthorizedByAdmin { get; init; }
    }

    public sealed class UpdateNotificationPlan
    {
        public UpdateNotificationKind Kind { get; init; } = UpdateNotificationKind.None;
        public string NotificationKey { get; init; } = string.Empty;
        public string TargetProfileId { get; init; } = string.Empty;
        public string VersionNumber { get; init; } = string.Empty;
        public string Title { get; init; } = string.Empty;
        public string Message { get; init; } = string.Empty;
        public string HeaderText { get; init; } = string.Empty;
        public string IconText { get; init; } = string.Empty;
        public string AccentBrushHex { get; init; } = "#10B981";
        public string ButtonText { get; init; } = "Εκτέλεση";
    }

    /// <summary>
    /// Evaluates pending application updates and builds a single non-intrusive NotificationWindow plan
    /// for both Server/Both and Client workstations (including while waiting for Server DB upgrades).
    /// </summary>
    public static class UpdateNotificationPlanner
    {
        public static readonly TimeSpan ReminderCooldown = TimeSpan.FromMinutes(30);

        public static UpdateNotificationPlan? BuildPlan(
            IEnumerable<PendingUpdateCandidate>? candidates,
            string? lastNotificationKey,
            DateTime? lastNotificationUtc,
            DateTime nowUtc)
        {
            var list = candidates?
                .Where(c => c != null && !string.IsNullOrWhiteSpace(c.VersionNumber))
                .ToList();

            if (list == null || list.Count == 0)
            {
                return null;
            }

            var ready = list.Where(c => !c.IsWaitingForDb).ToList();
            bool isWaiting = ready.Count == 0;
            var group = isWaiting ? list : ready;

            var first = group[0];
            string version = first.VersionNumber;
            string singleProfileId = group.Count == 1 ? first.ProfileId : string.Empty;
            string statePrefix = isWaiting ? "waiting" : "ready";
            string notificationKey = $"{statePrefix}:{version}:{group.Count}";

            if (string.Equals(lastNotificationKey, notificationKey, StringComparison.Ordinal) &&
                lastNotificationUtc.HasValue &&
                (nowUtc - lastNotificationUtc.Value) < ReminderCooldown)
            {
                return null;
            }

            if (isWaiting)
            {
                string title = group.Count == 1
                    ? $"Νέα έκδοση ({version}) για '{first.ProfileName}'!"
                    : $"Νέα έκδοση ({version}) για {group.Count} εταιρείες!";

                return new UpdateNotificationPlan
                {
                    Kind = UpdateNotificationKind.WaitingForServerDb,
                    NotificationKey = notificationKey,
                    TargetProfileId = singleProfileId,
                    VersionNumber = version,
                    HeaderText = "Διαθέσιμη Ενημέρωση (Αναμονή Server)",
                    Title = title,
                    Message = "Υπάρχει διαθέσιμη νέα έκδοση. Πατήστε Εκτέλεση για προβολή — απαιτείται πρώτα αναβάθμιση από τον Server (Admin).",
                    IconText = "⏳",
                    AccentBrushHex = "#F59E0B",
                    ButtonText = "Εκτέλεση"
                };
            }

            string readyTitle = group.Count == 1
                ? $"Νέα έκδοση ({version}) για '{first.ProfileName}'!"
                : $"Νέα έκδοση ({version}) για {group.Count} εταιρείες!";

            return new UpdateNotificationPlan
            {
                Kind = UpdateNotificationKind.ReadyToInstall,
                NotificationKey = notificationKey,
                TargetProfileId = singleProfileId,
                VersionNumber = version,
                HeaderText = "Διαθέσιμη Αναβάθμιση",
                Title = readyTitle,
                Message = "Πατήστε Εκτέλεση όταν είστε έτοιμοι (κλείνοντας το ERP) για να ξεκινήσει η εγκατάσταση.",
                IconText = "⚙️",
                AccentBrushHex = "#10B981",
                ButtonText = "Εκτέλεση"
            };
        }
    }
}
