# NavPerf measurements (compact) — Release vs Debug

Full report: `.scratch/navperf/harness/results.md`; raw stdout: `.scratch/navperf/harness/raw.txt`.

## Warm isolated navigation (mean of iterations ≥1)

| page | Release T_vm | Release T_layout | Release T_activate | Release total | Release stall | Debug total | Debug stall | cached swap |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| index | 1.8 | 33.8 | 770.7 | 843.4 | 31.5 | 798.1 | 29.6 | 10.0 |
| students-list | 2.2 | 53.9 | 791.0 | 957.5 | 100.8 | 897.3 | 87.5 | 9.6 |
| students-register | 0.2 | 74.0 | 0.0 | 74.6 | 49.8 | 70.6 | 60.3 | 10.0 |
| students-status | 1.5 | 57.1 | 0.0 | 59.1 | 52.1 | 47.9 | 33.8 | 9.9 |
| students-movement | 1.0 | 43.2 | 0.0 | 44.6 | 33.5 | 45.3 | 36.9 | 10.2 |
| students-files | 0.6 | 21.9 | 0.0 | 22.9 | 17.0 | 22.0 | 17.3 | 10.0 |
| student-profile-prototype | 3.1 | 76.7 | 3453.0 | 3605.5 | 3593.5 | 3378.6 | 3346.6 | 9.7 |
| settings-school | 0.7 | 49.2 | 2.2 | 58.7 | 50.1 | 72.0 | 56.3 | 16.7 |
| settings-imports | 14.5 | 147.2 | 2028.5 | 2194.7 | 2071.8 | 2155.0 | 1995.2 | 15.3 |
| settings-users | 2.1 | 36.3 | 0.0 | 38.5 | 34.9 | 41.9 | 25.0 | 22.4 |
| settings-defaults | 0.2 | 62.0 | 6362.2 | 6515.7 | 6675.5 | 6502.9 | 6510.5 | 10.4 |
| absence-daily | 2.6 | 67.8 | 2007.0 | 2253.7 | 2150.3 | 2175.3 | 2093.0 | 11.8 |
| teachers-list | 6.3 | 109.6 | 1380.4 | 1500.2 | 739.4 | 1416.0 | 652.6 | 11.0 |

## Cold first navigation (iteration 0)

| page | Release total | Release stall | Debug total | Debug stall |
|---|---:|---:|---:|---:|
| index | 2334.0 | 746.5 | 2485.7 | 719.1 |
| students-list | 1240.9 | 215.2 | 1384.1 | 283.5 |
| students-register | 111.7 | 94.0 | 150.9 | 142.5 |
| students-status | 87.7 | 58.2 | 106.7 | 82.3 |
| students-movement | 105.9 | 96.6 | 113.8 | 94.5 |
| students-files | 39.6 | 36.9 | 45.5 | 38.8 |
| student-profile-prototype | 5711.7 | 5536.8 | 6392.0 | 6197.5 |
| settings-school | 65.3 | 23.8 | 97.9 | 53.8 |
| settings-imports | 2960.7 | 2677.0 | 4034.4 | 3707.5 |
| settings-users | 37.5 | 7.1 | 58.0 | 48.4 |
| settings-defaults | 6815.3 | 6716.0 | 8016.8 | 7863.5 |
| absence-daily | 2246.0 | 2112.1 | 2587.9 | 2445.9 |
| teachers-list | 1506.3 | 692.2 | 1632.2 | 770.9 |

## End-to-end ShellWindow (executeCall = synchronous UI block)

| page | Release executeCall | Release stall | Debug executeCall | Debug stall |
|---|---:|---:|---:|---:|
| index | 1.3 | 112.2 | 1.3 | 52.1 |
| students-list | 1.9 | 94.7 | 5.9 | 89.3 |
| students-register | 0.3 | 83.9 | 0.3 | 71.1 |
| students-status | 0.4 | 52.9 | 0.3 | 73.3 |
| students-movement | 0.3 | 39.4 | 0.4 | 37.7 |
| students-files | 0.4 | 18.8 | 0.3 | 17.4 |
| student-profile-prototype | 37.3 | 105.6 | 37.4 | 121.4 |
| settings-school | 6.0 | 46.2 | 1.5 | 53.1 |
| settings-imports | 3472.4 | 3894.5 | 3226.5 | 3545.7 |
| settings-users | 0.4 | 55.4 | 0.3 | 36.1 |
| settings-defaults | 6378.6 | 6733.7 | 6414.3 | 6682.6 |
| absence-daily | 2089.2 | 2588.9 | 1896.0 | 2191.9 |
| teachers-list | 1.6 | 692.2 | 1.3 | 636.2 |

## Activation attribution (Release): view attached vs detached

| page | detached ms | attached ms | attached-only WPF ms | direct DB/data sum ms |
|---|---:|---:|---:|---:|
| settings-defaults | 16.7 | 109.1 | 92.4 | 15.5 |
| settings-imports | 3537.1 | 5761.5 | 2224.4 | 42.4 |
| absence-daily | 2963.2 | 62.5 | 0.0 | 27.4 |
| student-profile-prototype | 7307.7 | 420.8 | 0.0 | 60.9 |

Seeded data: students=2000 (seeded 2000), files=8000, absences=2400, movements=280, sections=10, levels=1APIC/2APIC/3APIC.
