# T03 — Spike Ionic Android e autenticazione HTTPS

29 novembre 2026 · M0 · R-02, R-03, R-12 · base `d8cdcce` · worktree `codex/m0-preflight`. Revisione del coordinatore in attesa.

**T03 BLOCKED.** ADB ufficiale 37.0.3 ha restituito zero device, con exit code 0 in due rilevazioni. Anche la ricerca Windows di periferiche Android/ADB/Fastboot/MTP presenti ha restituito zero risultati. Il percorso completo richiede un telefono autorizzato con debugging USB. G0b resta bloccato per la prova Android.

## Matrice verificata

| Componente | Pin nello spike |
|---|---|
| Node / npm | 26.13.0 / 11.20.0 |
| Angular / Angular CLI e build / TypeScript / RxJS | 22.3.0 / 22.3.0 / 6.0.3 / 7.8.2 |
| Ionic Angular | 9.0.14, componenti standalone importati da `@ionic/angular` |
| Capacitor core / CLI / Android | 8.6.3 |
| Capacitor Camera | 8.2.7, API `takePhoto` con `webPath` |
| Secure storage candidato | `@aparajita/capacitor-secure-storage@8.0.1` (MIT), guardia Android sul chiamante, solo access token nel plugin Keystore, senza chiamate allo storage web |
| Java / Android SDK / build tools | Microsoft OpenJDK 21.0.13.1+2 LTS / compile e target 36, min 24 / 35.0.0 di AGP, 36.0.0 per firma e ispezione |
| Gradle / AGP / ADB | 8.14.3 / 8.13.0 / 37.0.3 (protocollo 1.0.41) |
| Server e test | Docker Engine 29.9.2, .NET SDK 10.0.403, ASP.NET Core runtime 10.0.14, Identity EF e EF InMemory 10.0.11 |

Il setup npm ha generato `package-lock.json` con pin diretti. Per la futura app M1 usare il lockfile con `npm ci`, wrapper Gradle versionato e pin SDK/JDK/Node verificati all'ingresso. Lo spike conserva codice, lockfile e toolchain in `%TEMP%\bbasket-m0-t03`.

