# Handoff T18 OCR / coordinatore

- Sessione M2-OCR, 30 novembre 2026. Branch `codex/t18-live`, worktree `bBasket-t18`, base locale `b5e73e4`.
- T18 IN_PROGRESS. G2 BLOCKED fino allo smoke E2E e alle verifiche di pubblicazione canoniche.
- Subagenti: `ocr_cpu` (Sol/medium) possiede il probe .NET e i run CPU. `ocr_semantic` (Sol/medium) possiede il probe semantico e l'accesso seriale a Sparky. `ocr_review` (Sol/low) verifica fonti e risultati. Board, decisione e integrazione al coordinatore.
- Fonti: [riuso e dipendenze](../spec/09-reuse-and-dependencies.md), [gate](../spec/08-quality-release.md), [evidenza R1](../evidence/20261130-T18-wire-live.md), [evidenza R2](../evidence/20261130-T18-r2-pipeline.md).

## Checkpoint

- `git status --short --branch` e `git ls-remote --heads origin main dev codex/t18-live`, exit 0. Avvio con worktree T18 pulito. Remoto dev `513d186`, main `78b055a`, T18 `8efedbc`. Le modifiche locali preesistenti di main e dev sono preservate.
- Dataset canonico assente. I sei WEBP allegati sono accessibili fuori dal repo. Per il confronto geometrico con il sidecar preesistente usare il JPEG associato in R2.
- RapidOcrNet 4.2.0 è la versione verificata su NuGet. I preset v6 Small e Medium richiedono i pesi esterni e riusano il classificatore v5. L'app fissa SkiaSharp 4.158.0. Verifica runtime e controllo licenze in corso. [NuGet](https://www.nuget.org/packages/RapidOcrNet/4.2.0) · [Preset e modelli](https://github.com/BobLd/RapidOcrNet)

## Ripresa

Misurare OCR CPU, confidence e associazione articolo-importo sui sei casi. Confrontare LFM con annotazione layout nativa e interpretazione testuale LFM/Qwen con gli stessi frammenti OCR e candidati numerici generati in .NET. Scegliere una pipeline solo con confronto verificato. Il percorso PWA deve ancora passare conferma, ledger, revisione, storico, duplicato e retry secondo G2.
