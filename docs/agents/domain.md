# Domain docs

## Layout

This repo uses a single-context layout:

- `GLOSSARY.md` at the repo root for domain terminology.
- `docs/adr/` for architectural decision records.

These are created lazily as terms and decisions are resolved.

## Before exploring

Read `GLOSSARY.md` and ADRs relevant to the area being explored, if present.
If they are absent, proceed silently without proposing empty scaffolding.

## Vocabulary

Use glossary terms in issue titles, proposals, hypotheses, and test names.
If a needed concept is missing, check existing project terminology before
identifying a gap for domain modeling.

## Decision conflicts

If a proposal contradicts an existing ADR, identify the ADR and explain
why the decision should be revisited rather than silently overriding it.
