# Probe CPU per T18

Console .NET 10 isolata dalla soluzione e dal Central Package Management del backend. Usa RapidOcrNet 4.2.0, ONNX Runtime CPU e lo stesso pin SkiaSharp dell'app. Il lock NuGet fissa anche le dipendenze transitive.

## Modelli

Per PP-OCRv6, scarica detector e recognizer dal [catalogo RapidOCR](https://github.com/RapidAI/RapidOCR/blob/main/python/rapidocr/default_models.yaml) nella directory temporanea passata al probe. Usa gli artefatti ONNX pubblicati per RapidOCR v3.10.0 e verifica gli SHA-256.

| File | SHA-256 |
|---|---|
| `PP-OCRv6_det_medium.onnx` | `92078b7355007ccfffcd4c8cd441a3afd4538904d06881b29a155e1e679907c2` |
| `PP-OCRv6_rec_medium.onnx` | `eef444829dbbe18d7fea59a3f6eb75647518d2b3a9568d27c92e42940204894b` |
| `PP-OCRv6_det_small.onnx` | `090f04abcd9d9a7498bc4ebf677e4cb9bdce1fe4197ddb7e529f1ef44e1ff94f` |
| `PP-OCRv6_rec_small.onnx` | `6f327246b50388f3c176ae304bd95767ea6dc0c9ae92153ef8cbe210b3c14884` |
| `ppocrv6_dict.txt` | `b5f2bfe2bdd9448429e3e82b51c789775d9b42f2403d082b00662eb77e401c5d` |

Il dizionario condiviso è disponibile nel [sorgente RapidOcrNet 4.2.0](https://github.com/BobLd/RapidOcrNet/blob/7b5c432/RapidOcrNet/models/v6/ppocrv6_dict.txt). Il pacchetto contiene il classifier v5 usato anche da v6 e tutti i file del profilo `v5-latin`.

## Esecuzione

Da PowerShell, con le variabili `$project`, `$models` e `$samplePath` impostate ai percorsi del progetto, dei modelli v6 e della foto:

```powershell
$probeRoot = Join-Path ([System.IO.Path]::GetTempPath()) 'receipt-ocr-probe'
$output = Join-Path $probeRoot 'bin'
$raw = Join-Path $probeRoot 'raw'
dotnet restore $project --locked-mode
dotnet build $project -c Release --no-restore -o $output
dotnet (Join-Path $output 'ReceiptOcr.dll') v6-small warm $models $raw "R1=$samplePath"
```

Il probe accetta più immagini nell'ordine degli argomenti, con ID da `R1` a `R6`. La modalità `warm` esegue un'inferenza di riscaldamento sul primo campione e poi misura ogni campione. La modalità `cold` misura la prima inferenza a sessioni appena inizializzate. Avvia un processo distinto per ogni modello quando confronti memoria e avvio. Il probe usa otto thread impostati in ONNX Runtime. Accetta immagini con orientamento codificato `TopLeft` e mantiene il raster d'ingresso come riferimento geometrico.

La console emette un oggetto JSON aggregato per campione e un riepilogo del processo. `pageMs` comprende decode e OCR. `totalMs` comprende anche inizializzazione, riscaldamento e scrittura dei risultati, a partire dall'inizio della misura nel processo. `peakWorkingSetBytes` è il picco di RAM residente del processo, rilevato dal sistema operativo.

Le trascrizioni sono in `<temp-output-dir>/<model>/<sampleId>.json` e contengono dati privati. Il probe richiede un sottopercorso della directory temporanea del sistema. Le righe mantengono l'ordine del motore e hanno ID locali alla risposta. I poligoni di riga e parola sono in pixel e conservano i valori del motore. I punteggi riportano il detector e la confidenza di riconoscimento per carattere e parola. Il conteggio fuori raster applica gli intervalli `0 <= x < width` e `0 <= y < height`.
