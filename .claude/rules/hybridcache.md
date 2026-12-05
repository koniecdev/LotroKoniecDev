---
paths:
  - "src/Frontend/**"
  - "src/TranslationSystem/**"
  - "tests/**/Discovery/**"
---

# HybridCache factories — detail

The rule is in the root `CLAUDE.md` → "Never touch the request inside a `HybridCache` factory"
(#825). Why: for a token that can be cancelled, `HybridCache` runs the factory on the thread pool
without the request's context, so `IHttpContextAccessor.HttpContext` is `null` there. A typed client
then sends no bearer and no caller headers (ADR-0054), and nothing fails loudly. Even when the
factory runs inline, every caller that joins it gets the first caller's answer, so a factory may
compute only from its `state` argument.
