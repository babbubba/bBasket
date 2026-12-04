# EV — review di sicurezza (read-only) su `ead6832..2de1bf2`

Verdetto: **APPROVE WITH CHANGES** (persistito dal coordinatore; il revisore era read-only).
Test: filtro `ExtractionDiagnostics|PriceGating|PricePublicationPolicy|ReceiptEvidenceContract` → exit 0, 71 superati, 6 ignorati (DB, Docker spento).

## Verificato corretto
Diagnostica spenta di default e attivabile solo da deploy; autorizzazione `AiConfigurationAdmin` AND workspace; route legate tra loro, 404 cross-workspace; audit prima dei dati, senza contenuto; header `no-store`/`nosniff`/CSP sandbox; nessuna chiave/URL negli scambi catturati, immagini solo hash e dimensione; log senza contenuto; chiavi di storage generate dal server; budget per job; fallimenti della cattura assorbiti. Attestazione workspace-scoped con `FOR UPDATE`, If-Match e idempotenza; non cambia l'importo; mercato fail-closed via `Decide`. Checkpoint senza endpoint né chiavi. Fixture fittizie.

## Minor
1. TTL non garantito: purge registrato solo con `Processing:Enabled=true`; `--sweep-storage` salta gli indicizzati; blocco in testa alla coda se un oggetto non è cancellabile (`DirectoryNotFound`). Correzione: not-found = cancellato, paginazione `(expires_at, id)` o marcatura dei tentativi, purge indipendente da `Processing:Enabled` o invocato da `--sweep-storage`.
2. L'attestazione non registra l'attore (`ReceiptAmountAttestation.cs:33-38`): azione di audit dedicata.
3. `FlushAsync(ct)` nel `finally` di `ReceiptExtractorStage.cs:56` può sostituire esito/eccezione con `OperationCanceledException`: flush con `CancellationToken.None` e timeout breve.
4. Test DB degli invarianti di sicurezza non eseguiti: `ExtractionDiagnosticsDatabaseTests|PriceGatingTests|AuthorizationMatrixTests|MarketPrice|ReceiptPublication` con `BBASKET_TEST_POSTGRES` prima di DONE.

## Nit
P.IVA sintetica `09876543217` con checksum valido (usarne una non valida); runbook §7 da allineare (testo grezzo ora persistito in diagnostica, `TranscriberText` nel checkpoint); route diagnostiche fuori da `api-v1.json` da dichiarare come scelta; nessun cap globale di spazio; backup oltre TTL; budget per job non atomico (oggi irrilevante).
