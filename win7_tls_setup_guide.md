# Οδηγός Σύνδεσης Windows 7 Agents στο Παραγωγικό Περιβάλλον (`https://tmsagent.cdgr.dev`)

Οι παλαιότερες εκδόσεις των Windows (π.χ. **Windows 7 SP1**) αποτυγχάνουν να συνδεθούν στο `https://tmsagent.cdgr.dev` επειδή:
1. Δεν έχουν εγκατεστημένο το Root Certificate του Let's Encrypt (**`ISRG Root X1`**).
2. Έχουν απενεργοποιημένο εξ ορισμού το πρωτόκολλο **TLS 1.2** (που απαιτεί το Traefik / HTTPS).

Ακολούθησε τα παρακάτω βήματα **μία φορά** σε κάθε Windows 7 μηχάνημα.

---

## Βήμα 1: Αρχεία προς Λήψη (Downloads)

*(Αν το Windows 7 PC δεν μπορεί να ανοίξει σύγχρονα HTTPS sites από τον browser του, κατέβασε τα 2 αρχεία από το δικό σου PC και μετέφερέ τα με AnyDesk/RustDesk/USB.)*

1. **Microsoft Update `KB3140245` (υποστήριξη TLS 1.1 / 1.2 στα Windows 7 SP1):**
   * Επίσημο link Microsoft Update Catalog:  
     https://www.catalog.update.microsoft.com/search.aspx?q=kb3140245
   * Επίλεξε το πακέτο ανάλογα με την αρχιτεκτονική των Windows 7:
     * **64-bit:** `Update for Windows 7 for x64-based Systems (KB3140245)`
     * **32-bit (x86):** `Update for Windows 7 (KB3140245)`
2. **Root Certificate Let's Encrypt (`ISRG Root X1`):**
   * Απευθείας λήψη (`.der`):  
     https://letsencrypt.org/certs/isrgrootx1.der
   * *(Επίσημη σελίδα πιστοποιητικών Let's Encrypt: https://letsencrypt.org/certs/)*

> [!NOTE]
> Η Microsoft έχει αποσύρει το παλιό αυτοματοποιημένο εργαλείο `MicrosoftEasyFix51044.msi`. Οι ρυθμίσεις του γίνονται ισοδύναμα με τα registry κλειδιά στο Βήμα 3.

---

## Βήμα 2: Εγκατάσταση Update & Πιστοποιητικού

1. Εκτέλεσε το `.msu` αρχείο του **`KB3140245`** *(αν εμφανίσει ότι είναι ήδη εγκατεστημένο, προχώρα κανονικά στο επόμενο βήμα)*.
2. Άνοιξε **Γραμμή Εντολών (CMD) ως Διαχειριστής (Run as administrator)** και εγκατέστησε το `isrgrootx1.der` στο Trusted Root Store:
   ```cmd
   certutil -addstore -f "ROOT" "C:\διαδρομή\isrgrootx1.der"
   ```
   *(Εναλλακτικά: διπλό κλικ στο `isrgrootx1.der` → **Εγκατάσταση Πιστοποιητικού** → **Τοπικός Υπολογιστής (Local Machine)** → **Τοποθέτηση όλων των πιστοποιητικών στον ακόλουθο χώρο αποθήκευσης** → **Αξιόπιστες αρχές έκδοσης πιστοποιητικών ρίζας / Trusted Root Certification Authorities**.)*

---

## Βήμα 3: Ενεργοποίηση TLS 1.2 στη Registry

### Τρόπος Α: Με εντολές CMD (στο ίδιο CMD ως Διαχειριστής)
Αντίγραψε και εκτέλεσε τις παρακάτω 6 εντολές:

```cmd
reg add "HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Internet Settings\WinHttp" /v DefaultSecureProtocols /t REG_DWORD /d 0x00000aa8 /f
reg add "HKLM\SOFTWARE\Wow6432Node\Microsoft\Windows\CurrentVersion\Internet Settings\WinHttp" /v DefaultSecureProtocols /t REG_DWORD /d 0x00000aa8 /f
reg add "HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Internet Settings" /v SecureProtocols /t REG_DWORD /d 0x00000a80 /f
reg add "HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Internet Settings" /v SecureProtocols /t REG_DWORD /d 0x00000a80 /f
reg add "HKLM\SYSTEM\CurrentControlSet\Control\SecurityProviders\SCHANNEL\Protocols\TLS 1.2\Client" /v Enabled /t REG_DWORD /d 1 /f
reg add "HKLM\SYSTEM\CurrentControlSet\Control\SecurityProviders\SCHANNEL\Protocols\TLS 1.2\Client" /v DisabledByDefault /t REG_DWORD /d 0 /f
```

### Τρόπος Β: Ως αρχείο `.reg` (π.χ. `win7_tls12.reg` με διπλό κλικ)
```reg
Windows Registry Editor Version 5.00

[HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Internet Settings\WinHttp]
"DefaultSecureProtocols"=dword:00000aa8

[HKEY_LOCAL_MACHINE\SOFTWARE\Wow6432Node\Microsoft\Windows\CurrentVersion\Internet Settings\WinHttp]
"DefaultSecureProtocols"=dword:00000aa8

[HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Internet Settings]
"SecureProtocols"=dword:00000a80

[HKEY_CURRENT_USER\SOFTWARE\Microsoft\Windows\CurrentVersion\Internet Settings]
"SecureProtocols"=dword:00000a80

[HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\SecurityProviders\SCHANNEL\Protocols\TLS 1.2\Client]
"Enabled"=dword:00000001
"DisabledByDefault"=dword:00000000
```

---

## Βήμα 4: Επανεκκίνηση & Έλεγχος

1. Κάνε **Επανεκκίνηση (Restart)** του υπολογιστή (υποχρεωτικό για να ενεργοποιηθούν οι αλλαγές του `SChannel` / TLS 1.2).
2. Άνοιξε τον TMS Agent (ή τις ρυθμίσεις), όρισε Production URL **`https://tmsagent.cdgr.dev`** με το Production API Key του μηχανήματος και πάτα **Έλεγχος Σύνδεσης**.

---

## Εναλλακτική Λύση (αν κάποιο πολύ παλιό PC αποτυγχάνει στο HTTPS cipher suite)
Αν παρ' όλα αυτά κάποιο παλιό Windows 7 PC συνεχίζει να απορρίπτεται στο TLS handshake (π.χ. λόγω ECDSA/TLS cipher του Traefik), η εναλλακτική είναι να εκτεθεί στον `hermes` ένα ξεχωριστό HTTP endpoint (π.χ. port `5007` ή dedicated Traefik HTTP router μόνο για `/api` και `/packages`) και να ρυθμιστεί ο Server ώστε να μην ανακατευθύνει το συγκεκριμένο μηχάνημα σε `https://`.
