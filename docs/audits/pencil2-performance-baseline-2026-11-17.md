# Pencil2 performance baseline · 17 November 2026

**Student Files is the first performance priority.** On the 2,000-student fixture, its median repeat visit took 26.64 seconds and its longest dispatcher stall took 27.84 seconds. The next slowest route, Daily Absence, took 3.67 seconds at the median. A 1,000-student import took 4.54 seconds at the median and an idle encrypted backup took 3.58 seconds.

## Environment and workload

Measurements ran on a development workstation with Windows 11 Pro (build 26300), an AMD Ryzen 7 5800H (8 cores, 16 logical processors), 31.9 GiB of RAM, and an NVMe SSD. The Release build used .NET SDK 10.0.404 and working-tree changes on top of commit `04e5274`. The benchmark used an isolated data directory and synthetic records throughout. The user subsequently designated this workstation as the pilot PC.

The encrypted database had 2,000 students, 8,000 student file records, 2,400 absence records, and 280 movement records across ten sections in the 2026/2027 data school year (`secondary_collegial`). The source database file was 9.02 MiB.

## Navigation

[NavPerf](../../dotnet/tools/NavPerf/README.md) ran the actual WPF shell offscreen. The first visit is the initial measured visit in an already-open shell after diagnostic warm-up. Repeat values use four visits in the same route order. Elapsed time ends after the view loads, activation completes, and the dispatcher settles. Isolated construction measures the first view instantiation separately from shell navigation.

| Route | Isolated first construction (ms) | First shell visit (s) | Median repeat visit (s) | Longest repeat UI stall (s) |
| --- | ---: | ---: | ---: | ---: |
| `index` | 435.7 | 2.09 | 1.04 | 0.17 |
| `students-list` | 91.3 | 1.15 | 1.25 | 0.19 |
| `students-register` | 30.0 | 0.24 | 0.75 | 0.54 |
| `students-status` | 7.5 | 2.81 | 1.64 | 0.75 |
| `students-files` | 5.4 | 27.06 | **26.64** | **27.84** |
| `absence-daily` | 31.1 | 3.47 | 3.67 | 1.80 |
| `teachers-list` | 110.3 | 1.08 | 1.18 | 0.64 |
| `settings-imports` | 19.1 | 1.43 | 1.43 | 0.16 |

Student Files took 25.97–31.00 seconds on repeat shell visits and used one logical EF connection open on every visit. In isolation, repeat activation took 0.72–0.83 seconds, followed by 22.23–24.33 seconds waiting for the attached view to settle. The full shell recorded its longest Student Files stall while waiting for the view to reach `Loaded`. In a separate connection test, a pooled EF open averaged 0.5 ms and a forced physical encrypted open averaged 592.2 ms.

All eight routes exceeded the [proposed 100 ms dispatcher-stall target](page-navigation-diagnostic-2026-11-01.md) on at least one repeat visit. Daily Absence also exceeded the proposed 100 ms warm command-return target, at 612.5 ms median.

To repeat the navigation run from the repository root, use a fresh temporary directory for the seeded database and output.

```powershell
$baselineDir = Join-Path ([IO.Path]::GetTempPath()) ('Pencil2-Baseline-' + [Guid]::NewGuid().ToString('N'))
dotnet build dotnet/tools/NavPerf/NavPerf.csproj -c Release
dotnet dotnet/tools/NavPerf/bin/Release/net10.0-windows/NavPerf.dll `
  --out (Join-Path $baselineDir 'nav-results') --data (Join-Path $baselineDir 'nav-data') `
  --students 2000 --iterations 4 --timeout-min 12 --label workstation-baseline `
  --pages 'index,students-list,students-register,students-status,students-files,absence-daily,teachers-list,settings-imports'
