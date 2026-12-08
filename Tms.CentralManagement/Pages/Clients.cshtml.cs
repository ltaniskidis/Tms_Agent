using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Tms.CentralManagement.Data;
using Tms.CentralManagement.Services;

using Microsoft.Extensions.Logging;

namespace Tms.CentralManagement.Pages
{
    public class ClientsModel : PageModel
    {
        private readonly CentralDbContext _context;
        private readonly ILogger<ClientsModel> _logger;
        private readonly Tms.CentralManagement.Services.IServerUrlValidator _urlValidator;

        public ClientsModel(CentralDbContext context, ILogger<ClientsModel> logger, Tms.CentralManagement.Services.IServerUrlValidator urlValidator)
        {
            _context = context;
            _logger = logger;
            _urlValidator = urlValidator;
        }

        public List<ClientMachine> Clients { get; set; } = new();
        public List<Customer> Customers { get; set; } = new();

        public string CurrentSystemVersion { get; set; } = "1.5.0";
        public string LatestErpVersion { get; set; } = string.Empty;
        public Dictionary<int, CustomerErpStatusSummary> CustomerErpStatuses { get; set; } = new();

        [TempData]
        public string SuccessMessage { get; set; } = string.Empty;

        [TempData]
        public string ErrorMessage { get; set; } = string.Empty;

        public async Task OnGetAsync()
        {
            Clients = await _context.Clients
                .Include(c => c.Customer)
                .Include(c => c.Profiles)
                .Include(c => c.LocalUsers)
                .Include(c => c.Permissions)
                .Include(c => c.Databases)
                .ToListAsync();

            Customers = await _context.Customers
                .Include(c => c.Machines)
                    .ThenInclude(m => m.Profiles)
                .Include(c => c.Machines)
                    .ThenInclude(m => m.LocalUsers)
                .Include(c => c.Machines)
                    .ThenInclude(m => m.Permissions)
                .Include(c => c.Machines)
                    .ThenInclude(m => m.Databases)
                .OrderBy(c => c.Name)
                .ToListAsync();

            var currentSystemVersionObj = await _context.Versions
                .Where(v => v.TargetType == "System" && v.IsCurrent)
                .FirstOrDefaultAsync();
            CurrentSystemVersion = currentSystemVersionObj?.VersionNumber ?? "1.5.0";

            var programVersions = await _context.Versions
                .Where(v => v.IsActive && v.TargetType == "Program")
                .ToListAsync();
            var latestErpObj = CustomerErpStatusHelper.ResolveLatestActiveErpVersion(programVersions);
            LatestErpVersion = latestErpObj?.VersionNumber ?? string.Empty;

            CustomerErpStatuses = new Dictionary<int, CustomerErpStatusSummary>();
            foreach (var customer in Customers)
            {
                CustomerErpStatuses[customer.Id] = CustomerErpStatusHelper.EvaluateCustomer(customer, LatestErpVersion);
            }
        }

        public async Task<IActionResult> OnPostCreateClientAsync(string machineName, string machineRole)
        {
            if (string.IsNullOrWhiteSpace(machineName))
            {
                ErrorMessage = "Το όνομα μηχανήματος είναι υποχρεωτικό.";
                return RedirectToPage();
            }

            try
            {
                var newClient = new ClientMachine
                {
                    ClientGuid = Guid.NewGuid().ToString().ToUpper(),
                    MachineName = machineName,
                    MachineRole = machineRole ?? "Both",
                    ApiKey = GenerateRandomApiKey(),
                    TestApiKey = GenerateRandomApiKey(),
                    IsUpgradeEnabled = true,
                    RegistrationDate = DateTime.UtcNow,
                    Permissions = new AgentPermissions
                    {
                        CanOperatorViewLogs = true,
                        CanOperatorRunUpdates = false
                    },
                    LocalUsers = new List<AgentUser>
                    {
                        new AgentUser { Username = "admin", Password = "admin123", Role = "Admin" },
                        new AgentUser { Username = "tmsuser", Password = "tmsusr", Role = "Operator" }
                    }
                };

                _context.Clients.Add(newClient);
                await _context.SaveChangesAsync();
                SuccessMessage = $"Ο πελάτης '{machineName}' δημιουργήθηκε επιτυχώς με API Key: {newClient.ApiKey}";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in OnPostCreateClientAsync");
                ErrorMessage = $"Σφάλμα κατά τη δημιουργία πελάτη: {ex.Message}";
            }

            return RedirectToPage();
        }

