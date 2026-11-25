# Diagnostic test harness

This scratch harness invokes the compiled xUnit test bodies on the existing WPF dispatcher. It is not a replacement for the normal test runner. It also checks icon-font coverage and can render shared-control QA samples with `--visual`.

Use a writable `TEMP`/`TMP` directory before running. From the repository root:

```powershell
$env:TEMP = (Resolve-Path .scratch/ui-sizing-audit/temp).Path
$env:TMP = $env:TEMP
dotnet run --project .scratch/ui-sizing-audit/probe/SizingProbe.csproj --artifacts-path .scratch/icon-sizing-build --no-restore --verbosity quiet
```

Results are recorded in the audit directory's `validation.log` and `validation.json`; the saved log is captured by the parent shell command. The main report distinguishes this direct invocation from `dotnet test`, whose testhost cannot open its parent process in this environment.
