# Οδηγός Δημοσίευσης & Ενημέρωσης Παραγωγικού Server (`tmsagent.cdgr.dev` / `hermes`)

Αυτός ο οδηγός περιγράφει βήμα-βήμα την ακριβή διαδικασία για να ανεβάζεις μια νέα έκδοση του **TMS Central Server & Agent** από τον τοπικό σου υπολογιστή (Windows) στον παραγωγικό server **`hermes`** (`https://tmsagent.cdgr.dev`), ο οποίος τρέχει σε Docker.

> [!IMPORTANT]
> Η βάση δεδομένων παραγωγής (`./data/central.db`) και ο φάκελος πακέτων (`/mnt/HC_Volume_106510553/tmsagent/packages`) στον `hermes` βρίσκονται σε Docker volumes έξω από το container. Με τα παρακάτω βήματα **δεν διαγράφονται και δεν αλλοιώνονται** τα δεδομένα πελατών.

---

## Προαπαιτούμενα
* Είσοδος στον τοπικό φάκελο του έργου στα Windows:
  ```powershell
  cd "C:\Users\Administrator\OneDrive - CLEVER DATA\sources\repos\Tms_Agent"
  ```
* Ανοιχτό **Docker Desktop** στα Windows (συνδεδεμένο στο registry `cdgr.dev`).
* Ενεργό **Tailscale** στα Windows (για σύνδεση στον `hermes` ως `root@hermes`).

---

## Βήμα 1: Προετοιμασία Νέας Έκδοσης στον Κώδικα (π.χ. `1.5.103`)

Πριν το build, έλεγξε τους κανόνες έκδοσης (3-επίπεδη μορφή `X.Y.Z`, ρητό `Αφορά: Server`, `Client` ή `Server & Client`):

1. **`Tms.Agent.Core\AgentVersionInfo.cs`**
   Ενημέρωσε την έκδοση (γίνεται και αυτόματα από το `publish-update.ps1` στο Βήμα 2):
   ```csharp
   public const string Version = "1.5.103";
   ```
2. **`Tms.CentralManagement\Program.cs`**
   Πρόσθεσε ένα νέο μπλοκ seeding για την έκδοση `1.5.103` (όπως το μπλοκ της `1.5.102`), με:
   * `VersionNumber = "1.5.103"`
   * `BinaryFileUrl = "/packages/app_1.5.103.zip"`
   * `TargetType = "System"`, `IsActive = true`, `IsCurrent = true`
   * Περιγραφή & `ReleaseNotes` που ξεκινούν ρητά με `Αφορά: Server`, `Αφορά: Client` ή `Αφορά: Server & Client`.
3. **`project_handbook.md`**
   Πρόσθεσε τη νέα έκδοση στην ενότητα **5. Changelog / Ιστορικό Εκδόσεων**.

*(Προαιρετικά, τρέξε tests πριν προχωρήσεις: `dotnet test Tms.Agent.Tests\Tms.Agent.Tests.csproj`.)*

---

## Βήμα 2: Πακετάρισμα του Agent (`app_X.Y.Z.zip`)

Άνοιξε PowerShell στον φάκελο `Tms_Agent` και εκτέλεσε:

```powershell
.\publish-update.ps1 -Version 1.5.103 -ScopeChoice 3
```
*(Επιλογές `-ScopeChoice`: `1` = Server, `2` = Client, `3` = Server & Client)*

Η εντολή αυτή θα κάνει publish τον WPF Agent και θα δημιουργήσει το `app_1.5.103.zip` στους φακέλους:
* `packages\app_1.5.103.zip`
* `PublishAndSetup\app_1.5.103.zip`
* `Tms.CentralManagement\wwwroot\packages\app_1.5.103.zip`

