# Data-layer causes and fixes

Read this when the measured data time is large, or the code shows database calls on the UI path.

## Contents
1. Blocking the UI thread
2. Too much data
3. Entity Framework (Core and 6) problems
4. Seeing what the database is actually doing
5. Connection and network latency
6. Dapper / ADO.NET notes

## 1. Blocking the UI thread

Symptom: the whole window freezes (cannot move, no spinner animates) until the page appears.

Cause: synchronous database calls in a constructor, `Loaded`, or a property getter.

Fix: load asynchronously and show a busy indicator.

```csharp
// ViewModel
public async Task LoadAsync(CancellationToken ct = default)
{
    IsBusy = true;
    try
    {
        var rows = await _db.Students
            .AsNoTracking()
            .Where(s => s.ClassId == _classId)
            .OrderBy(s => s.LastName)
            .Select(s => new StudentRow(s.Id, s.FirstName, s.LastName, s.Class.Name))
            .ToListAsync(ct);

        Students = new ObservableCollection<StudentRow>(rows);   // assign once
    }
    finally { IsBusy = false; }
}
```

Call it from the `Loaded` event: `private async void Page_Loaded(...) => await vm.LoadAsync();`

With EF6 or ADO.NET that lacks real async, `await Task.Run(() => ...)` is the fallback. Use a fresh `DbContext` inside the task.

## 2. Too much data

- Add filtering and `Take`/`Skip` paging at the query level. Filtering after `ToList()` still pulls everything over the wire.
- Project with `Select` to a lightweight DTO. Loading entire entities drags in every column (including photo blobs and long text) plus tracking overhead.
- Do not load a blob (photo, document) column for list views. Load it only for the detail view.
- For search boxes, debounce input (300 ms) and query the database rather than filtering a huge in-memory list on every keystroke.

## 3. Entity Framework problems

**N+1 queries.** One query for the students, then one per student for class, guardians, or grades. Signs: hundreds of near-identical queries in the log. Fix with `Include`, or better, a `Select` projection that pulls just the needed fields.

**Heavy `Include` chains.** `Include(...).ThenInclude(...)` across several collections creates a huge cartesian join. In EF Core use `.AsSplitQuery()`, or load related collections in separate targeted queries. Projections avoid the issue.

**Tracking on read-only lists.** Use `.AsNoTracking()` for any list that is displayed but not edited. EF Core: `AsNoTrackingWithIdentityResolution()` if the same related entity appears many times.

**Lazy loading during binding.** With lazy loading proxies on, the UI reading `student.Class.Name` triggers a query per row, on the UI thread. Turn lazy loading off for list pages and project or `Include` explicitly.

**First-query cost.** The model is built on the first use of a context type. Warm it up at startup on a background task.

**Long-lived or shared DbContext.** A single context kept open for the whole app grows its change tracker and gets slower over time, and it is not thread-safe. Prefer a short-lived context per operation (or per page ViewModel load), created with a factory (`IDbContextFactory<T>` in EF Core).

**Change detection on bulk writes (EF6 and EF Core).** For importing many students or marks, turn off auto-detect changes while adding, then call `SaveChanges` once; for very large imports, use a bulk library or batch in chunks.

**Missing indexes.** Filters and joins on `ClassId`, `StudentId`, `AcademicYearId`, `Date` need indexes. An index missing on a foreign key used in a frequently opened page is a classic cause of seconds-long queries as data grows. Check the execution plan or `ToQueryString()` output.

**Client-side evaluation.** A filter EF cannot translate may run in memory after pulling the full table (older EF Core versions silently do this; newer ones throw). Check the generated SQL.

**EF6 on .NET Framework specifics.** Startup model build can be many seconds for large models; mitigations are pre-generated mapping views, ngen/ReadyToRun, and warming up early.

## 4. Seeing what the database is actually doing

EF Core:

```csharp
optionsBuilder
    .LogTo(msg => Debug.WriteLine(msg), LogLevel.Information)
    .EnableSensitiveDataLogging();           // development only

var sql = query.ToQueryString();             // inspect one query
```

EF6: `db.Database.Log = s => Debug.WriteLine(s);`

Also useful: SQL Server Profiler or Extended Events, `SET STATISTICS IO, TIME ON` in SSMS, and the actual execution plan. Count the queries per page load; a number above roughly 10 on a simple page is a strong N+1 signal.

## 5. Connection and network latency

- A database on another machine or in the cloud adds latency to every round trip. Ten sequential queries at 80 ms each is already 800 ms before any work is done. Reduce round trips (combine queries, project, cache) rather than tuning each query.
- For SQL Server, check the connection string for `Connect Timeout`, `Encrypt`, and `TrustServerCertificate`; a slow DNS or failed first connection attempt can add seconds to the first query.
- Connection pooling is on by default; do not disable it. Opening a new context per operation is fine because the pool is reused.
- SQLite or local databases: avoid putting the file on a network share; open with a reasonable `Cache` and use WAL mode for concurrent reads.

## 6. Dapper / ADO.NET notes

- Use the async methods (`QueryAsync`, `ExecuteReaderAsync`).
- Select only the columns needed; avoid `SELECT *`.
- Use `CommandBehavior.SequentialAccess` when streaming large columns.
- Dispose connections and readers promptly (`using`), and do not hold readers open while the UI binds.
