# Final validation

The frozen Release build passed the full solution run on 2026-11-03 (exit code 0). The TRX run timestamps span approximately 12 minutes 21 seconds; the App test duration reported 12 minutes 18 seconds.

```powershell
dotnet test dotnet/Pencil2.sln --no-build --no-restore -c Release --verbosity minimal --logger "trx;LogFilePrefix=final-solution" --results-directory D:/Projects/dotnetschool/.scratch/timetable-rebuild/test-results
```

| Project | Passed | Failed | Skipped | TRX |
| --- | ---: | ---: | ---: | --- |
| Domain | 74 | 0 | 0 | [TRX](test-results/final-solution_net10.0_20261103095650.trx) |
| Application | 1642 | 0 | 0 | [TRX](test-results/final-solution_net10.0_20261103095659.trx) |
| Infrastructure | 683 | 0 | 0 | [TRX](test-results/final-solution_net10.0_20261103100736.trx) |
| App | 832 | 0 | 0 | [TRX](test-results/final-solution_net10.0_20261103100904.trx) |

Native live interaction remains OPEN. Both Windows helpers failed to connect to the native pipe. The inspected actual WPF rendered controls and print pages and command tests do not establish live shell, mouse, keyboard, display scaling, or printer-dialog QA. Hardware printing and complete shell/import interaction also remain unverified.
