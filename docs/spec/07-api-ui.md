# 07 — API e UX

## API (orientativa, formalizzare OpenAPI prima della UI)
Prefix /api/v1; JSON DTO espliciti, no EF entities; ProblemDetails con stable code/correlationId, no stack trace; pagination bounded, sorting/filter whitelist; date ISO e decimal representation coerente (validare TS), null espliciti. Decimal string invariant per money/qty, nessun float business client. Idempotency-Key scoped actor/workspace/operation/payload hash per upload/conferma/retry; replay stesso esito, mismatch 409. ETag/If-Match per version mutation; 201 create, 202 async + job URL, 409 domain conflict, 412 stale, 422 invalid, 413 upload limit, 401/403/404 senza leak. Auth private standard e CORS/CSRF/HTTPS come 02. Workspace e actor server-side; autorizzazione anche streaming download, jobs e curator.
| Resource | Operazioni minime |
|---|---|
| /auth/session, /auth/me | login/logout/session status o endpoint standard framework (M0); server-resolved actor/workspace/capabilities, no public registration |
| /receipt-uploads | POST staging, PUT/POST pages, POST complete (idempotent), DELETE cancel; scadenza/cleanup autorizzato |
| /receipts | POST manual (with/without photo), GET list/detail published revision plus draft indicator |
| /receipts/{id}/drafts/{draftId} | GET/PATCH expected version; POST /confirm, POST /cancel, duplicate decision; retry via jobs o nuova draft/reprocess esplicita, diff preserva edit |
| /receipts/{id}/revisions | GET history/detail anche void per audit |
| /receipts/{id}/revise, /reprocess, /void | POST expected version/reason; revise/reprocess crea working draft, void terminale invalida job |
| /receipts/{id}/images | list/download authorized; aggiunte via staging su working draft, mai mutare originali/revisioni |
| /jobs/{id} | GET status/progress, POST retry/cancel |
| /catalog/products, /brands, /formats, /identifiers | GET search/detail, propose via curator flow |
| /catalog/merchandise-categories, /merchandise-products | tree/search/detail, proposals |
| /catalog/retail-chains, /legal-entities, /stores | lookup/search, proposals |
| /catalog/aliases | search/conflict/override private, propose |
| /catalog/proposals, /catalog/proposal-bundles/{id} | operator propose/authorize, scoped list; curator only submitted sanitized review DTO, approve/reject/conflict expected version; owner-only preview/explicit bulk historical relink scoped |
| /contributions | authorization/status/revoke, private source status; no global raw evidence |
| /prices/personal, /prices/market | filters/pagination/base metadata, no private source in market |
| /spending/summary | totals due/payment counts by period/store/chain/currency, private |
| /nutrition/captures | manual/upload, status, PATCH draft, private capture retrieval, retry/cancel, submit/approve via proposals |
| /catalog/products/{id}/nutrition | GET approved global profiles and basis/version; no private capture refs |
| /health, /ready | operational minimal info, no sensitive diagnostics |
Congelare boundary/semantic contracts in M0 e request/response/multipart staging lifecycle per feature prima dei task concorrenti; explicit auth matrix, race/error behavior e integration tests. Client TS generato da OpenAPI, CI drift check. No browser direct AI/DB. API future identity compatibile.

## UX mobile-first
Ionic components + Angular standalone feature routes/signals; responsive CSS Grid/Flexbox. Auth: login/logout, 401/403 handling, no signup; Home: capture CTA, jobs, needs review, last receipts. Receipts: camera/file multi-page, reorder/preview, upload progress/cancel/error; manual path; detail original/zoom and editable draft, warnings diff, line-by-line evidence, quick alias/new product, draft/published distinction, duplicate decision, manual no-photo, confirm explicit, reprocess diff. Desktop split image/form; mobile segmented view/sticky actions, no horizontal overflow. Catalog: search SKU, brand/format/GTIN, alias validity, taxonomy tree, verified/proposed states, curator conflicts, bundle approve for trusted operator-curator, pending reuse, retroactive enrichment preview/bulk selection and price source status. Retailers: chain/legal/store distinction. Prices: comparable units, filter date/store/category/SKU and promo, missing base explicit; personal spending totals due vs payment, market vs personal label. Nutrition: optional manual/label camera, review and versions. Settings: non-sensitive diagnostics/model state, contribution consent/status and revocation, no credentials. Provider configuration server-side only. Accessibility: keyboard/focus, labels, contrast, readable errors, loading/empty/error states, touch targets, responsive at 360/768/desktop; Italian locale/€ dates.
Capture adapter browser file/input camera vs Capacitor Camera; image size/EXIF privacy and permissions, URI handling, unsupported permission/manual path; no base64 retained in UI state unnecessarily. Private HTTPS backend reachable on actual Android with authenticated upload/download, no certificate bypass or production cleartext; browser same-origin, Capacitor allowlisted origins. Emulator ≠ device proof. Android debug build spike early, iOS/native stores deferred; PWA optional. Offline network failures recover with visible status, no full offline sync. Never expose secrets/provider URL in client. UX tests on desktop and real Android (camera, cancel, rotation, long receipt, slow/unavailable network, upload retry).

### Auth and cache matrix (R-03)
Unauthenticated: only login and minimal public health according to private deployment policy. Operator: own workspace receipts/drafts/jobs/images/payments/private proposal/source/nutrition, global approved read; no arbitrary tenant ID. Curator capability: authorized sanitized contribution queue and approved-global mutations; no other-workspace purchase/image/download permission. Worker: internal job-scoped operations only. Use private/no-store caching for personal and review data, clear client state on logout/workspace change; no service worker caching of receipt images/private API in Slice 01. Global DTOs have allowlist and no internal source linkage. Test both direct ID and list/filter/cache paths, CSRF, expired/revoked session and unauthorized role. M0 freezes exact auth mechanism and routes; generic examples above do not override versioned OpenAPI.
