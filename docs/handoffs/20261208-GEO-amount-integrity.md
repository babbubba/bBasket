# Handoff — GEO amount integrity review (2026-12-08)

- Agente: subagente revisore (Opus 5.5), sola lettura del codice prodotto; nessun commit/push.
- Stato: PARZIALE (sessione interrotta dal coordinatore).
- Alberi: candidato 829ec71 (`review-int-candidate`), baseline f4e4b8c (`review-int-baseline`). File di sonda non tracciati in `tests/bBasket.Api.Tests/IntegrityProbe/` di entrambi gli alberi (da rimuovere).
- Deliverable: `docs/reviews/20261208-GEO-consolidated-amount-integrity.md`, sorgenti in `docs/reviews/20261208-GEO-integrity-probes/*.cs.txt`, output baseline `out-baseline-geo.txt` (60 casi).
- Test: build 0/0; GeoProbeTests baseline exit 0 (60), candidato exit 0 (54; output del run non salvato, risultati riportati nella review). NON ESEGUITI: run 60 casi candidato, RecordedCasesProbe su entrambi, test PostgresFact di pin/retry esistenti.
- Esito: MERGEABLE WITH RESIDUALS provvisorio; nessun peggioramento economico osservato; W1 fail-closed introdotto; R1/R2 preesistenti.
- Rischi: verdetto limitato ai casi sintetici eseguiti; nessuna prova sul modello reale.
- Next: eseguire i casi NON ESEGUITI; decidere su W1 (regola del segmento di solo piè di pagina) e R1/R2.
- Container: `bbasket-intrev-pg-20261208` rimosso a fine sessione.
