# GEO — piano di deploy della demo e di completamento G1/G2 (2026-12-08)

Nessun passo di questo piano è autorizzato di per sé: PR, deploy e chiamate AI a pagamento richiedono il consenso del committente.

## 1. Deploy della demo `bbasket_dev`

Prerequisiti: PR unita in `dev`, CI di `dev` verde, autorizzazione esplicita.

1. **Backup coerente** con `deploy/local/Backup-Local.ps1 -Project bbasket_dev` (ferma `web` e `api` per circa 10 secondi), con `BBASKET_PRIVATE_DIR` della demo. Controllare `manifest.json`.
2. **Immagini di ritorno:** etichettare le immagini in esecuzione prima del redeploy, perché Portainer ricostruisce `:local`.

   ```bash
   docker tag bbasket-api:local bbasket-api:pre-geo
   ```

   ```bash
   docker tag bbasket-web:local bbasket-web:pre-geo
   ```
3. **Redeploy Git dello stack da Portainer** (branch `dev`). Applica `GeoPageGeometry` e `GeoPageSpacePin`.
4. **Verifiche senza AI:** `/api/v1/ready` 200; 30 migrazioni; conteggi delle righe uguali al manifest; apertura di uno scontrino esistente e del suo originale.
5. **Collaudo con AI** (richiede autorizzazione: l'estrattore della demo è su OpenRouter, circa 0,002 USD per scontrino): uno scontrino sintetico, poi gli scontrini reali. Da controllare: importi associati riga per riga, immagine normalizzata contro originale, sconti evidenziati, revisione compatta su telefono.

Ritorno indietro:

- **Solo la normalizzazione:** `Imaging__Normalization__Enabled=false` in `ai.env` e ricreare `api` (runbook operations §12).
- **Tutto GEO:** rietichettare `:pre-geo` come `:local` e `docker compose up -d --no-build`. Provato il 2026-12-08 su una copia dei dati, sul database già migrato e senza scontrini nuovi. La lettura di scontrini elaborati con GEO è prevista dal formato (campi opzionali aggiunti) ma non è stata provata.
- **Dati danneggiati:** `Restore-Local.ps1` in un progetto nuovo dal backup del passo 1 (provato il 2026-12-08).

## 2. Completamento di G1/G2

**Come ripartire (provato il 2026-12-08, build ok).** Non unire `feature/geo-rows-fix` in `dev`: dopo il revert, git considera già presenti i commit originali di G1/G2; il merge va in conflitto sul raffinatore e lascia l'unione dei tile annullata. Da un branch nuovo da `dev`:

```bash
git revert e75d517
```

```bash
git cherry-pick b43500a
```

Poi, nell'ordine:

1. Sistemare gli 8 test falliti del WIP (rilevatore, allineamento, due casi `NULLAMT` di `AmountMatrix`).
2. B4, S4, S6 in `ReceiptExtractionTiles`, mai iniziati.
3. S1, S2, S3, S5, S7 sul codice del WIP, che non è mai stato rivisto.
4. Nuova review di integrità indipendente.

**Criteri di accettazione**

- Nessuna sonda produce `Refined` su una riga diversa da quella stampata, né un importo `Verified` con la descrizione di un'altra riga, comprese inclinazioni di 2–3°.
- Nessuna riga persa o duplicata in silenzio nell'unione dei tile: un dubbio produce un conflitto o `Incomplete`.
- Confronto con la baseline: nessun caso peggiore del codice attuale su `dev`, a parità di input.
- Nel dubbio il riquadro resta `Estimated`; la quota di righe `Refined` non è un obiettivo.
- Ogni caso della review diventa un test di regressione.
- Resta vero il vincolo di costo di ADR-37 §10: `tiles(w, h, MaxAspect·P/w) ≤ tiles(P, h, MaxAspect)`.
- Suite completa con PostgreSQL e smoke Compose verdi: condizione necessaria, non sufficiente.
- I casi E1–E10, E5* ed E7c sono test in CI e discriminano: il caso falso deve fallire sul codice rifiutato (`201b5f6`).
- La matrice differenziale della [review del 2026-12-08](../reviews/20261208-GEO-consolidated-amount-integrity.md) (inclinazione ±3°, keystone, jitter, celle separate, interprete che prende la riga vicina) non peggiora, su pagina normalizzata e non.
- Un solo proprietario per riga stampata; `Refined` solo con evidenza fisica su entrambi i lati.

## 3. Residui di integrità degli importi (GEO-INT)

R1, R2, R3 e F2b sono già nel codice precedente a GEO (quindi nella demo attuale); W1 è introdotto dalla normalizzazione. Ordine proposto, per rischio:

1. **R3:** il raffinatore conferma come `Refined` una colonna di descrizioni disegnata 0,8–1,1 righe fuori posto; con i prezzi in celle separate approva l'importo della riga vicina. Vale anche sulla pagina normalizzata.
2. **R1 / R2:** foto ravvicinate non normalizzabili: importo della riga vicina `Verified` a circa −3°; riga nella sovrapposizione contata due volte, segnalata solo dal confronto col totale.
3. **W1:** un segmento di solo piè di pagina non deve marcare incompleta una ricevuta che quadra (6 casi su 60, importi invariati).
4. **F2b:** limite di dimensione o tempo in `ReceiptBoxRefiner`; oggi l'input non è raggiungibile dal provider.

R1–R3 si sovrappongono a S1–S3 di G1/G2: conviene trattarli insieme. Non provato: rielaborazione della stessa ricevuta con due job distinti dopo un cambio di normalizzazione; comportamento di un modello reale.
