# Review di sicurezza e integrità — GEO-G4 e G4b

- Data: 2026-12-07
- Revisore: subagente indipendente in sola lettura (claude-fable-5-2, effort high), testo salvato dal coordinatore
- Ambito: `e027193..feature/geo-normalize` (G4, preprocessing A con OpenCvSharp4 slim) e `1ad665b..feature/geo-normalize-b` (G4b, `normalizedBox`)

## Verdetto

**Non bloccante.** Nessun rilievo critico o alto. Reggono:
- isolamento del decoder e limiti;
- autorizzazione e isolamento per workspace dell'endpoint;
- immutabilità di originale e derivato;
- migrazione additiva;
- impossibilità che un errore di mappatura faccia apparire verificato un importo sbagliato. Associazioni e regole spaziali si calcolano prima della mappatura, e il mapper le copia o le rende più severe.

## Prove eseguite

- Test analizzatore e coordinate: G4 21/21, G4b 22/22, exit 0.
- Fuzz sintetico, 608 immagini da 64 a 2449 px:
  - nessun crash nativo;
  - caso peggiore 244 ms, picco 446 MB;
  - 8 `OverflowException` gestite (L4).
- Rotazione sintetica da 0 a 40°: sempre `Applied` (L1).
- Pacchetti: sha256 uguale all'ADR-37, `contentHash` del lock coerente, `ldd` con sole libc, libstdc++, libm e libgcc.

## Rilievi medi

**M1 — Il piano della pagina viene ricalcolato a ogni tentativo.**
- Se il primo tentativo legge sul derivato, per un errore transitorio o con l'interruttore spento, e il secondo sul normalizzato, i checkpoint diventano `CheckpointMismatch` e quei segmenti vanno persi.
- Lo stesso accade cambiando `Imaging:Normalization:Enabled` o la versione della geometria con job in corso.
- Correzione: fissare per job la scelta dello spazio della pagina.

**M2 — Più chiamate AI per pagina, budget invariato.**
- La pagina normalizzata è più stretta e l'altezza del segmento vale `max(1024, 2·larghezza)`.
- Calcolato dal codice, non misurato: da 1 segmento e 3 chiamate a 3 segmenti e 8 chiamate sul campione L.
- Il budget per job (30) entra in `BudgetExceeded` prima di quanto accadeva prima di G4.
- Correzione: decidere esplicitamente (pianificazione indipendente dalla larghezza ritagliata, oppure budget più alto) e registrare la scelta nell'ADR-37.

## Rilievi bassi

| ID | Problema | Correzione |
|---|---|---|
| L1 | Nessun limite alla rotazione della pagina: a 40° viene `Applied` e i rettangoli racchiudenti crescono. | Limite all'angolo dei bordi (per esempio 15°) e confronto dei duplicati su `NormalizedBbox`. |
| L2 | L'interruttore di rollback resta attivo con valori non riconosciuti (`0`, `off`); `MaxPixels` non viene letto. | Parsing rigoroso. |
| L3 | La regola «niente imgcodecs» è solo una convenzione, ma il binario contiene i codec. | Test di guardia o banned API. |
| L4 | Input costruiti ad arte causano eccezioni invece di un esito registrato (array negativo, inversa fuori dal try, NaN che supera i controlli di intervallo). | Guardie esplicite che restituiscono `Skipped` o `Rejected`. |
| L5 | Una riga `Applied` col blob mancante non si ripara e l'API pubblicizza un href che risponde 404. | La UI torna all'originale (già fatto); il normalizzatore sostituisce la riga. |
| L6 | Una riga di geometria corrotta produce 500 sull'intera vista. | Catturare l'errore e restituire `normalized` null. |
| L7 | Il riquadro degenere perde l'avviso `InvalidBoundingBox`; il caso `normalizedBox` senza `originalBox`. | Conservare l'avviso; impostare `NormalizedBbox` solo se `Bbox` sopravvive. |
| L8 | Il legame fra riquadro e immagine passa solo dalla stringa di versione. | Regola nell'ADR: un aggiornamento nativo o della libreria incrementa la versione della geometria. |
| L9 | Runbook senza il derivato normalizzato né l'interruttore; nessun percorso di cancellazione delle righe di geometria; dettagli dell'ADR (System.Memory, licenze delle librerie incluse). | Aggiornare documentazione e runbook. |
| L10 | Note sulle risorse: picco di 446 MB; lock sincrono innocuo con concorrenza 1; strisce esterne escluse dal controllo ≤1°; diagnostica senza indicazione dello spazio normalizzato. | — |

## Esito per il coordinatore

M1, M2 e L1–L9 sono assegnati a geo-normalize come **G4c**, dopo G5, sugli stessi file.
