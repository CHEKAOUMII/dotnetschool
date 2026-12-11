# INT-01 Authenticated calculation preview

Status: ready-for-agent

Bind calculation issuance to the exact server-authenticated preview, including the actor, student record, education cycle, document school year, rule revision and academic values. Preserve historical issuance as an append operation. Verify that the frozen record matches the preview and that an expired preview requires a refresh before printing.

## Comments

The owner approved a 15-minute lifetime from server authentication, bounded by the issuing session. The existing full-profile response carries the server preview token and expiry. Preparation sends that token together with the proposed record. The server checks that the frozen academic snapshot matches its authenticated preview.

The server and desktop implementation is in the shared worktree. The coordinator verified 16 server and ten desktop issuance tests on the integrated Release build. The full suite completed with the same eight failing checks as the December baseline. All 73 required-mode PostgreSQL 19 checks passed. See the consolidated review for totals.
