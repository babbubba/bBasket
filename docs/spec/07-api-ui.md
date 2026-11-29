# 07 — API e UX

## API (orientativa, formalizzare OpenAPI prima della UI)
Prefix /api/v1; JSON DTO espliciti, no EF entities; ProblemDetails con stable code/correlationId, no stack trace; pagination bounded, sorting/filter whitelist; date ISO e decimal representation coerente (validare TS), null espliciti. Idempotency-Key per upload/conferma/retry, If-Match/expectedVersion per mutation; 201 create, 202 async, 409 conflict, 412 stale, 422 invalid, 413 upload limit, 403/404 senza leak. Workspace e actor server-side; autorizzazione anche streaming download, jobs e curator.
| Resource | Operazioni minime |
|---|---|
| /receipts | POST manual/upload staged, GET list/detail, PATCH draft, POST confirm/reprocess/void/revise |
| /receipts/{id}/images | upload/list/download authorized |
| /jobs/{id} | GET status/progress, POST retry/cancel |
| /catalog/products, /brands, /formats, /identifiers | GET search/detail, propose via curator flow |
| /catalog/merchandise-categories, /merchandise-products | tree/search/detail, proposals |
| /catalog/retail-chains, /legal-entities, /stores | lookup/search, proposals |
| /catalog/aliases | search/conflict/override private, propose |
| /catalog/proposals/{id} | curator list/review/approve/reject/conflict with expected version |
| /prices/personal, /prices/market | filters/pagination/base metadata, no private source in market |
| /nutrition/captures | manual/upload, status, PATCH draft, submit/approve via proposals |
| /health, /ready | operational minimal info, no sensitive diagnostics |
Precisare multipart/staging contract, request/response schemas, race/error behavior e integration tests. Client TS generato da OpenAPI, CI drift check. No browser direct AI/DB. API future identity compatibile.

## UX mobile-first
Ionic components + Angular standalone feature routes/signals; responsive CSS Grid/Flexbox. Home: capture CTA, jobs, needs review, last receipts. Receipts: camera/file multi-page, reorder/preview, upload progress/cancel/error; manual path; detail original/zoom and editable draft, warnings diff, line-by-line evidence, quick alias/new product, confirm explicit. Desktop split image/form; mobile segmented view/sticky actions, no horizontal overflow. Catalog: search SKU, brand/format/GTIN, alias validity, taxonomy tree, verified/proposed states, curator conflicts, retroactive enrichment preview. Retailers: chain/legal/store distinction. Prices: comparable units, filter date/store/category/SKU and promo, missing base explicit. Nutrition: optional manual/label camera, review and versions. Settings: non-sensitive diagnostics/model state, no credentials. Accessibility: keyboard/focus, labels, contrast, readable errors, loading/empty/error states, touch targets, responsive at 360/768/desktop; Italian locale/€ dates.
Capture adapter browser file/input camera vs Capacitor Camera; image size/EXIF privacy and permissions, unsupported permission/manual path; no base64 retained in UI state unnecessarily. Private HTTPS backend reachable on actual Android; emulator ≠ device proof. Android debug build spike early, iOS/native stores deferred; PWA optional. Offline network failures recover with visible status, no full offline sync. Never expose secrets/provider URL in client. UX tests on desktop and real Android (camera, cancel, rotation, long receipt, slow/unavailable network, upload retry).
