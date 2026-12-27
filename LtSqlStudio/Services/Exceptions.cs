namespace LtSqlStudio.Services;

/// <summary>Klaida, kurios tekstą saugu rodyti vartotojui (lietuviškai).</summary>
public class UserFacingException : Exception
{
    public int StatusCode { get; }

    public UserFacingException(string message, int statusCode = 400) : base(message)
    {
        StatusCode = statusCode;
    }
}

/// <summary>SQL užklausa atmesta saugos patikros (leidžiami tik SELECT).</summary>
public sealed class SqlRejectedException : UserFacingException
{
    public SqlRejectedException(string message) : base(message, 400)
    {
    }
}

/// <summary>
/// Formos laukų klaidos (registracija, slaptažodžio keitimas). Sąsaja ties kiekvienu lauku parodo jo klaidą:
/// atsakymas yra { "error": "...", "fields": { "laukas": "klaida" } }.
/// </summary>
public sealed class ValidationException : UserFacingException
{
    public IReadOnlyDictionary<string, string> Fields { get; }

    public ValidationException(Dictionary<string, string> fields, string? message = null)
        : base(message ?? "Patikrinkite pažymėtus laukus.", 422)
    {
        Fields = fields;
    }
}
