# Ultimo checkpoint — T18 chiuso, G2 PASS

T18 DONE e G2 PASS sul ramo `codex/t18-live`. Pipeline adottata: trascrizione LFM2.5-VL con layout nativo, interpretazione Qwen per riferimenti a frammenti e token stampati, ricostruzione e validazione deterministiche in .NET. Verticale live provato: WE COFFEE (desktop e mobile) e supermercato R3 fino a conferma, ledger Reconciled e storico; duplicato della stessa foto rilevato e scartato. [Evidenza](../evidence/20261201-T18-live-two-stage.md) · [Handoff](20261201-T18-live-coordinator.md)

Prossimo: M3, T19 e T20 READY.

## Storico

Spike OCR T18 in corso. Il lavoro sperimentale parte da `b5e73e4` e verifica RapidOcrNet CPU, formato layout nativo LFM e semantica con candidati. [Checkpoint OCR](20261130-T18-ocr-coordinator.md)

T17 integrato su `dev` a `513d186`. T18-R2 concluso sul ramo `codex/t18-live` a partire dal checkpoint `f2b1633`. LFM ha trascritto sei scontrini in 4,3–11,9 s per foto, con omissioni economiche nei campioni lunghi. Gli esperimenti di interpretazione testuale LFM e Qwen sono stati respinti. Inkling Mini ha prodotto una trascrizione sintetica vision, mentre il preflight structured ha raggiunto il limite. Qwen ha confermato il grounding su JPEG annotato e recuperato un totale mancante con un ritaglio mirato.

T18 e G2 BLOCKED. La pipeline R2 resta sperimentale. Test .NET 85/85 e smoke HTTPS fake PASS. Il prossimo tentativo propone riferimenti a frammenti e token stampati al posto di valori riscritti dal modello. T19 e T20 dipendono da G2.

[Taskboard](../execution/TASKBOARD.md) · [Evidenza R2](../evidence/20261130-T18-r2-pipeline.md) · [Coordinamento R2](20261130-T18-r2-coordinator.md) · [Handoff Sparky](20261130-T18-r2-sparky.md) · [Handoff disegno](20261130-T18-r2-design.md)
