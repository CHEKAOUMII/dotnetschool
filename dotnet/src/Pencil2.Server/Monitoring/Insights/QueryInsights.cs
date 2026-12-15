using System.Text.Json.Serialization;

namespace Pencil2.Server.Monitoring;

/// <summary>
/// Bounded PostgreSQL query/table statistics for the current database, from the
/// optional <c>pg_stat_statements</c> extension and <c>pg_stat_user_tables</c>.
/// Values are cumulative since the statistics counters were last reset, not rates.
/// Each list is independently nullable: null means that source was unavailable
/// (unconfigured, a non-PostgreSQL provider, missing extension, denied, timed out,
/// or invalid data), while an empty list means the query succeeded and found
/// nothing. No SQL text, arguments, row values, or user identities are ever included.
/// </summary>
public sealed record QueryInsights(
    [property: JsonPropertyName("queries"), JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    IReadOnlyList<QueryInsight>? Queries,
    [property: JsonPropertyName("tables"), JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    IReadOnlyList<TableInsight>? Tables);

/// <summary>
/// One aggregated statement shape, identified only by its numeric PostgreSQL
/// <c>queryid</c> rendered as a string. Times are cumulative milliseconds since
/// the statistics counters were last reset, aggregated across users for the
/// current database; <c>meanMs</c> is the calls-weighted mean (total / calls).
/// </summary>
public sealed record QueryInsight(
    [property: JsonPropertyName("queryId"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] string QueryId,
    [property: JsonPropertyName("calls"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] long Calls,
    [property: JsonPropertyName("totalMs"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] double TotalMs,
    [property: JsonPropertyName("meanMs"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] double MeanMs,
    [property: JsonPropertyName("maxMs"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] double MaxMs);

/// <summary>
/// One user table in the trusted (<c>public</c>) schema, identified by its plain
/// table name. Scan counts are cumulative since the statistics counters were
/// last reset. A sequential-scan count alone does not establish that an index
/// is needed; see the dashboard guidance.
/// </summary>
public sealed record TableInsight(
    [property: JsonPropertyName("table"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] string Table,
    [property: JsonPropertyName("seqScans"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] long SeqScans,
    [property: JsonPropertyName("indexScans"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] long IndexScans,
    [property: JsonPropertyName("seqRows"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] long SeqRows);
