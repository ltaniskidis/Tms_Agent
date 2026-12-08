# PowerShell Script to Publish the TMS Agent Setup Package

Write-Host "=============================================" -ForegroundColor Cyan
Write-Host "TMS Agent Setup Publisher" -ForegroundColor Cyan
Write-Host "=============================================" -ForegroundColor Cyan

$currentDir = Get-Location
$publishDir = Join-Path $currentDir "PublishAndSetup"
$agentSetupDir = Join-Path $publishDir "AgentSetup"

Write-Host "Creating output folder for Agent Setup..." -ForegroundColor Yellow
if (!(Test-Path $agentSetupDir)) {
    New-Item -ItemType Directory -Path $agentSetupDir | Out-Null
}

$agentDir = Join-Path $publishDir "Agent"
if (!(Test-Path $agentDir)) {
    New-Item -ItemType Directory -Path $agentDir | Out-Null
}

Write-Host "Publishing WPF Agent (win-x64, Self-Contained) to AgentSetup..." -ForegroundColor Yellow
& "C:\Program Files\dotnet\dotnet.exe" publish Tms.Agent.Wpf\Tms.Agent.Wpf.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o $agentSetupDir

Write-Host "Publishing WPF Agent (win-x64, Self-Contained) to Agent..." -ForegroundColor Yellow
& "C:\Program Files\dotnet\dotnet.exe" publish Tms.Agent.Wpf\Tms.Agent.Wpf.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o $agentDir

# Read current Agent version to name single-file standalone installer exe
$agentVersionFile = Join-Path $currentDir "Tms.Agent.Core\AgentVersionInfo.cs"
$versionMatch = Select-String -Path $agentVersionFile -Pattern 'public const string Version = "([^"]+)";'
$agentVersion = if ($versionMatch) { $versionMatch.Matches[0].Groups[1].Value } else { "latest" }
$singleFileTempDir = "C:\TmsTempSingleSetup"
if (Test-Path $singleFileTempDir) { Remove-Item -Recurse -Force $singleFileTempDir -ErrorAction SilentlyContinue }
New-Item -ItemType Directory -Path $singleFileTempDir | Out-Null

Write-Host "Publishing single-file standalone installer TmsAgentSetup_v$agentVersion.exe..." -ForegroundColor Yellow
& "C:\Program Files\dotnet\dotnet.exe" publish Tms.Agent.Wpf\Tms.Agent.Wpf.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:IncludeAllContentForSelfExtract=true -o $singleFileTempDir
$singleExeSource = Join-Path $singleFileTempDir "Tms.Agent.Wpf.exe"
$singleExeDest = Join-Path $publishDir "TmsAgentSetup_v$agentVersion.exe"
if (Test-Path $singleExeSource) {
    Copy-Item -Path $singleExeSource -Destination $singleExeDest -Force
}
if (Test-Path $singleFileTempDir) { Remove-Item -Recurse -Force $singleFileTempDir -ErrorAction SilentlyContinue }

# Write ReadMe file
$readmeContent = @"
======================================================================
TMS AGENT - ΟΔΗΓΟΣ ΕΓΚΑΤΑΣΤΑΣΗΣ (SETUP GUIDE)
======================================================================

Αυτός ο φάκελος περιέχει το εκτελέσιμο αρχείο για την εγκατάσταση του Agent:

1. ΕΚΤΕΛΕΣΙΜΟ ΕΓΚΑΤΑΣΤΑΣΗΣ:
   ---------------------------------
   - Αυτόνομο μονό αρχείο (Setup EXE): TmsAgentSetup_v$agentVersion.exe (στον φάκελο PublishAndSetup).
   - Εναλλακτικά πλήρης φάκελος: AgentSetup\Tms.Agent.Wpf.exe.
   - Και τα δύο είναι FULLY SELF-CONTAINED. Δεν χρειάζεται εγκατάσταση .NET SDK ή Runtime στον υπολογιστή του πελάτη.
   - Απλά αντιγράψτε το 'TmsAgentSetup_v$agentVersion.exe' στο μηχάνημα του πελάτη και εκτελέστε το με διπλό κλικ (Setup Wizard -> εγκατάσταση στο Program Files (x86)\TmsAgent).
   - Ο Agent θα ελαχιστοποιηθεί αυτόματα στο System Tray (κάτω δεξιά).

2. ΑΥΤΟΜΑΤΗ ΕΚΚΙΝΗΣΗ & ΠΑΡΑΚΑΜΨΗ UAC
   ---------------------------------
   - Κατά την πρώτη εκκίνηση, ο Agent εγγράφεται αυτόματα στο Task Scheduler των Windows (Χρονοδιάγραμμα Εργασιών) με όνομα "TmsAgent".
   - Αυτό επιτρέπει στον Agent να εκκινείται αυτόματα κατά τη σύνδεση του χρήστη (on logon) με τα υψηλότερα δικαιώματα (Highest privileges), παρακάμπτοντας τα ενοχλητικά μηνύματα UAC των Windows.
   - Υποστηρίζει την παράμετρο '--startup' για σιωπηλή εκκίνηση απευθείας στο System Tray.

======================================================================
"@

$readmePath = Join-Path $agentSetupDir "ReadMe_AgentSetup.txt"
Set-Content -Path $readmePath -Value $readmeContent -Encoding utf8

Write-Host "=============================================" -ForegroundColor Green
Write-Host "Agent setup publish completed successfully!" -ForegroundColor Green
Write-Host "Standalone Setup EXE: $singleExeDest" -ForegroundColor Green
Write-Host "Output folder: $agentSetupDir" -ForegroundColor Green
Write-Host "=============================================" -ForegroundColor Green
