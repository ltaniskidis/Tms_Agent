---
name: tms-agent-ops
description: >-
  Project runbook and operational skill for Tms_Agent (TMS Central Server & WPF Agent).
  Use when implementing fixes, bumping 3-level releases, running offline tests/builds,
  packaging app_X.Y.Z.zip & AgentSetup, deploying Docker updates to production (hermes / tmsagent.cdgr.dev),
  or troubleshooting Client/Server update sync and Windows 7 TLS issues.
---

# TMS Agent — Project Operations & Release Skill

Αυτό το skill συγκεντρώνει τους κανόνες ανάπτυξης, τις εντολές ελέγχου και την πλήρη διαδικασία έκδοσης & παραγωγικής δημοσίευσης για το repository `Tms_Agent`.

---

## 1. Απαράβατοι Κανόνες (Regression Prevention)

1. **Μορφή Έκδοσης & Scope:**
   * Κάθε έκδοση πρέπει να είναι **3 επιπέδων** (`X.Y.Z`, π.χ. `1.5.103`).
   * Σε περιγραφή, `Program.cs` seeding και `ReleaseNotes` καταγράφεται ρητά εάν αφορά **`Server`**, **`Client`** ή **`Server & Client`**.
2. **`tms_version.txt`:**
   * Γράφεται **μόνο** κατά την πραγματική αποσυμπίεση (unzip) του πακέτου αναβάθμισης στον φάκελο της εφαρμογής.
   * **Ποτέ** στον συγχρονισμό ρυθμίσεων (`ConfigCommands`) σε `Client`-role μηχανήματα.
3. **Ειδοποιήσεις & Μη-Βίαιη Αναβάθμιση ERP:**
   * Όταν εκτελείται με `--startup` (`IsSilentMode = true`), απαγορεύονται `MessageBox.Show` και modal dialogs (πλην ρητής αλληλεπίδρασης μετά από κλικ στο **«Εκτέλεση»** & login).
   * Για εκκρεμείς εκδόσεις ERP, προβάλλεται **πάντα** το μη-δεσμευτικό `NotificationWindow` σε **όλους** τους σταθμούς (`Server`/`Both` & `Client`), είτε ο Agent είναι στο System Tray είτε ανοιχτός ([UpdateNotificationPlanner.cs](../../../Tms.Agent.Core/Services/UpdateNotificationPlanner.cs)).
   * **Απαγορεύεται** η αυτόματη σιωπηλή αναβάθμιση ERP / βίαιο `Process.Kill()` του `TIMOLOGISI.exe` εν ώρα εργασίας — η αναβάθμιση ERP ξεκινά **μόνο** όταν ο χρήστης πατήσει «Εκτέλεση» (ή χειροκίνητα από το Panel).
   * Μόνο πριν την πραγματική εξαγωγή αρχείων (αφού πατήσει ο χρήστης Εκτέλεση) τερματίζονται οι διεργασίες `TIMOLOGISI.exe` για αποφυγή file locks.
   * Ο Agent κάνει self-upgrade αυτόματα (`--service` / `--startup`) και επανεκκινεί πάντα με `--startup`.
4. **Ρόλος `Client` vs `Server`/`Both`:**
   * `Client` δεν εκτελεί SQL scripts (ούτε SQL script preview στον Wizard) και δεν διαβάζει τοπικά τη βάση.
   * Για εκτέλεση SQL scripts από τερματικό, το μηχάνημα πρέπει να έχει ρόλο `Both` ή `SqlServer` με πρόσβαση στη θύρα `1433`.
5. **Ασφάλεια, Central Dashboard & Setup Installer:**
   * Οι κωδικοί SQL μασκάρονται στα UI πεδία (`PasswordBox` / `MaskedEditConnectionString`) και logs (`LocalProfile.MaskConnectionStringPassword`) για μη-`Owner` χρήστες.
   * Κάθε νέο μηχάνημα συγχρονίζει αυτόματα τους `admin` / `tmsuser`.
   * Στη σελίδα **Διαχείριση Πελατών** (`Clients.cshtml`), η κεφαλίδα κάθε πελάτη χρωματίζεται δυναμικά μέσω `CustomerErpStatusHelper` (Πράσινο = όλοι οι υπολογιστές/εταιρίες ενημερωμένοι, Πορτοκαλί = μερική ενημέρωση, Κόκκινο = κανένας).
   * Το `.\publish-agent-setup.ps1` παράγει τόσο το `PublishAndSetup\AgentSetup\` όσο και το αυτόνομο μονό εκτελέσιμο **`PublishAndSetup\TmsAgentSetup_vX.Y.Z.exe`** (`AgentInstallHelper.CopyAgentFilesForInstall`).

---

## 2. Εντολές Ελέγχου (Tests & Release Build)

Σε περιβάλλοντα με περιορισμένα δικαιώματα %TEMP% ή shared compilation, τρέχε πάντα με τοπικό scratch `TEMP`/`TMP`:

```powershell
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
dotnet test Tms.Agent.Tests\Tms.Agent.Tests.csproj --no-restore --disable-build-servers -p:UseSharedCompilation=false -p:NuGetAudit=false -m:1 --filter "FullyQualifiedName~AgentInstallHelperTests|FullyQualifiedName~CustomerErpStatusHelperTests|FullyQualifiedName~UpdateNotificationPlannerTests|FullyQualifiedName~UpdatesControllerClientSyncTests|FullyQualifiedName~UpdateEngineDownloadTests|FullyQualifiedName~LocalProfileMaskingTests|FullyQualifiedName~ServerUrlValidatorTests"
dotnet build Tms.Agent.Wpf\Tms.Agent.Wpf.csproj -c Release --no-restore --disable-build-servers -p:UseSharedCompilation=false -p:NuGetAudit=false -m:1
dotnet build Tms.CentralManagement\Tms.CentralManagement.csproj -c Release --no-restore --disable-build-servers -p:UseSharedCompilation=false -p:NuGetAudit=false -m:1
```

*(Σημείωση: 3 tests στο `UpdateEngineTests.cs` απαιτούν ενεργό τοπικό server στο `http://localhost:5007`· τα offline unit tests καλύπτονται από το παραπάνω filter.)*

