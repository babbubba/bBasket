# Consolidamento baseline 3.3 — decisioni del committente

Data 2026-11-29. Base [3.2 reviewed candidate](https://github.com/babbubba/bBasket/commit/b3b859fbbfe1147b2f4382219f8ace89df932eac). Questa passata recepisce decisioni funzionali esplicite; non è una quinta revisione generale né avvio sviluppo. Il [rapporto finale precedente](PASS-04-FINAL.md) resta storico, non normativo. [ADR](../adr/DECISIONS.md) e specifiche attuali prevalgono.

| Decisione approvata | ADR | Fonti/task |
|---|---|---|
| Locale Docker, remoto Sparky | 23 | 02, T02/T11 |
| ASP.NET Core Identity pre-provisionato | 10 | 02/03/07, T08 |
| Curatore approvazione rapida contestuale | 08/21 | 03/07, T24/T26 |
| Prezzi automatici dopo opt-in generale | 11/20 | 06/07, T28/T29 |
| Seed merceologico essenziale, AI + validazione | 24 | 03, T20/T23 |
| Review rapida anomalie, conferma unica | 08 | 04/07, T17 |
| Originali indefiniti salvo delete esplicito | 06 | 02, T09/T34 |
| UI moderna, mobile-first, chiaro/scuro | 25 | 07, T06/T17/T35 |
| APK installabile direttamente | 01/25 | 02/07/08, T03/T35 |
| Admin AI selezione indipendente modelli | 26 | 03/05/07, T12/T26 |
| Autonomia per milestone, stop reale | 28 | AGENTS/WORKFLOW/M0 |
| main/dev/feature | 29 | AGENTS/WORKFLOW |
| Test essenziali risk-based, veloce verticale | 27 | 05/08, T18/T33/T34 |

## Contraddizioni risolte
- Identity è scelta definitiva; M0 decide solo il trasporto sessione sicuro web/mobile. VPN non identità.
- Modello per specialista configurabile dall'admin; segreti/URL restano solo server-side; discovery non prova vision; versione fissata per job/retry; grants distinti. No AI autonomo.
- Curatore può inserire/approvare contestualmente, ma non aggira auth/conflitti. Prezzi validati automatici con opt-in generale revocabile, nessuna approvazione per prezzo; acquisti privati.
- Originali senza TTL; TTL tecnici e purge/backup da definire; void non equivale a delete. 
- Test ridotti: non implementare seconda pipeline generalista; A/B/C modello facoltativi. A/B utenti per isolamento e catalogo condiviso obbligatorio. Pilot proposto 5 scontrini/2 insegne, 2 label se disponibili; prove reali receipt/label e Android indispensabili, no soglia statistica prototipo. Conservare invarianti su ledger, autorizzazioni, revisioni, dedup e prezzi. 
- G0a chiudibile dal coordinatore su evidenze e prompt autorizzato senza nuova approvazione rituale; G0b live, G6 accettazione. Git strategia approvata non implica permesso merge/push/deploy.
- 36 task invariati negli ID; stima aritmetica 66–128 h indicativa, non misurata; si ricalibra M0. Nuove funzionalità admin/tema compensate in parte da riduzione eval; non promettere tempi.

## Residuo tecnico
M0: versioni, modello e autorizzazione Sparky/device, session transport, capability e job budgets, schema/rounding/locks, TTL tecnici e restore, fixture/metriche essenziali. Default reversibili: adapter leggero senza MAF/tool calling, single worker PG, additive migrations; Codex documenta decisioni e procede dentro vincoli. Intervento del committente solo accesso/permessi, blocker, rischio/costo/scope sostanziale. Nessun codice, test runtime o merge avviato.

Controlli statici sul candidate: 32 file Markdown recuperati, 36 task univoci e TODO, 14 requisiti, 106 mapping bidirezionali, 8 gate PENDING, dipendenze coerenti e senza cicli, link e anchor validi, effort 66–128 h ricalcolato. Controllo mirato dei pattern segreti noti/IP interni senza hit (non secret audit completo). Nessuna build/runtime eseguita.