Αν άλλαξε και ο Agent (Client), τρέξε επίσης για να ενημερωθεί το αυτόνομο Setup (τόσο ο φάκελος `AgentSetup\` όσο και το μονό εκτελέσιμο `TmsAgentSetup_vX.Y.Z.exe`):
```powershell
.\publish-agent-setup.ps1
```

---

## Βήμα 3: Git Commit & Push στο GitHub

Κάνε commit και push **μόνο** τα αρχεία κώδικα και τεκμηρίωσης (όχι το `packages/`, `PublishAndSetup/SelfContainedAgent*` ή `.db` αρχεία):

```powershell
git status -s
git add Tms.Agent.Core/ Tms.Agent.Wpf/ Tms.CentralManagement/ Tms.Shared/ Tms.Agent.Tests/ project_handbook.md
git commit -m "feat(v1.5.103): Server & Client - Περιγραφή αλλαγών"
git push origin main
```

---

## Βήμα 4: Χτίσιμο & Ανέβασμα της Docker Εικόνας (`cdgr.dev/tms-agent:latest`)

Από το ίδιο PowerShell στα Windows:

1. Χτίσε τη νέα Docker εικόνα τοπικά (ταυτόχρονα ενημερώνει και το τοπικό `http://localhost:5007`):
   ```powershell
   docker compose up --build -d
   ```
2. Κάνε tag την εικόνα που μόλις χτίστηκε (`tms_agent-tms-server:latest`) ως `cdgr.dev/tms-agent:latest` και ανέβασέ τη στο registry:
   ```powershell
   docker tag tms_agent-tms-server:latest cdgr.dev/tms-agent:latest
   docker push cdgr.dev/tms-agent:latest
   ```

---

## Βήμα 5: Μεταφορά του `app_X.Y.Z.zip` στον `hermes`

Ο φάκελος `packages/` **δεν** βρίσκεται μέσα στην Docker εικόνα — ο `hermes` διαβάζει τα `.zip` από το **`/mnt/HC_Volume_106510553/tmsagent/packages/`**.

Μετάφερε το αρχείο `packages\app_1.5.103.zip` στον `hermes` μέσα στο `/mnt/HC_Volume_106510553/tmsagent/packages/`:

* **Τρόπος Α (FTP / WinSCP):** Ανέβασέ το στον φάκελο `/mnt/HC_Volume_106510553/tmsagent/packages/`.
* **Τρόπος Β (`scp` από PowerShell μέσω Tailscale):**
  ```powershell
  scp "C:\Users\Administrator\OneDrive - CLEVER DATA\sources\repos\Tms_Agent\packages\app_1.5.103.zip" root@hermes:/mnt/HC_Volume_106510553/tmsagent/packages/
  ```
  > [!NOTE]
  > Χρησιμοποιείς πάντα **`root@hermes`** (όχι σκέτο `hermes`, γιατί το Tailscale SSH απορρίπτει το Windows username, και όχι δημόσια IP στη θύρα 22).

---

## Βήμα 6: Ενημέρωση & Επανεκκίνηση του Container στον `hermes`

1. Συνδέσου στον `hermes`:
   ```powershell
   ssh root@hermes
   ```
2. Μπες στον φάκελο deployment:
   ```bash
   cd /root/deployments/tmsagent
   ```
3. Βεβαιώσου ότι το νέο `.zip` βρίσκεται στη σωστή θέση:
   ```bash
   ls -lh /mnt/HC_Volume_106510553/tmsagent/packages/app_1.5.10*
   ```
4. Τράβηξε τη νέα εικόνα και επανεκκίνησε το container:
   ```bash
   docker compose pull && docker compose up -d
   ```
5. Προαιρετικά, δες τα logs εκκίνησης:
   ```bash
   docker logs -n 30 tms-server
   ```

---

## Βήμα 7: Τελικός Έλεγχος (Υποχρεωτικός)

Πριν περιμένεις τους Agents, έλεγξε στον browser (ή με `Invoke-RestMethod`):

1. **Έκδοση API:** Άνοιξε `https://tmsagent.cdgr.dev/api/updates/ping`
   * Πρέπει να επιστρέφει `"status": "ok"` και `"version": "1.5.103"`.
2. **Διαθεσιμότητα Πακέτου:** Δοκίμασε `https://tmsagent.cdgr.dev/packages/app_1.5.103.zip`
   * Πρέπει να κατεβαίνει κανονικά (`200 OK`, **όχι `404`**).
3. **Αυτόματη Αναβάθμιση Agents:** Εντός ~2 λεπτών, οι online Agents θα ανιχνεύσουν τη νέα έκδοση και θα αναβαθμιστούν αυτόματα.

---

## Γρήγορη Αντιμετώπιση Προβλημάτων

| Σύμπτωμα | Αιτία | Λύση |
| :--- | :--- | :--- |
| Το `ping` δείχνει την παλιά έκδοση | Το container δεν τράβηξε τη νέα εικόνα ή δεν έγινε `docker push` | Ξανατρέξε στα Windows `docker tag` + `docker push` και στον hermes `docker compose pull && docker compose up -d` |
| Το `/packages/app_X.Y.Z.zip` δίνει `404` | Το `.zip` λείπει από το volume του hermes | Ανέβασε το `.zip` στο `/mnt/HC_Volume_106510553/tmsagent/packages/` |
| `scp` / `ssh` λέει `tailnet policy does not permit...` | Παραλείφθηκε το `root@` | Χρησιμοποίησε `root@hermes` |
| `scp` στη δημόσια IP κάνει `Connection timed out` | Η θύρα 22 είναι κλειστή εξωτερικά | Χρησιμοποίησε `root@hermes` μέσω Tailscale |
| Το `http://localhost:5007` δείχνει παλιά έκδοση | Το τοπικό Docker container δεν ξαναχτίστηκε | Τρέξε τοπικά `docker compose up --build -d` |