---

## 3. Ροή Δημοσίευσης Νέας Έκδοσης & Deploy στον `hermes`

Ακολούθησε τα αναλυτικά βήματα του [production_deploy_guide.md](../../../production_deploy_guide.md):

1. **Αλλαγή Έκδοσης & Seeding:**
   * Ενημέρωσε το `Tms.Agent.Core\AgentVersionInfo.cs` (`Version = "X.Y.Z"`).
   * Πρόσθεσε seeding block στο `Tms.CentralManagement\Program.cs` (`VersionNumber = "X.Y.Z"`, `BinaryFileUrl = "/packages/app_X.Y.Z.zip"`, `TargetType = "System"`, ρητό scope).
   * Καταχώρησε την έκδοση στο `project_handbook.md` (Changelog).
2. **Πακετάρισμα:**
   ```powershell
   .\publish-update.ps1 -Version X.Y.Z -ScopeChoice 2   # 1=Server, 2=Client, 3=Server & Client
   .\publish-agent-setup.ps1                           # Υποχρεωτικό: ενημερώνει AgentSetup/ & TmsAgentSetup_vX.Y.Z.exe
   ```
   *(Για αποφυγή file locks στο `OneDrive`, το `publish-update.ps1` χρησιμοποιεί `C:\TmsTempUpdate`.)*
3. **Git Commit & Push (μόνο κώδικας & τεκμηρίωση):**
   ```powershell
   git add Tms.Agent.Core/ Tms.Agent.Wpf/ Tms.CentralManagement/ Tms.Shared/ Tms.Agent.Tests/ .agents/ project_handbook.md
   git commit -m "feat(vX.Y.Z): Client - Σύντομη περιγραφή"
   git push origin main
   ```
4. **Docker Build/Push & Deploy στον `hermes` (`https://tmsagent.cdgr.dev`):**
   ```powershell
   docker compose up --build -d
   docker tag tms_agent-tms-server:latest cdgr.dev/tms-agent:latest
   docker push cdgr.dev/tms-agent:latest
   scp "C:\Users\Administrator\OneDrive - CLEVER DATA\sources\repos\Tms_Agent\packages\app_X.Y.Z.zip" root@hermes:/mnt/HC_Volume_106510553/tmsagent/packages/
   ssh root@hermes "cd /root/deployments/tmsagent && docker compose pull && docker compose up -d"
   ```
   * **Προσοχή SSH/SCP:** Πάντα **`root@hermes`** μέσω Tailscale (ποτέ σκέτο `hermes`, ποτέ public port 22).
   * Το volume `/mnt/HC_Volume_106510553/tmsagent/packages/` περιέχει όλα τα `.zip` (τα πακέτα **δεν** μπαίνουν μέσα στο image).

---

## 4. Υποχρεωτική Επαλήθευση Μετά το Deploy

1. `Invoke-RestMethod "https://tmsagent.cdgr.dev/api/updates/ping"` → `"status": "ok"`, `"version": "X.Y.Z"`.
2. Έλεγχος `https://tmsagent.cdgr.dev/packages/app_X.Y.Z.zip` → **`200 OK`** (ποτέ `404`).
3. Προαιρετικά για διάγνωση πελάτη: `GET https://tmsagent.cdgr.dev/api/updates/admin/clients`.

---

## 5. Αναφορές Έργου

* [Αρχιτεκτονική & Changelog](../../../project_handbook.md)
* [Οδηγός Δημοσίευσης Παραγωγής (`hermes`)](../../../production_deploy_guide.md)
* [Οδηγός Windows 7 TLS 1.2 & ISRG Root X1](../../../win7_tls_setup_guide.md)
