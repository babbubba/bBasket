# T11 — Stack locale e verifica G1

30 novembre 2026 · R-12/R-13 · base `ab792c4` · proposta per la revisione G1. Docker Engine 29.9.2, Compose 5.6.1, PostgreSQL 18.7, Quartz 4.8.1, .NET SDK 10.0.404 e nginx 1.30.6. [Avvio locale](../../deploy/local/README.md) · [Workflow](../../.github/workflows/ci.yml).

| Prova | Exit | Risultato osservato |
|---|---:|---|
| `docker compose config --quiet`, `docker compose build`, `docker compose up -d --no-build --wait` | 0 | Build con lock NuGet/npm. PostgreSQL healthy, servizio migrazioni completato con exit 0 prima di avviare l'API. Gateway HTTPS healthy con certificato e CA verificati. Solo nginx pubblicato su 127.0.0.1. |
| `Invoke-ComposeSmoke.ps1 -SkipBuild -Port 58444` | 0 | Stack nuovo e due utenti Identity sintetici pre-provisionati. Lettura privata anonima 401, origine estranea 403, mutazione senza CSRF 400, B riceve 404 sullo stage e sull'originale di A. Round-trip di un PNG sintetico con SHA-256 identico. Logout 204 e ripetizione del vecchio cookie 401. Dopo il riavvio dell'API il cookie esistente e l'originale sono ancora utilizzabili. |
| Stesso smoke, storia EF e SQL stub | 0 | Tre migrazioni applicate, runtime senza CREATE nello schema processing. Un job committato senza trigger parte al riavvio, raggiunge `Succeeded` con generation 1 e aggiorna la bozza a `NeedsReview` versione 2. Nessuna chiamata a un provider AI. |
| Chromium + Playwright 1.65.1 | 0 | Login e logout reali sul gateway in due contesti a 360 e 1280 px. Cookie Secure, HttpOnly, SameSite=Lax e rimozione dopo logout per entrambi i principal. CA di prova nel profilo NSS del container, senza bypass TLS. |
| Rifiuto TLS senza CA e ispezione volume | 60 / 0 | Il client Windows rifiuta la CA sconosciuta. Il volume del key ring contiene chiavi cifrate con il certificato di Data Protection; il controllo cerca solo il marker del payload cifrato. |
| `dotnet restore --locked-mode`, `dotnet build --no-restore`, `dotnet test --no-build --no-restore` | 0 | SDK Linux 10.0.404 e PostgreSQL isolato. Release senza warning e 13 passed, 0 failed, 0 skipped. |
| `npm ci`, `npm audit --audit-level=high`, `npm run lint`, `npm run typecheck`, `npm run api:check` | 0 | Pin Node/npm del frontend, zero vulnerabilità riportate, verifica del client generato e build PWA eseguita nel Dockerfile. |
| `gitleaks dir --config … --redact` | 0 | Nessuna corrispondenza sul checkout pulito. Un falso positivo preesistente riguarda il testo dell’ADR sui limiti di retention. Il filtro richiede regola, percorso e testo corrispondenti. |
| GitHub Actions | — | Workflow pronto. Esito remoto da acquisire dopo l'integrazione e il push coordinati. |

Container, reti, volumi e materiali privati degli smoke rimossi. Test di smartphone su rete privata, restore completo di dati e gate vision restano prove di milestone successive. Windows Schannel ha segnalato revoca sconosciuta per la CA effimera; il comando documentato usa curl OpenSSL del gateway e il test host usa Node con trust esplicito. Il runtime essenziale ha segnalato l'assenza della libreria GSS opzionale senza interrompere PostgreSQL.
