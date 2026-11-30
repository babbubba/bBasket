# T08 — Identity PWA e confine workspace

Milestone M1, R-03 e R-12. Branch `codex/t08-identity`, base `fef0272`. [Runbook provisioning](../runbooks/identity-provisioning.md), [contratto Auth](../../src/frontend/openapi/auth-bootstrap.json), [test HTTP](../../tests/bBasket.Api.Tests/IdentityHttpTests.cs).

Il backend serve le tre route T06 `/api/v1/auth/csrf`, `/api/v1/auth/session` e `/api/v1/auth/me`. Cookie Identity cifrato e non persistente, `__Host-bbasket`, Secure, HttpOnly, SameSite=Lax, scadenza assoluta di otto ore. Origin HTTPS esatta, forwarded headers da proxy esplicitamente configurati, CSRF ASP.NET Core in header per mutazioni, `private, no-store` sul gruppo API e risposte di errore. Studio T03 e trasporto Android restano di M6 secondo ADR-32.

`RequestActor` legge account attivo, stamp, membership attiva e grant correnti su ogni richiesta autenticata. Policy esplicite separano workspace, catalogo verificato e grant amministrativi. `WorkspaceScope` filtra le query EF sugli aggregati privati e richiede workspace corrispondente per le scritture. L'update/deletion EF include anche `workspace_id` nella condizione di concorrenza. Account senza membership con grant globale ha `workspaceId: null`. Un principal privo di accesso riceve 403, un ID altrui in un workspace autorizzato riceve lo stesso 404 di un ID inesistente. I test usano il normale handler cookie e invocano le policy destinate a feature future da un probe confinato al test host.

## Prove

I test di integrazione richiedono `BBASKET_TEST_POSTGRES` impostata su un database PostgreSQL effimero. Dalla radice, eseguire `dotnet test tests/bBasket.Api.Tests/bBasket.Api.Tests.csproj -p:RestoreLockedMode=true`. Per il test Windows è stato usato il container SDK `10.0.404` con runtime `10.0.15` sulla stessa rete Docker di `postgres:18.7`. La corsa usa il DB reale con migrazioni T07, account e certificato sintetici a vita breve. Senza la variabile, la suite salta esplicitamente i test PostgreSQL.

| Controllo | Exit osservato | Evidenza |
|---|---:|---|
| `dotnet test tests/bBasket.Api.Tests/bBasket.Api.Tests.csproj -p:RestoreLockedMode=true` | 0 | 11 passati, inclusi 5 d'integrazione, 0 saltati. TestServer HTTP con DB PostgreSQL. Login A/B e letture globali, coerenza 401/403/404, header forwarded/tenant falsificati, grant e membership revocati, signup assente e richieste cross-origin respinte, CSRF login/logout, key ring cifrato e riuso tra host, logout concorrente e replay, lockout e 429, guardie EF di lettura e scrittura. |
| `dotnet ef migrations has-pending-model-changes --project src/backend/bBasket.Infrastructure --startup-project src/backend/bBasket.Api --no-build` | 0 | Verifica schema invariato e design time. |
| `docker build --file Dockerfile --tag bbasket-api:t08 .` | 0 | SDK/runtime fissati tramite digest, restore locked, publish Release. |
| `bBasket.Api --provision-account` in container su PostgreSQL effimero | 0 / 1 | Primo provisioning e successivo rifiuto del duplicato. Controllo SQL aggregato exit 0, un account con membership, grant e hash password. Il runtime ha segnalato l'assenza di `libgssapi_krb5.so.2` durante l'apertura connessione. L'autenticazione PostgreSQL a password è riuscita. |
| `npm ci --no-fund --no-audit`, `npm run api:generate`, `npm run api:check`, `npm run typecheck`, `npm run build`, `npm run lint` | 0 | Client rigenerato dal contratto Auth e PWA verificata con Node 26.13.0 e npm 11.20.0. |
| `python scripts/check-plan.py`, `git diff --check` | 0 | 36 task, 14 requisiti bidirezionali, 8 gate e verifica whitespace. |

TestServer prova la semantica dell'origin HTTPS e delle intestazioni senza eseguire handshake TLS. Il test browser PWA passando per il reverse proxy di Compose e le primitive blob/job appartengono a T09/T10/T11. L'accettazione del task e la decisione sul gate appartengono al coordinatore.
