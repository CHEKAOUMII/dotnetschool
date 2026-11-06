# Offline rule-package format and validated preview
Status: ready-for-agent
Delivery: partial — codec reviewed and hardened with 127 focused tests; production integration and fresh-catalog commit validation remain unimplemented
Owner: Copilot gpt-6.1-terra, reasoning_effort high (owner-authorized replacement)
Related: 04, 08

Implement the pure parsing/validation/preview layer of04 independently of current publication work. Own new Application/StageRules/Packages files and focused tests only. Use explicit schema and supported calculation algorithm versions; include school year/cycle, applicability/source memo, coefficients/counts/weights, pass mark and mention/comment bands, and optional explicitly local absence-risk parameters. Default parameters preserve current behavior. No executable formula language, new dependencies, database/migration, edits to existing rule publisher or FET matching.

The layer must round-trip JSON, validate before returning a publishable typed preview, report actionable structural/semantic diagnostics, reject unsupported versions, wrong destination, duplicate normalized rule keys, invalid catalog keys, invalid/nonfinite numeric values, bad weights, invalid/overlapping or uncovered scale bands, and bad applicability. A current supplied validation catalog/destination determines valid keys and annual/cycle scope; do not invent official values. Produce a deterministic old/new preview and content identity so later confirmation binds the actual package, not a mutable filename. A malformed package is never partially accepted.

Completion requires real codec/validator/preview implementation and behavioral tests for valid roundtrip/default parity, malformed/unsupported/wrong-scope/duplicate/bad-number/bands/weights, and deterministic reviewed content. Export is serialization of the same supported schema. Provide the exact integration API and sample supported package under validation. Persistence/publication/UI wiring remains04; do not claim04 complete from this layer.

## Comments

2026-11-05 Copilot continuation: see [validation/04-copilot-packages.md](../validation/04-copilot-packages.md). Destination contexts now require concrete level/stream associations; empty and oversized bands, unsupported scales and year zero fail closed. Successful parses expose captured canonical JSON. This does not implement confirmation, authorization or publication.