Fonti ufficiali per la matrice. [Angular](https://angular.dev/reference/versions), [Ionic](https://ionicframework.com/docs/reference/support), [Capacitor](https://capacitorjs.com/docs/getting-started/environment-setup), [migrazione Android Capacitor](https://capacitorjs.com/docs/updating/8-0), [Android SDK](https://developer.android.com/studio), [OpenJDK Microsoft](https://learn.microsoft.com/en-us/java/openjdk/download), [API Camera](https://capacitorjs.com/docs/apis/camera), [repository secure storage](https://github.com/aparajita/capacitor-secure-storage).

## Evidenze ed esiti

| ID | Comando o input | Exit | Atteso ed esito effettivo |
|---|---|---|---|
| SDK | Download ZIP ufficiali, verifica SHA-256 SDK, `java -version`, `sdkmanager platforms;android-36 build-tools;36.0.0` | 0 | PASS. Hash dello ZIP ufficiale corrispondente e piattaforma/build tools installati nel workspace temporaneo. |
| JS | `npm install --save-exact`, `npm run build` | 0 | PASS. Bundle Angular standalone, Ionic e plugin compilato. npm ha riportato zero vulnerabilità rilevate e ha segnalato quattro script di installazione; build completata. |
| NATIVE | `npx --no-install cap add android`, `npx --no-install cap sync android` | 0 | PASS. Progetto Android generato con Capacitor Camera e secure storage collegati. |
| APK | `build-android.ps1`, `gradlew.bat assembleDebug`, `apksigner verify --verbose`, `aapt dump badging/xmltree` | 0 | PASS build e firma APK v2 con un signer. Pacchetto `dev.bbasket.t03`, min 24, target 36, Camera opzionale, backup e cleartext disattivati, network security config presente. |
| HTTPS | `dotnet publish`, `run-host.ps1` | 0 | PASS host. Docker espone Kestrel su loopback HTTPS. Il client rifiuta la CA sconosciuta e passa con CA temporanea esplicitamente configurata. L'origin WebView candidata `https://localhost` riceve gli header CORS per preflight `Authorization` e `Content-Type`; origine estranea priva di allow header. |
| AUTH | `run-host.ps1` | 0 | PASS host. Identity standard con due principal pre-provisionati A/B, anonimo 401, signup 404, due login bearer riusciti, access token da 900 s e route refresh 404. Cookie web HttpOnly, Secure e SameSite=Strict, login cookie con origin estranea 403 e login/logout senza token CSRF 400. Con CSRF valido, login 200 e logout 204. |
| FILE | `run-host.ps1`, un PNG sintetico | 0 | PASS host. Multipart e download autorizzati per A, SHA-256 identico, download 404 per B e 401 per anonimo. |
| REVOKE | `run-host.ps1` | 0 | PASS host. Logout bearer invalida l'access token immediatamente; il vecchio cookie web riceve 401 dopo logout. Il PoC ruota il security stamp per principal, quindi invalida tutte le sue sessioni. |
| EXPIRY | `run-host.ps1 -ShortExpiry` | 0 | PASS host. Access token valido con TTL ridotto a 3 s, poi 401 e nuovo login 200. |
| DEVICE | `adb devices -l` e ricerca PnP Windows | 0 | Zero dispositivi ADB e zero periferiche PnP pertinenti. Il preflight di `run-host.ps1 -Device` esce 1 prima del prompt o del container. Installazione/avvio, TLS WebView, archivio Keystore dopo riavvio, Camera, permesso negato, file e download autenticati, logout mobile e retry su dispositivo sono NOT RUN. |

APK della build allineata T04, 8.500.490 byte, SHA-256 `288269ec2406d8ce0bdd058b31b42efa42230f044fa94c33cf0a687baaf1a08a`. Percorso relativo allo spike `mobile/android/app/build/outputs/apk/debug/app-debug.apk`. AGP ha segnalato la differenza di versione del formato SDK XML e l'uso del repository `flatDir` del template; la build finale è riuscita. Il runner del device rigenera la CA pubblica e l'APK avrà un nuovo hash.

La prova host usa un'immagine di runtime `mcr.microsoft.com/dotnet/aspnet:10.0` con digest `sha256:1a48394b6f29d3a32c79d9edecd4abda0ecbe8776d567dbfc4590ed6979c740c` e un DB volatile. L'emissione e la protezione dei token sono di ASP.NET Core Identity. Il login Identity emette un access token a durata assoluta di 15 minuti. Il client conserva soltanto l'access token e il server espone il solo login del gruppo Identity. Lo spike controlla lo stamp per ogni richiesta autenticata e verifica il rifiuto dell'access token revocato. Il test dei preflight misura gli header del server; applicazione della policy nella WebView, origine effettiva e credenziali native restano da osservare. A/B verifica l'ownership del singolo file nello storage effimero; è una prova del trasporto. Il lockout, la strategia persistente e l'integrazione con workspace appartengono al contratto T04. [ASP.NET Core Identity per API](https://learn.microsoft.com/aspnet/core/security/authentication/identity-api-authorization?view=aspnetcore-10.0), [Android Network Security Configuration](https://developer.android.com/privacy-and-security/security-config).

## Ripresa

Usare una sola periferica USB Android 7.0+ autorizzata e con Android System WebView aggiornato. Verificare che `adb devices -l` riporti una riga `device`, conservando solo modello/versione Android/WebView e tipo di trasporto nel report.

1. Aprire PowerShell 7 su Windows e lanciare `& (Join-Path $env:TEMP 'bbasket-m0-t03\run-host.ps1') -Device`. Al prompt privato fornire una password sintetica complessa per `a@t03.invalid`. Il runner rigenera il certificato, ricompila l'APK con la CA pubblica limitata a localhost nel solo debug, apre il tunnel USB `adb reverse`, installa l'APK e tiene il container attivo. Il listener Docker è limitato al loopback Windows. Il tunnel usa HTTPS con controllo di hostname e trust chain, e consente il primo smoke fisico locale. La verifica sulla rete prevista per il pilota richiede una prova separata con il suo hostname e CA approvati.
2. Avviare bBasket T03, entrare come A, chiudere e riaprire l'app, quindi scegliere **Riprendi sessione** per provare il recupero dell'access token da secure storage e la verifica server. Accettare il permesso fotocamera, scattare su materiale sintetico e osservare **Immagine caricata** e **Download verificato**.
3. Revocare il permesso fotocamera da Android, rientrare e negare la richiesta. Provare il picker con il PNG sintetico locale `synthetic.png` copiato manualmente sul telefono, verificare di nuovo download e checksum. Interrompere e ripristinare il collegamento USB durante un tentativo per verificare che il retry manuale recuperi.
4. Eseguire **Esci** e verificare che **Riprendi sessione** richieda un nuovo login. Ripetere con `-Device -ShortExpiry` per provare il rientro dopo scadenza a 20 secondi. La configurazione di riferimento usa 15 minuti. Registrare esiti, versione OS/WebView, APK e SHA-256 generato, tipo di rete e note su URI/permessi. Chiudere il runner dopo la checklist per rimuovere mapping e servizio.

Lo spike resta nel workspace temporaneo locale. La CA privata di prova e gli account sintetici sono effimeri. Il repository contiene solo evidenza sanitizzata e handoff.