        public async Task<IActionResult> OnPostDeleteClientAsync(int id)
        {
            try
            {
                var client = await _context.Clients
                    .Include(c => c.Permissions)
                    .Include(c => c.LocalUsers)
                    .FirstOrDefaultAsync(c => c.Id == id);

                if (client != null)
                {
                    _context.Clients.Remove(client);
                    await _context.SaveChangesAsync();
                    SuccessMessage = "Το μηχάνημα διαγράφηκε επιτυχώς.";
                }
                else
                {
                    ErrorMessage = "Το μηχάνημα δεν βρέθηκε.";
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in OnPostDeleteClientAsync");
                ErrorMessage = $"Σφάλμα κατά τη διαγραφή μηχανήματος: {ex.Message}";
            }

            return RedirectToPage();
        }

        public async Task<IActionResult> OnPostCreateCustomerAsync(string name, string notes)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                ErrorMessage = "Το όνομα πελάτη είναι υποχρεωτικό.";
                return RedirectToPage();
            }

            try
            {
                var newCustomer = new Customer
                {
                    Name = name.Trim(),
                    Notes = notes?.Trim(),
                    CreatedDate = DateTime.UtcNow
                };

                _context.Customers.Add(newCustomer);
                await _context.SaveChangesAsync();
                SuccessMessage = $"Ο πελάτης '{name}' δημιουργήθηκε επιτυχώς.";
            }
            catch (Exception ex)
            {
                ErrorMessage = $"Σφάλμα κατά τη δημιουργία πελάτη: {ex.Message}";
            }

            return RedirectToPage();
        }

        public async Task<IActionResult> OnPostDeleteCustomerAsync(int id)
        {
            try
            {
                var customer = await _context.Customers
                    .Include(c => c.Machines)
                    .FirstOrDefaultAsync(c => c.Id == id);

                if (customer != null)
                {
                    if (customer.Machines != null && customer.Machines.Any())
                    {
                        _context.Clients.RemoveRange(customer.Machines);
                    }
                    _context.Customers.Remove(customer);
                    await _context.SaveChangesAsync();
                    SuccessMessage = "Ο πελάτης και τα μηχανήματά του διαγράφηκαν επιτυχώς.";
                }
                else
                {
                    ErrorMessage = "Ο πελάτης δεν βρέθηκε.";
                }
            }
            catch (Exception ex)
            {
                ErrorMessage = $"Σφάλμα κατά τη διαγραφή πελάτη: {ex.Message}";
            }

            return RedirectToPage();
        }

