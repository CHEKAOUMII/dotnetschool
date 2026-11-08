# Source capture preparation — spreadsheet readers

Static inspection only, 2026-11-04. This prepares ticket 06 while the metadata
gate runs; it neither implements snapshots nor proves a parsing library's full
API capabilities. No raw capture or retention is enabled.

| Current reader / stable symbol | Values currently retained | Facts lost before ImportRow leaves the reader |
| --- | --- | --- |
| [XlsxReader.ReadWorkbook](../../../dotnet/src/Pencil2.Infrastructure/ImportCenter/Readers/XlsxReader.cs) | Visible sheets only; dates rendered yyyy-MM-dd, numeric cells via GetFormattedString, other cells via GetString; mapped columns plus fallback metadata and canonical aliases | Physical row/column coordinates and original headers; distinct stored/displayed values and types; original date serial/system; formula text/cache availability. RowNumber is a sequential output number across sheets, not a worksheet row. |
| [XlsReader.ReadWorkbook](../../../dotnet/src/Pencil2.Infrastructure/ImportCenter/Readers/XlsReader.cs) | GetValue results become strings, with DateTime rendered yyyy-MM-dd; mapped columns, sheet name, fallbacks and canonical aliases | Original typed value versus displayed formatting; source coordinates/header identity; date serial/system and formula/cache facts. Non-date ToString uses its existing runtime behavior. Output numbering is sequential. |
| [CsvReader.ParseCsvFileAsync / ReadAsync](../../../dotnet/src/Pencil2.Infrastructure/ImportCenter/Readers/CsvReader.cs) | UTF-8 decoding with Windows-1256 fallback when replacement characters occur; quote/delimiter parsing, mapped fields and fallback metadata | The selected decoding/delimiter decision is not returned as evidence metadata. Original field/header locations and source record locators do not survive the mapped sequential ImportRow projection. |

`rawRows` in these implementations names a temporary string matrix. It is not
the versioned source evidence required by the plan. Copying current ImportRow
dictionaries into a RawRow column would preserve already translated values and
fallbacks while claiming source fidelity that they do not establish.

Ticket 06 should capture approved fields and stable locations before column
mapping and fallback/alias injection, then retain the existing canonical result
for compatibility. Synthetic probes must establish which stored/displayed,
date and formula/cache facts the installed libraries can actually supply,
without recalculation or external-link evaluation. Missing capture must remain
distinct from a genuinely blank source cell. No proposed schema is frozen here.

NotesCC, monthly absences, PPR and FET need their own inspected capture points
and one-to-many record semantics. This preliminary spreadsheet inventory does
not claim coverage of those adapters or complete ticket 06.
