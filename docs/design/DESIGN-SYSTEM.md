# Design system bBasket — riferimento rapido

Il piano completo è [UI-UX-REDESIGN-1.0.md](UI-UX-REDESIGN-1.0.md). I mockup SVG sono **reference visive**, non codice applicativo né prova di funzionalità; tutti i dati e gli scontrini sono sintetici. Usare Angular/Ionic e dati reali delle API esistenti, mai hardcode dei dati di esempio. Non aggiungere funzionalità backend per imitare una card.
 
| Token | Light | Dark |
|---|---|---|
| Brand | #F97316 | #F97316 |
| Action | #C2410C | #FB923C |
| On action | #FFFFFF | #171717 |
| Background | #FAFAF9 | #121212 |
| Surface | #FFFFFF | #202020 |
| Surface subtle | #F5F5F4 | #262626 |
| Text | #1C1917 | #FAFAFA |
| Secondary | #57534E | #A3A3A3 |
| Border | #E7E5E4 | #353535 |
| Control border | #78716C | #737373 |
| Selected | #FFEDD5 | #39271C |
| Selected text | #9A3412 | #FDBA74 |
| Success | #166534 / #DCFCE7 | #86EFAC / #1C3829 |
| Warning | #92400E / #FEF3C7 | #FCD34D / #3D321C |
| Error | #B91C1C / #FEE2E2 | #FCA5A5 / #422323 |

Inter self-host con licenza, fallback system-ui. Desktop H1 28px, H2 20px, testo 14–16px, metadata 12–13px. Spacing 4/8/12/16/24/32px, radius 8–12px, input 36–40px desktop e touch 44–48px mobile. Niente bordi doppi, serif, gradienti o pannelli verdi. Verificare WCAG AA e focus; colore di stato accompagnato da testo. Numeri tabulari. Sidebar 232–248px (collassata 64–72), header 56–64px, drawer tablet, bottom nav mobile. Preservare route, grant, tema sistema/chiaro/scuro e safe area.

## Riferimenti visivi (SVG scalabili, aprire/renderizzare in browser)
- [Scontrini dark](mockups/desktop-receipts-dark.svg) · [light](mockups/desktop-receipts-light.svg)
- [Dashboard](mockups/desktop-dashboard.svg)
- [Revisione dark](mockups/desktop-receipt-review.svg) · [light](mockups/desktop-receipt-review-light.svg)
- [Spesa](mockups/desktop-spending.svg) · [Prezzi](mockups/desktop-price-comparison.svg)
- [Amministrazione AI](mockups/desktop-ai-admin.svg)
- [Mobile dashboard](mockups/mobile-dashboard.svg) · [Revisione mobile](mockups/mobile-receipt-review.svg)
- [Brand preview](brand/brand-preview.svg) · [Monogramma b](brand/monogram-b.svg) · [Icona](brand/app-icon.svg) · [Logo light](brand/logo-light.svg) · [Logo dark](brand/logo-dark.svg)

Il monogramma riproduce la geometria approvata in chat: b minuscola, asta e pancia/cestino, fessure. SVG di riferimento, da rifinire nel task UI02 e derivare asset runtime, micro, maskable e Android se pipeline presente. Non usare foto reali. Non scambiare i mockup per screenshot runtime; devono guidare gerarchia e disposizione, non imporre dati/feature non disponibili. Review: immagine persistente, quadratura sticky, tab anomalie/articoli/dati/pagamenti, footer azioni, mobile con immagine espandibile e navigazione senza perdita di input. Gli stati/versioni esistenti restano disponibili.
