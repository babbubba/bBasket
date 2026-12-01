# G5 — smoke live NutritionExtractor ed etichette reali

Data: 2026-12-01. Codice: `dev` `00fab86`. Stack Docker isolato HTTPS + PostgreSQL costruito da `dev`, account sintetici (owner con admin AI, curatore, peer). Modello: Qwen3.5-35B-A3B su Sparky (endpoint privato, non registrato). Foto, risultati grezzi e kit di smoke restano in una directory privata fuori dal repository; qui solo metriche sanitizzate.

## Campione
Sei foto originali di quattro prodotti: biscotti (1 foto), olive (1), mais (1), tonno (3 foto sovrapposte della stessa etichetta circolare, caricate come **un'unica acquisizione**). Valori attesi trascritti a mano dalle etichette.

## Estrazione (run finale)
| Caso | Foto | Chiamate | Stato | Base | Valori corretti | Con evidenza di pagina | Pesi attesi/corretti/extra | Tempo |
|---|---|---|---|---|---|---|---|---|
| biscotti | 1 | 1 | NeedsReview | Per 100 g | 9/9 | 9/9 | netto 1/1/0 | 27,4 s |
| olive | 1 | 1 | NeedsReview | Per 100 g sgocciolato | 9/9 | 9/9 | 0/0/0 | 27,4 s |
| mais | 1 | 1 | NeedsReview | Per 100 g sgocciolato | 9/9 | 9/9 | 0/0/0 | 27,4 s |
| tonno | 3 | 1 | NeedsReview | Per 100 g | 8/8 | 8/8 | netto + sgocciolato 2/2/0 | 39,4 s |

Nessun valore extra o duplicato, nessuna evidenza su pagine inesistenti. Peso netto, peso sgocciolato e base dichiarata restano distinti: il tonno riporta netto 160 g e sgocciolato 112 g come osservazioni di confezione, con tabella per 100 g (non sgocciolato); olive e mais dichiarano la colonna «per 100 g di prodotto sgocciolato».

Difetti trovati dallo smoke e corretti prima del run finale:
1. Pesi netti stampati con il segno ℮ (letto come «160g e») scartati, e una dicitura «peso netto sgocciolato» accettabile come netto → `833b038`.
2. Lo stesso peso letto su due foto sovrapposte riportato due volte → `00fab86`.
Suite backend dopo ciascuna correzione: 329/329.

## UI e pubblicazione
- Layout revisione: 375 px chiaro/scuro e 1280 px chiaro/scuro senza overflow (PASS ×4); smoke estrazione alternato desktop chiaro e mobile 375 px scuro.
- Pubblicazione (caso tonno, 3 immagini): PASS immagini e bozza solo al proprietario (`no-store`, peer senza accesso); PASS revisione, associazione al prodotto e blocco dell'invio senza autorizzazione Nutrition; PASS curatela con lettura globale versionata (v1 Verified) da parte del peer, senza id di cattura o immagini nella revisione o nella lettura condivisa; PASS revoca che sospende la condivisione lasciando gli originali privati al proprietario.

## Copertura G5 non osservabile con queste etichette
Le quattro etichette non stampano colonne per porzione, tracce o «meno di». Queste clausole, il percorso manuale senza job e il versioning sono coperti dai test automatici di T30/T31 (`NutritionTests`, 20 casi nutrizione nella suite 329/329).

## Associazione agli scontrini
Il confronto visivo con gli scontrini disponibili suggerisce quattro associazioni candidate (nota privata). Non sono state forzate identità SKU: per il mais l'unità fotografata non prova il formato commerciale multipack; serve curatela.
