using System.Text.Json;

namespace LtSqlStudio.Models;

// ---- Atsakymai (response) ----

/// <summary>
/// Vartotojo duomenų bazė. TableRows – eilučių skaičius kiekvienoje lentelėje (pagal lentelės pavadinimą);
/// sąsaja iš jų piešia bazės „sluoksnius“.
/// </summary>
public record DatabaseInfo(string Name, long SizeBytes, int TableCount, long RowCount, List<long> TableRows);

/// <summary>Duomenų bazė kartu su savininko numeriu (administratoriaus sąrašams).</summary>
public record OwnedDatabase(long OwnerId, DatabaseInfo Info);

public record ColumnInfo(string Name, string Type, bool IsPrimaryKey);

public record TableInfo(string Name, List<ColumnInfo> Columns, long RowCount);

public record SchemaInfo(string Database, List<TableInfo> Tables);

public record RowsPage(List<ColumnInfo> Columns, List<List<object?>> Rows, long Total, int Page, int PageSize);

public record QueryResult(List<string> Columns, List<List<object?>> Rows, bool Truncated, long ElapsedMs);

/// <summary>
/// Atsakymas į klausimą lietuvių kalba.
/// Sql == null  -> DI negalėjo sudaryti užklausos (priežastis yra Explanation).
/// Error != null -> užklausa sudaryta, bet jos įvykdyti nepavyko (Sql rodomas, kad vartotojas galėtų ją taisyti).
/// </summary>
public record AskResponse(
    string? Sql, string? Explanation, QueryResult? Result, string? Error, PendingChangeInfo? Change = null);

/// <summary>
/// DI pasiūlytas duomenų pakeitimas, kuris dar NEĮVYKDYTAS. Id – numeris, kurį reikia išsiųsti patvirtinimui.
/// Kind: insert, update arba delete. AffectedRows – kiek eilučių pakeitimas paveiktų (išbandyta ir atšaukta).
/// Preview – kurios eilutės bus paveiktos (UPDATE ir DELETE atveju, jei pavyko sudaryti peržiūrą).
/// </summary>
public record PendingChangeInfo(
    string Id, string Kind, string? Table, string Sql, long AffectedRows, bool AffectsAllRows,
    QueryResult? Preview, int ExpiresInSeconds);

/// <summary>Patvirtinto ir įvykdyto pakeitimo rezultatas.</summary>
public record ApplyChangeResult(string Kind, string? Table, long AffectedRows);

/// <summary>Per DI sukurta duomenų bazė su viena lentele.</summary>
public record CreatedDatabase(string Name, string Table, int Columns, int Rows);

/// <summary>Vartotojas be slaptų duomenų (slaptažodžio maiša niekada nesiunčiama į naršyklę).</summary>
public record PublicUser(
    long Id, string Username, string Email, string Role, bool IsActive, DateTime CreatedAt, DateTime? LastLoginAt);

public record MeResponse(PublicUser? User, int MaxDatabases, int AskPerMinute);

/// <summary>Vienas užklausų žurnalo įrašas (istorijai ir administratoriaus peržiūrai).</summary>
public record HistoryItem(
    long Id, DateTime CreatedAt, string Db, string Question, string? Sql, string? Explanation,
    string Status, int? RowCount, long TotalMs, long? UserId, string? Username);

// ---- Administratorius ----

public record UserCounts(int Total, int Active, int Admins, int New7d);

public record DbCounts(int Total, int Tables, long Rows, long SizeBytes);

public record QueryCounts(long Total, long Last24h, long Ok, double AvgMs);

public record DayPoint(string Date, int Count, int Ok);

public record StatusCount(string Status, long Count);

public record TopUser(long UserId, string Username, long Queries);

public record AdminOverview(
    UserCounts Users, DbCounts Databases, QueryCounts Queries,
    List<DayPoint> QueriesPerDay, List<DayPoint> SignupsPerDay,
    List<StatusCount> Statuses, List<TopUser> TopUsers, List<PublicUser> NewestUsers);

public record AdminUserRow(
    long Id, string Username, string Email, string Role, bool IsActive, DateTime CreatedAt, DateTime? LastLoginAt,
    int DatabaseCount, long SizeBytes, long QueryCount);

public record AdminUserDetail(
    PublicUser User, List<DatabaseInfo> Databases, List<HistoryItem> RecentQueries, long QueryCount, long OkCount);

public record AdminDatabaseRow(
    long OwnerId, string Owner, string Name, long SizeBytes, int TableCount, long RowCount);

// ---- Užklausos (request) ----

public record NameRequest(string Name);

/// <summary>
/// Naujos duomenų bazės aprašas iš DI skydelio: bazės pavadinimas, lentelė, stulpeliai, eilučių skaičius ir
/// (nebūtinai) pačios reikšmės. Values[eilutė][stulpelis]; tuščia reikšmė reiškia „nenurodyta“.
/// </summary>
public record CreateDatabaseSpec(
    string? Name, string? TableName, List<ColumnDefinition>? Columns, int Rows, List<List<string?>>? Values);

public record RenameRequest(string NewName);

public record ColumnDefinition(string Name, string Type);

public record CreateTableRequest(string Name, List<ColumnDefinition> Columns);

public record RowValuesRequest(Dictionary<string, JsonElement> Values);

public record QuestionRequest(string Question);

public record SqlRequest(string Sql);

public record RegisterRequest(string? Username, string? Email, string? Password, string? ConfirmPassword, bool AcceptTerms);

public record LoginRequest(string? Identifier, string? Password, bool Remember);

public record ChangePasswordRequest(string? CurrentPassword, string? NewPassword, string? ConfirmPassword);

public record UpdateUserRequest(string? Role, bool? IsActive);

public record SetPasswordRequest(string? NewPassword);

/// <summary>Rankinė ataskaitos užklausa (be modelio).</summary>
public record ReportRequest(
    string? Table, string? GroupBy, string? DatePart, string? Metric, string? ValueColumn, string? Chart,
    string? Order, int? Limit, LtSqlStudio.Services.FilterSpec? Filter, string? Title);
