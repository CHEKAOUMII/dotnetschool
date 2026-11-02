# 04 Field catalogs and typed tab view models

Status: resolved
Blocked by: 01
Spec: ../spec.md §5

## What

1. `Pencil2.Domain/Profile/ProfileFieldOptions.cs`: port
   `js/data/student-profile-fields.js` and the prototype's option lists. Each
   radio group, checkbox group and chip group gets ordered `(Value, LabelAr,
   Tone)` entries. Example: social risks `vagrancy` (red) … `recent_move`
   (blue).
2. One typed VM per tab in `Pencil2.App/StudentProfile/Tabs/`:
   `EconomicTabViewModel`, `SocialTabViewModel`, `HealthTabViewModel`
   (health and psych), `FollowupTabViewModel`, `GuidanceTabViewModel`.
   - Each has bindable properties, `Load(string json)` and `ToJson()` using
     only allowlisted keys, and raises `Changed` for dirty tracking and
     risk recompute.
   - Multi-selects use `ObservableCollection<OptionToggle>` so chips bind
     two-way.
   - The 1–5 scales (mood, motivation, confidence) are `int?`.
   - Numbers (`family_size`, `distance_km`, counters) are validated as
     ≥ 0. Dates (`last_contact`, `next_date`) are ISO `yyyy-MM-dd`.
3. Remove `TabJson` and `EditTab` from `StudentProfileViewModel` once the
   typed VMs feed `SaveAllTabsAsync`. Update `StudentProfileViewModelTests`.

## Acceptance

- Round-trip test per tab: full JSON → Load → ToJson gives the same keys
  and values.
- Unknown keys in stored JSON are ignored on load, and they are not written
  back.
- Catalog-vs-engine test: every option value that `BmScoringEngine` or
  `StudentRiskEngine` scores is in the catalog, and the reverse.

## Comments

- Review follow-up: the shared 1–5 selected-value labels are now in the
  field catalog and are reused by the page and print document.
  The Release build and full suite passed (2812 tests).

The prototype has no chips for suicidal_ideation, psychosis, or dissociation, but BmScoringEngine treats all three as health red flags. The acceptance criterion requires every engine-scored option to appear in the catalog while the What section requires the prototype lists. Should these three options be added to the UI, or should they remain supported only for existing/imported data and be excluded from the catalog parity requirement?


Owner decision (2026-10-31): add suicidal_ideation, psychosis, and dissociation as selectable chips.


## Answer

- Added `Pencil2.Domain/Profile/ProfileFieldOptions.cs`, the five typed view models and shared option toggle in `Pencil2.App/StudentProfile/Tabs/`, and updated `StudentProfileViewModel.cs` to load and save typed tabs. Recorded D-SP10 in `docs/dotnet-migration/decisions.md`.
- Added full allowlist round-trip, unknown-field, validation, dirty-event, approved symptom and catalog-versus-engine tests in `ProfileTabViewModelTests.cs` and `ProfileCatalogParityTests.cs`; updated `StudentProfileViewModelTests.cs`.
- Release build passed. Full Release suite passed: 53 domain, 1382 application, 604 infrastructure and 727 app tests.
- Actual chip rendering and light/dark theme checks belong to ticket 07 and have not yet been performed.