        public async Task<IActionResult> OnPostUpdateCustomerAsync(int id, string name, string notes)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                ErrorMessage = "Το όνομα πελάτη είναι υποχρεωτικό.";
                return RedirectToPage();
            }

            try
            {
                var customer = await _context.Customers.FindAsync(id);
                if (customer != null)
                {
                    customer.Name = name.Trim();
                    customer.Notes = notes?.Trim();
                    await _context.SaveChangesAsync();
                    SuccessMessage = $"Τα στοιχεία του πελάτη '{name}' ενημερώθηκαν επιτυχώς.";
                }
                else
                {
                    ErrorMessage = "Ο πελάτης δεν βρέθηκε.";
                }
            }
            catch (Exception ex)
            {
                ErrorMessage = $"Σφάλμα κατά την ενημέρωση του πελάτη: {ex.Message}";
            }

            return RedirectToPage();
        }

        private async Task<string> GenerateNextSerialNumberAsync()
        {
            var allSerials = await _context.ClientProfiles
                .Select(p => p.SerialNumber)
                .ToListAsync();

            int maxSeq = 0;
            var regex = new System.Text.RegularExpressions.Regex(@"^SN-01-(\d+)tms$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            foreach (var s in allSerials)
            {
                if (string.IsNullOrEmpty(s)) continue;
                var match = regex.Match(s.Trim());
                if (match.Success)
                {
                    if (int.TryParse(match.Groups[1].Value, out int seqVal))
                    {
                        if (seqVal > maxSeq)
                        {
                            maxSeq = seqVal;
                        }
                    }
                }
            }
            int nextSeq = maxSeq + 1;
            return $"SN-01-{nextSeq:D7}tms";
        }

        public async Task<IActionResult> OnPostAddMachineToCustomerAsync(int customerId, string machineName, string machineRole, string alias, string? connectionString)
        {
            if (string.IsNullOrWhiteSpace(machineName))
            {
                ErrorMessage = "Το όνομα μηχανήματος είναι υποχρεωτικό.";
                return RedirectToPage();
            }

            try
            {
                var customer = await _context.Customers.FindAsync(customerId);
                if (customer == null)
                {
                    ErrorMessage = "Ο πελάτης δεν βρέθηκε.";
                    return RedirectToPage();
                }

                var newClient = new ClientMachine
                {
                    ClientGuid = Guid.NewGuid().ToString().ToUpper(),
                    MachineName = machineName.Trim(),
                    MachineRole = machineRole ?? "Both",
                    ApiKey = GenerateRandomApiKey(),
                    TestApiKey = GenerateRandomApiKey(),
                    IsUpgradeEnabled = true,
                    RegistrationDate = DateTime.UtcNow,
                    CustomerId = customerId,
                    Alias = string.IsNullOrWhiteSpace(alias) ? machineName.Trim() : alias.Trim(),
                    Permissions = new AgentPermissions
                    {
                        CanOperatorViewLogs = true,
                        CanOperatorRunUpdates = false
                    },
                    LocalUsers = new List<AgentUser>
                    {
                        new AgentUser { Username = "admin", Password = "admin123", Role = "Admin" },
                        new AgentUser { Username = "tmsuser", Password = "tmsusr", Role = "Operator" }
                    }
                };

                bool isPath = false;
                if (!string.IsNullOrWhiteSpace(connectionString))
                {
                    var trimmed = connectionString.Trim();
                    isPath = trimmed.EndsWith(".ini", StringComparison.OrdinalIgnoreCase) ||
                             trimmed.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
                             trimmed.EndsWith(".config", StringComparison.OrdinalIgnoreCase) ||
                             trimmed.EndsWith(".xml", StringComparison.OrdinalIgnoreCase);
                }

                // Copy profiles from another machine of this customer if any exist
                var otherClient = await _context.Clients
                    .Include(c => c.Profiles)
                    .FirstOrDefaultAsync(c => c.CustomerId == customerId && c.Profiles.Any());

                if (otherClient != null)
                {
                    foreach (var oldProfile in otherClient.Profiles)
                    {
                        var clonedProfile = new ClientProfile
                        {
                            ProfileId = oldProfile.ProfileId,
                            ProfileName = oldProfile.ProfileName,
                            Afm = oldProfile.Afm,
                            SerialNumber = oldProfile.SerialNumber,
                            ActiveUsersCount = oldProfile.ActiveUsersCount,
                            TargetExeName = oldProfile.TargetExeName,
                            TargetFolder = oldProfile.TargetFolder,
                            Emails = oldProfile.Emails,
                            IsAuthorizedForUpdate = false,
                            IsPendingDelete = false,
                            ConnectionString = !string.IsNullOrWhiteSpace(connectionString) ? (isPath ? "" : connectionString.Trim()) : oldProfile.ConnectionString,
                            ConnectionStringType = !string.IsNullOrWhiteSpace(connectionString) ? (isPath ? "ConfigFile" : "Direct") : oldProfile.ConnectionStringType,
                            DbServer = !string.IsNullOrWhiteSpace(connectionString) ? (isPath ? "" : oldProfile.DbServer) : oldProfile.DbServer,
                            DbName = !string.IsNullOrWhiteSpace(connectionString) ? (isPath ? "" : oldProfile.DbName) : oldProfile.DbName,
                            DbUser = !string.IsNullOrWhiteSpace(connectionString) ? (isPath ? "" : oldProfile.DbUser) : oldProfile.DbUser,
                            DbPassword = !string.IsNullOrWhiteSpace(connectionString) ? (isPath ? "" : oldProfile.DbPassword) : oldProfile.DbPassword,
                            DbUseWindowsAuth = !string.IsNullOrWhiteSpace(connectionString) ? (isPath ? false : oldProfile.DbUseWindowsAuth) : oldProfile.DbUseWindowsAuth,
                            ConfigFilePath = !string.IsNullOrWhiteSpace(connectionString) ? (isPath ? connectionString.Trim() : "") : oldProfile.ConfigFilePath
                        };
                        newClient.Profiles.Add(clonedProfile);
                    }
                }
                else if (!string.IsNullOrWhiteSpace(connectionString))
                {
                    // No other machines exist, but they specified a connection string/path, so create a default profile
                    var defaultProfile = new ClientProfile
                    {
                        ProfileId = "1",
                        ProfileName = customer.Name,
                        TargetExeName = "TIMOLOGISI.exe",
                        Emails = "support@cleverdata.gr,l.taniskdis@cleverdata.gr,e.kordouli@cleverdata.gr",
                        IsAuthorizedForUpdate = false,
                        IsPendingDelete = false,
                        ConnectionString = isPath ? "" : connectionString.Trim(),
                        ConnectionStringType = isPath ? "ConfigFile" : "Direct",
                        ConfigFilePath = isPath ? connectionString.Trim() : "",
                        SerialNumber = await GenerateNextSerialNumberAsync()
                    };
                    newClient.Profiles.Add(defaultProfile);
                }

                _context.Clients.Add(newClient);
                await _context.SaveChangesAsync();
                SuccessMessage = $"Το μηχάνημα '{machineName}' προστέθηκε επιτυχώς στον πελάτη '{customer.Name}' με API Key: {newClient.ApiKey}";
            }
            catch (Exception ex)
            {
                ErrorMessage = $"Σφάλμα κατά την προσθήκη μηχανήματος: {ex.Message}";
            }

            return RedirectToPage();
        }

        public async Task<IActionResult> OnPostUpdateClientSettingsAsync(
            int id, 
            string machineName, 
            string machineRole, 
            bool isUpgradeEnabled, 
            bool canOperatorViewLogs, 
            bool canOperatorRunUpdates, 
            bool startWithWindows, 
            string alias, 
            int? customerId, 
            string selectedEnvironment,
            string apiKey,
            string? testApiKey,
            string? serverUrl,
            string? testServerUrl)
        {
            try
            {
                var client = await _context.Clients
                    .Include(c => c.Permissions)
                    .FirstOrDefaultAsync(c => c.Id == id);

                if (client == null)
                {
                    ErrorMessage = "Το μηχάνημα δεν βρέθηκε.";
                    return RedirectToPage();
                }

                if (!string.IsNullOrWhiteSpace(machineName))
                {
                    client.MachineName = machineName;
                }
                if (!string.IsNullOrWhiteSpace(machineRole))
                {
                    client.MachineRole = machineRole;
                }

                client.Alias = alias?.Trim();
                client.CustomerId = customerId;
                client.IsUpgradeEnabled = isUpgradeEnabled;
                client.StartWithWindows = startWithWindows;
                client.SelectedEnvironment = selectedEnvironment ?? "Production";

                client.ApiKey = apiKey?.Trim() ?? string.Empty;
                client.TestApiKey = testApiKey?.Trim();

                if (!string.IsNullOrWhiteSpace(serverUrl))
                {
                    var vResult = await _urlValidator.ValidateAsync(serverUrl, allowEmpty: true);
                    if (!vResult.IsValid)
                    {
                        ErrorMessage = $"❌ Αποτυχία ελέγχου Server URL: {vResult.ErrorMessage} Οι ρυθμίσεις του μηχανήματος δεν αποθηκεύτηκαν.";
                        return RedirectToPage();
                    }
                    client.ServerUrl = vResult.NormalizedUrl;
                }
                else
                {
                    client.ServerUrl = null;
                }

                if (!string.IsNullOrWhiteSpace(testServerUrl))
                {
                    var vResult = await _urlValidator.ValidateAsync(testServerUrl, allowEmpty: true);
                    if (!vResult.IsValid)
                    {
                        ErrorMessage = $"❌ Αποτυχία ελέγχου Test Server URL: {vResult.ErrorMessage} Οι ρυθμίσεις του μηχανήματος δεν αποθηκεύτηκαν.";
                        return RedirectToPage();
                    }
                    client.TestServerUrl = vResult.NormalizedUrl;
                }
                else
                {
                    client.TestServerUrl = null;
                }

                if (client.Permissions == null)
                {
                    client.Permissions = new AgentPermissions();
                }
                client.Permissions.CanOperatorViewLogs = canOperatorViewLogs;
                client.Permissions.CanOperatorRunUpdates = canOperatorRunUpdates;

                await _context.SaveChangesAsync();
                SuccessMessage = "Οι ρυθμίσεις του μηχανήματος ενημερώθηκαν επιτυχώς.";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in OnPostUpdateClientSettingsAsync");
                ErrorMessage = $"Σφάλμα κατά την ενημέρωση ρυθμίσεων πελάτη: {ex.Message}";
            }
            return RedirectToPage();
        }

        public async Task<IActionResult> OnPostRegenerateApiKeyAsync(int id)
        {
            try
            {
                var client = await _context.Clients.FindAsync(id);
                if (client == null)
                {
                    ErrorMessage = "Ο πελάτης δεν βρέθηκε.";
                    return RedirectToPage();
                }

                client.ApiKey = GenerateRandomApiKey();
                await _context.SaveChangesAsync();

                SuccessMessage = $"Νέο API Key για τον πελάτη '{client.MachineName}': {client.ApiKey}";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in OnPostRegenerateApiKeyAsync");
                ErrorMessage = $"Σφάλμα κατά τη δημιουργία API Key: {ex.Message}";
            }
            return RedirectToPage();
        }

        public async Task<IActionResult> OnPostAddAgentUserAsync(int clientMachineId, string username, string password, string role)
        {
            if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
            {
                ErrorMessage = "Το όνομα χρήστη και ο κωδικός είναι υποχρεωτικά.";
                return RedirectToPage();
            }

            try
            {
                var client = await _context.Clients
                    .Include(c => c.LocalUsers)
                    .FirstOrDefaultAsync(c => c.Id == clientMachineId);

                if (client == null)
                {
                    ErrorMessage = "Ο πελάτης δεν βρέθηκε.";
                    return RedirectToPage();
                }

                if (client.LocalUsers.Any(u => u.Username.ToLower() == username.ToLower()))
                {
                    ErrorMessage = $"Υπάρχει ήδη χρήστης με το όνομα '{username}' για αυτόν τον πελάτη.";
                    return RedirectToPage();
                }

                var newUser = new AgentUser
                {
                    ClientMachineId = clientMachineId,
                    Username = username,
                    Password = password, // Store plain-text or custom hashed for easy transfer/sync
                    Role = role ?? "Operator"
                };

                client.LocalUsers.Add(newUser);
                await _context.SaveChangesAsync();

                SuccessMessage = $"Ο χρήστης '{username}' προστέθηκε επιτυχώς.";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in OnPostAddAgentUserAsync");
                ErrorMessage = $"Σφάλμα κατά την προσθήκη χρήστη: {ex.Message}";
            }
            return RedirectToPage();
        }

        public async Task<IActionResult> OnPostDeleteAgentUserAsync(int userId)
        {
            try
            {
                var user = await _context.AgentUsers.FindAsync(userId);
                if (user != null)
                {
                    _context.AgentUsers.Remove(user);
                    await _context.SaveChangesAsync();
                    SuccessMessage = "Ο χρήστης του Agent διαγράφηκε επιτυχώς.";
                }
                else
                {
                    ErrorMessage = "Ο χρήστης δεν βρέθηκε.";
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in OnPostDeleteAgentUserAsync");
                ErrorMessage = $"Σφάλμα κατά τη διαγραφή χρήστη: {ex.Message}";
            }

            return RedirectToPage();
        }

        public async Task<IActionResult> OnPostAddClientProfileAsync(
            int clientMachineId,
            string profileId,
            string profileName,
            string afm,
            string serialNumber,
            int activeUsersCount,
            string connectionString,
            string connectionStringType,
            string dbServer,
            string dbName,
            string dbUser,
            string dbPassword,
            bool dbUseWindowsAuth,
            string configFilePath,
            string targetFolder,
            string targetExeName,
            string emails)
        {
            if (string.IsNullOrWhiteSpace(profileId) || string.IsNullOrWhiteSpace(profileName))
            {
                ErrorMessage = "Το ID Προφίλ και το Όνομα Εταιρείας είναι υποχρεωτικά.";
                return RedirectToPage();
            }

            try
            {
                var client = await _context.Clients
                    .Include(c => c.Profiles)
                    .FirstOrDefaultAsync(c => c.Id == clientMachineId);

                if (client == null)
                {
                    ErrorMessage = "Ο πελάτης δεν βρέθηκε.";
                    return RedirectToPage();
                }

                if (client.Profiles.Any(p => p.ProfileId.ToLower() == profileId.ToLower().Trim()))
                {
                    ErrorMessage = $"Υπάρχει ήδη εταιρεία με ID Προφίλ '{profileId}' για αυτόν τον πελάτη.";
                    return RedirectToPage();
                }

                string finalSerialNumber = serialNumber?.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(finalSerialNumber))
                {
                    finalSerialNumber = await GenerateNextSerialNumberAsync();
                }

                var newProfile = new ClientProfile
                {
                    ClientMachineId = clientMachineId,
                    ProfileId = profileId.Trim(),
                    ProfileName = profileName.Trim(),
                    Afm = afm?.Trim() ?? string.Empty,
                    SerialNumber = finalSerialNumber,
                    ActiveUsersCount = activeUsersCount,
                    ConnectionString = connectionString?.Trim() ?? string.Empty,
                    ConnectionStringType = connectionStringType?.Trim() ?? "Direct",
                    DbServer = dbServer?.Trim() ?? string.Empty,
                    DbName = dbName?.Trim() ?? string.Empty,
                    DbUser = dbUser?.Trim() ?? string.Empty,
                    DbPassword = dbPassword?.Trim() ?? string.Empty,
                    DbUseWindowsAuth = dbUseWindowsAuth,
                    ConfigFilePath = configFilePath?.Trim() ?? string.Empty,
                    TargetFolder = targetFolder?.Trim() ?? string.Empty,
                    TargetExeName = string.IsNullOrWhiteSpace(targetExeName) ? "TIMOLOGISI.exe" : targetExeName.Trim(),
                    Emails = emails?.Trim() ?? string.Empty,
                    IsAuthorizedForUpdate = false,
                    IsPendingDelete = false
                };

                client.Profiles.Add(newProfile);
                await _context.SaveChangesAsync();

                SuccessMessage = $"Η εταιρεία '{profileName}' προστέθηκε επιτυχώς.";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in OnPostAddClientProfileAsync");
                ErrorMessage = $"Σφάλμα κατά την προσθήκη εταιρείας: {ex.Message}";
            }
            return RedirectToPage();
        }

        public async Task<IActionResult> OnPostSaveClientProfileSettingsAsync(
            int editProfileId,
            string profileName,
            string afm,
            string serialNumber,
            int activeUsersCount,
            string connectionString,
            string connectionStringType,
            string dbServer,
            string dbName,
            string dbUser,
            string dbPassword,
            bool dbUseWindowsAuth,
            string configFilePath,
            string targetFolder,
            string targetExeName,
            string emails)
        {
            try
            {
                var profile = await _context.ClientProfiles.FindAsync(editProfileId);
                if (profile == null)
                {
                    ErrorMessage = "Η εταιρεία δεν βρέθηκε.";
                    return RedirectToPage();
                }

                profile.ProfileName = profileName?.Trim() ?? string.Empty;
                profile.Afm = afm?.Trim() ?? string.Empty;
                profile.SerialNumber = serialNumber?.Trim() ?? string.Empty;
                profile.ActiveUsersCount = activeUsersCount;
                profile.ConnectionString = connectionString?.Trim() ?? string.Empty;
                profile.ConnectionStringType = connectionStringType?.Trim() ?? "Direct";
                profile.DbServer = dbServer?.Trim() ?? string.Empty;
                profile.DbName = dbName?.Trim() ?? string.Empty;
                profile.DbUser = dbUser?.Trim() ?? string.Empty;
                profile.DbPassword = dbPassword?.Trim() ?? string.Empty;
                profile.DbUseWindowsAuth = dbUseWindowsAuth;
                profile.ConfigFilePath = configFilePath?.Trim() ?? string.Empty;
                profile.TargetFolder = targetFolder?.Trim() ?? string.Empty;
                profile.TargetExeName = targetExeName?.Trim() ?? "TIMOLOGISI.exe";
                profile.Emails = emails?.Trim() ?? string.Empty;

                await _context.SaveChangesAsync();
                SuccessMessage = $"Οι αλλαγές για την εταιρεία '{profile.ProfileName}' αποθηκεύτηκαν επιτυχώς.";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in OnPostSaveClientProfileSettingsAsync");
                ErrorMessage = $"Σφάλμα κατά την αποθήκευση αλλαγών εταιρείας: {ex.Message}";
            }
            return RedirectToPage();
        }

        public async Task<IActionResult> OnPostDeleteClientProfileAsync(int profileId)
        {
            try
            {
                var profile = await _context.ClientProfiles.FindAsync(profileId);
                if (profile != null)
                {
                    profile.IsPendingDelete = true;
                    await _context.SaveChangesAsync();
                    SuccessMessage = $"Ζητήθηκε η διαγραφή της εταιρείας '{profile.ProfileName}'. Θα διαγραφεί μόλις συγχρονίσει ο Agent.";
                }
                else
                {
                    ErrorMessage = "Η εταιρεία δεν βρέθηκε.";
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in OnPostDeleteClientProfileAsync");
                ErrorMessage = $"Σφάλμα κατά τη διαγραφή εταιρείας: {ex.Message}";
            }
            return RedirectToPage();
        }

        private string GenerateRandomApiKey()
        {
            return "TMS-KEY-" + Guid.NewGuid().ToString("N").Substring(0, 16).ToUpper();
        }
    }
}