```

## Massar student import

Each run used a new process and an identical encrypted copy of the fixture. The 40,543-byte `.xlsx` workbook contained 1,000 new students across ten sheets, one per section. The timing covers preview and commit through the production import pipeline. Each run committed all 1,000 rows and verification counted 3,000 students. Working set is sampled process resident memory, with a 15 ms delay between readings during import. The benchmark measures the pipeline without the time an operator spends reviewing the preview. [Import pipeline](../../dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs)

| Run | Preview (s) | Commit (s) | Total (s) | Peak working set (MiB) | Increase from pre-import working set (MiB) |
| --- | ---: | ---: | ---: | ---: | ---: |
| 1 | 5.77 | 2.21 | 7.98 | 183.7 | 58.3 |
| 2 | 2.08 | 2.28 | 4.36 | 182.0 | 56.7 |
| 3 | 2.19 | 2.35 | 4.54 | 183.1 | 57.8 |

## Encrypted backup

The benchmark called the [production backup service](../../dotnet/src/Pencil2.App/Services/GatedBackupService.cs) inside a timed exclusive lease. Idle runs had no shared holder. Contended runs queued behind a synthetic shared lease held for 250 ms. Each backup database file was 8.77 MiB. The elapsed time includes waiting for the lease and creating the local backup set.

| Condition | Samples | Median gate wait (ms) | Median backup service (s) | Median elapsed (s) | Elapsed range (s) |
| --- | ---: | ---: | ---: | ---: | ---: |
| Idle | 3 | 0.005 | 3.58 | 3.58 | 3.56–3.63 |
| Shared lease held | 3 | 261.75 | 3.53 | 3.79 | 3.73–3.81 |

The first EF student count after backup completion took 563.9 ms at the median across six runs. The immediate repeat took 0.80 ms at the median on a pooled handle. Both counts returned 2,000 students on every run. This measures the connection and the query together after backup clears the connection pool.

## Student Files layout follow-up

The original vertical `StackPanel` gave the Student Files roster unlimited height during measurement. WPF created all 2,000 row containers and arranged the grid at 72,038 device-independent pixels. The view now gives the roster the remaining page height. WPF realized 13 row containers with all 2,000 items still in the list. [Student Files view](../../dotnet/src/Pencil2.App/Students/Views/StudentFilesView.xaml)

The comparison ran only the NavPerf shell phase. Both Release builds used copies of the same encrypted fixture, the default 1280 × 800 offscreen shell, and one first visit followed by four repeat visits alternating Home and Student Files. The probe counted realized containers after the timed interval.

| Student Files metric | Original layout | Bounded grid |
| --- | ---: | ---: |
| First shell visit | 27.33 s | 1.15 s |
| Median repeat visit | 24.46 s | 0.42 s |
| Longest repeat dispatcher stall | 27.20 s | 0.30 s |
| Realized rows after each visit | 2,000 | 13 |

Median repeat elapsed time fell by 98.3%. Both builds performed one logical EF open per visit. The longest repeat dispatcher stall still exceeds the proposed 100 ms target. The rendered regression test checks that the final row starts unrealized, can be scrolled into view and selected, and drives the document and historical correction controls. [Student Files UI tests](../../dotnet/tests/Pencil2.App.Tests/Students/StudentFilesCorrectionUiTests.cs)

## Pilot PC validation

On 17 November 2026, the self-contained Windows x64 NavPerf Release build ran on the designated PC with a fresh encrypted fixture generated from the same 2,000-student seed. The run used the same eight-route sequence as the initial baseline and completed all 40 shell visits. Times below include shell load, page activation, and dispatcher settlement. The import and backup results above were already measured on this PC.

| Route | First shell visit (s) | Median repeat visit (s) | Longest repeat UI stall (ms) |
| --- | ---: | ---: | ---: |
| `index` | 0.80 | 0.87 | 197 |
| `students-list` | 0.97 | 0.90 | 110 |
| `students-register` | 0.08 | 0.08 | 74 |
| `students-status` | 0.84 | 0.83 | 787 |
| `students-files` | 0.89 | 0.92 | 837 |
| `absence-daily` | 2.24 | 2.31 | 1,556 |
| `teachers-list` | 1.01 | 0.87 | 650 |
| `settings-imports` | 1.41 | 1.38 | 213 |

Student Files stayed under one second on all five visits in this route order. One of eight routes met the proposed 100 ms maximum repeat-stall target. Daily Absence was the only route whose median warm command return exceeded 100 ms, at 640 ms. The shorter Student Files follow-up used only Home and Student Files, which gave it a different connection and rendering history.

## Daily Absence latency profile

A focused NavPerf shell probe alternated Home and Daily Absence on a copy of the same encrypted fixture. After the first visit, it made three repeat visits with the pool left intact and three after clearing the SQLite pool immediately before navigation. A delegating probe timed the real `DatabaseHolidayProvider.IsHoliday` call. It counted WPF row containers after the timed interval.

| Daily Absence metric | Pool left intact | Pool cleared before navigation |
| --- | ---: | ---: |
| Median holiday lookup | 1.11 ms | 566.53 ms |
| Median command return | 1.7 ms | 567.0 ms |
| Median repeat visit | 0.35 s | 3.21 s |
| Longest repeat dispatcher stall | 214 ms | 2,568 ms |
| Realized roster rows after each visit | 6 of 200 | 6 of 200 |

`DailyAbsencesViewModel` validates the date in its constructor, so the synchronous holiday lookup accounts for almost the entire delayed command return when an encrypted connection must be initialized. In the full pilot run, a forced physical encrypted open averaged 566 ms in NavPerf's separate open-cost test. The pool-clearing probe reproduces the slow command return. The reason an available warm handle was missing during the full eight-route sequence still needs tracing. [Daily Absence view model](../../dotnet/src/Pencil2.App/Absences/DailyAbsencesViewModel.cs) · [Holiday provider](../../dotnet/src/Pencil2.Infrastructure/Data/DatabaseHolidayProvider.cs)

The full pilot also measured 1.25–1.43 seconds in synchronous first activation work in the isolated stages. With warmed connections, the attached activation probes showed dispatcher stalls of 302–378 ms, compared with 12–30 ms detached. The roster was already virtualizing rows. The next optimization should test moving the database-backed validation and activation reads off the UI thread while preserving the holiday guard that disables saving when validation fails. Measure roster binding and layout separately on the pooled path.
