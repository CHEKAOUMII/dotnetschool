# Storage proof results

- `dotnet build .scratch/shared-document-output/proof/PdfPreviewProof.csproj --no-restore` — PASS, zero warnings/errors.
- `dotnet .scratch/shared-document-output/proof/bin/Debug/net10.0-windows/PdfPreviewProof.dll --storage-only` — PASS. Synthetic retained bytes exercised independent full/slice reads, zero-based seeks, EOF, negative position, write rejection and disposal; real local files exercised new saves, second copy, replacement, race, disappearing destination, exclusive lock and retry, staging failure, cancellation and stage cleanup.
- Parent reran the build and focused checks successfully. Review added an actual cancellation seam between commit and method return (rather than cancelling after the call had already returned), and a real locked-stage cleanup failure that returns a cleanup record and retries successfully after lock release. The writer now has a typed destination policy and holds ownership of staging output from successful create-new through write/flush/commit or cleanup.
- The bridge uses one retained owner with independent zero-based read-only response slices; no full PDF copy per request. Seek return values and positions are both verified with a nonzero slice origin.
- Full proof invokes these checks with its generated large student PDF. Parent launched that full invocation after its fixes; final viewer-cycle result is recorded separately in feasibility_results.md and proof/runtime-with-storage.log.
- Low disk and real denied access: NOT RUN. Synthetic range checks are not viewer range traces.
